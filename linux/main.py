import argparse
import asyncio
import contextlib
import json
import os
import secrets
import shutil
import sys
import tempfile
from pathlib import Path
from datetime import datetime

from playwright.async_api import Error as BrowserError
from launcher import launch, browser_path
import course_site
from course_site import TITLE, CONFIG, goto, stages, index, open_row, save_item, name, ident, LoginRequired
from course_site import SameName, current_anchor, from_anchor
from media import Encoder, Problem, process

STATE = Path.home()/".local"/"share"/"courseshelf"
OUTPUT = Path(os.getenv("COURSE_OUTPUT", "~/CourseShelf-Data")).expanduser().resolve()


def arguments():
    cli = argparse.ArgumentParser(description="课匣 Linux · 小鹅通课程归档")
    sub = cli.add_subparsers(dest="cmd", required=True)
    use = sub.add_parser("use",help="切换课程，省略网址恢复默认课程")
    use.add_argument("url",nargs="?",default=course_site.DEFAULT_URL)
    use.add_argument("--name",help="本地课程目录名")
    for k, t in [("doctor","检查运行环境"), ("selftest","离线模拟课程测试"), ("login","通过 X11 登录"),
                 ("skip","跳过正在处理的课时，继续下一节"), ("status","查看已完成记录与文件位置")]:
        sub.add_parser(k, help=t)
    for k in ("list","tree","save"):
        a = sub.add_parser(k, help={"list":"读取课程目录","tree":"按网页顺序建立本地目录，不下载","save":"归档已授权课时"}[k])
        a.add_argument("--phase", help="按阶段名或后缀筛选")
        a.add_argument("--include-plain",action="store_true",help="也收录未编号的视频与文档")
        a.add_argument("--kind", choices=["视频","文档"], help="按类型筛选")
        if k == "save":
            group = a.add_mutually_exclusive_group(required=True)
            group.add_argument("--all", action="store_true", help="保存筛选结果中的全部课时")
            group.add_argument("--id", help="保存 list 显示的单个课时 ID")
            group.add_argument("--first", action="store_true", help="保存首个已开放且未完成的课时")
            group.add_argument("--from-current", action="store_true", help="从 login 时打开的课时开始，包含该课时")
            a.add_argument("--skip", action="append", default=[], metavar="ID", help="仅本轮略过指定课时 ID，可重复使用")
            a.add_argument("--jobs", type=int, choices=range(1,9), default=max(1,min(6,(os.cpu_count() or 2)//2)),
                           help="单视频录制路数上限，默认按 CPU 选择，最多可指定 8")
            a.add_argument("--no-record", action="store_true", help="仅下载原件或标准明文分片")
    return cli.parse_args()


def dump(file, doc):
    tmp = file.with_suffix(".tmp")
    tmp.write_text(json.dumps(doc, ensure_ascii=False, indent=2), encoding="utf-8")
    os.replace(tmp, file)


def complete(base, item):
    if not item:
        return False
    f = base/item["file"]
    if not f.is_file():
        return False
    st = f.stat()
    return st.st_size == item["size"] > 0 and st.st_mtime_ns == item.get("mtime_ns")


def target(row, ext):
    dest = OUTPUT/name(TITLE)/name(row["phase"])/name(row["chapter"])/row["media"]
    stem = name(row["name"])
    if stem.lower().endswith(ext):
        stem = stem[:-len(ext)]
    return dest/(stem+ext)


def existing(row):
    ext = ".mp4" if row["media"]=="视频" else Path(row["name"]).suffix.lower()
    return ext in (".mp4",".pdf",".ppt",".pptx") and target(row,ext).exists()


def request_skip():
    try:
        active = json.loads((STATE/"active.json").read_text(encoding="utf8"))
        if os.name=="posix":
            os.kill(active["pid"], 0)
        # A late request only ever matches the exact attempt shown here.
        (STATE/"skip").write_text(active["token"], encoding="ascii")
    except (FileNotFoundError, ProcessLookupError):
        raise Problem("当前没有可跳过的课时") from None
    print("已请求跳过", active["id"],active["name"])


class Skipped(Exception):
    pass


async def interruptible(row, operation):
    STATE.mkdir(parents=True, exist_ok=True, mode=0o700)
    token = secrets.token_hex(16)
    active, request = STATE/"active.json", STATE/"skip"
    request.unlink(missing_ok=True)
    dump(active,dict(pid=os.getpid(),token=token,id=ident(row),name=row["name"]))
    job = asyncio.create_task(operation())
    try:
        while not job.done():
            await asyncio.wait([job],timeout=.25)
            if request.exists() and request.read_text(encoding="ascii")==token:
                raise Skipped()
        return job.result()
    finally:
        active.unlink(missing_ok=True)
        if not job.done():
            job.cancel()
        await asyncio.gather(job,return_exceptions=True)


async def save_one(page, row, args, enc):
    def check(filename):
        ext = Path(filename).suffix.lower()
        if ext in (".pptx",".ppt",".pdf") and target(row,ext).exists():
            raise SameName()

    dest = target(row,".mp4" if row["media"]=="视频" else ".pdf").parent
    dest.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".work-", dir=dest) as tmp:
        async def operation():
            item = await open_row(page, row)
            return await save_item(item,row,Path(tmp),enc,args.jobs,not args.no_record,check)
        src, ext, method = await interruptible(row, operation)
        path = target(row, ext)
        try:
            # Stage and destination share a filesystem. Publish without overwriting a competing file.
            os.link(src,path)
        except FileExistsError:
            raise SameName() from None
        return path, method


def message(error):
    if isinstance(error, Problem):
        return str(error)
    if isinstance(error, BrowserError):
        return "浏览器启动或页面操作失败，请检查 DISPLAY、浏览器沙箱、登录和网络，运行 ./course selftest"
    if isinstance(error, OSError):
        return "系统错误 "+str(error.strerror or error.errno)
    return "处理异常 "+type(error).__name__


async def archive(ctx, args, db, dbfile):
    course_site.INCLUDE_PLAIN=args.include_plain
    print("当前课程",TITLE)
    page = ctx.pages[0] if ctx.pages else await ctx.new_page()
    rows, warnings = await index(page, args.phase)
    rows = [r for r in rows if not args.kind or r["media"]==args.kind]
    for w in warnings:
        print("待检查", w)
    for row in rows:
        print(ident(row), row["phase"], row["chapter"], row["media"], row["name"],
              "未开放" if row["locked"] else "已保存" if complete(OUTPUT, db.get(ident(row))) else "已有同名文件" if existing(row) else "")
    print(f"共 {len(rows)} 个匹配课时")
    if not rows:
        raise Problem("没有符合条件的课时，请检查权限、筛选条件与目录结构")
    catalog=[dict(order=i,id=ident(r), **r) for i,r in enumerate(rows,1)]
    dump(OUTPUT/"catalog.json",catalog)
    if args.cmd in ("tree","save"):
        root=OUTPUT/name(TITLE)
        for row in rows:
            (root/name(row["phase"])/name(row["chapter"])/row["media"]).mkdir(parents=True,exist_ok=True)
        dump(root/"catalog.json",catalog)
        print("已按网页顺序建立目录，索引位于",root/"catalog.json")
    if args.cmd in ("list","tree"):
        return 2 if warnings else 0
    unknown = set(args.skip)-{ident(r) for r in rows}
    if unknown:
        raise Problem("跳过列表中有未知 ID，请核对 ./course list " + " ".join(sorted(unknown)))
    if args.from_current:
        anchor = STATE/"current.json"
        if not anchor.exists():
            raise Problem("请先执行 ./course login，打开目标视频或文档后按 Enter")
        rows = await from_anchor(page, rows, json.loads(anchor.read_text(encoding="utf8")))
    if args.id:
        rows = [r for r in rows if ident(r)==args.id]
        if len(rows)!=1:
            raise Problem("对应 ID 不存在，请核对 ./course list")
    if args.first:
        rows = [r for r in rows if not r["locked"] and ident(r) not in args.skip and not existing(r)
                and not complete(OUTPUT, db.get(ident(r)))]
        if not rows:
            raise Problem("无已开放且未完成的课时")
    enc = Encoder()
    if any(r["media"]=="视频" for r in rows):
        await enc.detect()
    def log(*args):
        line = " ".join(map(str,args))
        print(line)
        with (OUTPUT/"archive.log").open("a",encoding="utf8") as f:
            print(datetime.now().isoformat(timespec="seconds"), line, file=f)
    saved = skipped = errors = 0
    for i, row in enumerate(rows, 1):
        if args.first and (saved or errors):
            break
        key = ident(row)
        log(f"[{i}/{len(rows)}]",key,row["phase"],row["chapter"],row["name"])
        if key in args.skip:
            skipped += 1
            log("按指定 ID 跳过")
            continue
        if complete(OUTPUT, db.get(key)):
            skipped += 1
            log("已完成，跳过")
            continue
        if row["locked"]:
            skipped += 1
            log("未开放，跳过")
            continue
        if existing(row):
            skipped += 1
            log("已有同名文件，跳过")
            continue
        try:
            if page.is_closed():
                page = await ctx.new_page()
            path, method = await save_one(page,row,args,enc)
            db[key] = {"file": str(path.relative_to(OUTPUT)), "size":path.stat().st_size,
                       "mtime_ns":path.stat().st_mtime_ns,
                       "method":method, "time":datetime.now().isoformat(timespec="seconds")}
            dump(dbfile, db)
            log("已保存", method, path)
            saved += 1
        except (SameName,Skipped) as e:
            skipped += 1
            log("已有同名文件，跳过" if isinstance(e,SameName) else "手动跳过当前课时")
        except LoginRequired:
            raise
        except Exception as e:
            errors += 1
            log("待检查",message(e))
        finally:
            for tab in list(ctx.pages):
                if tab != page:
                    with contextlib.suppress(BrowserError):
                        await tab.close()
            if not page.is_closed():
                with contextlib.suppress(BrowserError):
                    await page.goto("about:blank")
    log(f"已保存 {saved}，跳过 {skipped}，失败 {errors}，目录警告 {len(warnings)}")
    return 2 if errors or warnings else 0


async def main(args):
    if args.cmd=="use":
        try:
            config=course_site.settings(args.url.strip(),args.name)
        except ValueError:
            raise Problem("请提供有效的 HTTPS 课程目录网址")
        STATE.mkdir(parents=True,exist_ok=True,mode=0o700)
        dump(CONFIG,config)
        (STATE/"current.json").unlink(missing_ok=True)
        print("已切换到",config["title"],"。请运行 ./course login，再执行 ./course tree")
        return
    if args.cmd=="skip":
        return request_skip()
    if args.cmd=="doctor":
        print("Python", sys.version.split()[0], "CPU", os.cpu_count(), "浏览器", browser_path())
        for cmd in ("ffmpeg", "ffprobe"):
            print((await process(cmd, "-version")).decode(errors="replace").splitlines()[0])
        await Encoder().detect()
        OUTPUT.mkdir(parents=True,exist_ok=True)
        print("输出位置", OUTPUT,"可用空间",round(shutil.disk_usage(OUTPUT).free/2**30,1),"GiB")
        print("登录显示", os.environ.get("DISPLAY","未设置，请开启 X11 转发并重新连接 SSH"))
        return
    if args.cmd=="selftest":
        import selftest
        with tempfile.TemporaryDirectory(prefix="course-test-") as temp:
            root = Path(temp).resolve()
            async with launch(root/"profile", test=True) as ctx:
                enc = Encoder()
                await enc.detect()
                await selftest.run(ctx, root, enc)
        return
    if args.cmd=="login":
        current = STATE/"current.json"
        current.unlink(missing_ok=True)
        async with launch(STATE/"profile",login=True) as ctx:
            page = ctx.pages[0] if ctx.pages else await ctx.new_page()
            await goto(page)
            await asyncio.to_thread(input,"请完成授权。如需指定起点，请在浏览器打开目标视频或文档，保持该页面可见，回终端按 Enter。")
            anchor = await current_anchor(ctx)
            if page.is_closed():
                page = await ctx.new_page()
            print("当前可见阶段", *await stages(page))
            if anchor:
                dump(current,anchor)
                print("已记录起点",anchor["title"],"可执行 ./course save --from-current")
            else:
                print("未选择起点，可正常使用 ./course save --all")
        print("浏览器已关闭，配置保留在服务器当前账号中。请运行 ./course list 核对。")
        return
    OUTPUT.mkdir(parents=True,exist_ok=True)
    dbfile = OUTPUT/"completed.json"
    db = json.loads(dbfile.read_text(encoding="utf8")) if dbfile.exists() else {}
    if args.cmd=="status":
        print("输出目录",OUTPUT)
        for k,v in db.items():
            print(k, "已保存" if complete(OUTPUT,v) else "文件变化",v["file"])
        print("完成记录",len(db))
        return
    async with launch(STATE/"profile") as ctx:
        return await archive(ctx, args, db, dbfile)


if __name__=="__main__":
    os.umask(0o077)
    try:
        sys.exit(asyncio.run(main(arguments())))
    except (KeyboardInterrupt, EOFError):
        print("任务已取消，已完成的文件保留。")
        sys.exit(130)
    except Exception as e:
        print(message(e),file=sys.stderr)
        sys.exit(1)
