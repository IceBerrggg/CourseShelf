import asyncio
import contextlib
import threading
import hashlib
import sys
from pathlib import Path
import json
import re
import unicodedata
import zipfile
from urllib.parse import urlsplit

from playwright.async_api import Error as BrowserError, TimeoutError as BrowserTimeout
from media import JS, Problem, fetch, prepare, playlists, download_ts, record

TITLE = "27零壹计算机考研408全程班"
ORIGIN = "https://appmrmhrls02762.h5.xet.pomoho.com"
URL = ORIGIN + "/p/course/ecourse/course_30axMiVYrLspKrLBLgS60u45dTv?sub_course_list_mode=0"
CONFIG = Path.home()/".local/share/courseshelf/course.json"
DEFAULT_URL, DEFAULT_TITLE = URL,TITLE


def settings(url, title=None):
    u=urlsplit(url)
    if (u.scheme!="https" or not u.hostname or "." not in u.hostname or u.username is not None
            or u.password is not None or "\\" in url or any(c.isspace() for c in url)):
        raise ValueError("需要 HTTPS 课程目录地址")
    if not title:
        title = DEFAULT_TITLE if url==DEFAULT_URL else (u.path.rstrip("/").split("/")[-1][:36] or "课程")+"-"+hashlib.sha256(url.encode()).hexdigest()[:10].upper()
    return {"url":url, "title":title}


if CONFIG.exists() and sys.argv[1:2] not in (["use"],["selftest"]):
    config=settings(**json.loads(CONFIG.read_text(encoding="utf8")))
    TITLE,URL=config["title"],config["url"]
    ORIGIN="https://"+urlsplit(URL).netloc.lower()

INCLUDE_PLAIN=False


class LoginRequired(Problem):
    pass


def ident(row):
    key = [TITLE]+[row[x] for x in ("phase", "chapter", "name", "media")]
    return hashlib.sha256(json.dumps(key).encode()).hexdigest()[:12]


def name(text):
    text = re.sub(r'[\x00-\x1f\\/:*?"<>|\x7f]', "_", text)
    return text.encode("utf8")[:180].decode("utf8", "ignore").strip(". ") or "未命名"


def normal(text):
    text = re.sub(r"^\s*\d+\.\s+", "", text)
    return "".join(c for c in text.lower() if not c.isspace() and unicodedata.category(c)[0] not in "PS")


async def current_anchor(ctx):
    tabs = []
    for page in ctx.pages:
        if page.is_closed() or not page.url.startswith(ORIGIN+"/"):
            continue
        path = urlsplit(page.url).path.rstrip("/")
        media = "文档" if "/document/" in path else "视频" if re.search(r"/(alive|live|video)/",path) else ""
        if media and await page.evaluate("document.visibilityState === 'visible'"):
            title = await page.title()
            if normal(title):
                tabs.append(dict(path=path, media=media, title=title))
    if len(tabs)>1:
        raise Problem("有多个可见课时，请只保留一个视频或文档窗口后重新登录")
    return tabs[0] if tabs else None


async def from_anchor(page, rows, anchor):
    title = normal(anchor["title"])
    number = re.match(r"^\s*(\d+)\.\s+", anchor["title"])
    hits = []
    for i, row in enumerate(rows):
        if row["media"] != anchor["media"] or row["locked"]:
            continue
        if number and not row["name"].startswith(number[1]+". "):
            continue
        expected = normal(row["name"])
        if title not in (expected,expected+"小鹅通"):
            continue
        print("核对起点",row["phase"],row["chapter"],row["name"])
        item = await open_row(page, row)
        if urlsplit(item.url).path.rstrip("/") == anchor["path"]:
            hits.append(i)
        if item != page:
            await item.close()
        else:
            await page.goto("about:blank")
    if len(hits)!=1:
        raise Problem("无法唯一定位起点，请核对筛选条件，或用 --phase 指定阶段。未从头归档")
    print("已定位",rows[hits[0]]["name"],"略过之前的课时",hits[0])
    return rows[hits[0]:]


async def goto(page, url=URL):
    await page.goto(url, wait_until="domcontentloaded", timeout=60000)


async def view(page, **args):
    state = await page.evaluate(JS["catalog"], {"action": "media", **args})
    if state.get("gate"):
        raise LoginRequired("页面要求授权，请退出当前任务并重新 ./course login")
    return state


async def stages(page):
    await goto(page)
    for i in range(60):
        state = await page.evaluate(JS["stages"], {})
        if state["stages"] and page.url.startswith(ORIGIN+"/"):
            await view(page)
            return state["stages"]
        if i % 5 == 4:
            await view(page)
            await page.evaluate(JS["catalog"], {"action": "open"})
        await asyncio.sleep(.5)
    raise LoginRequired("未发现课程目录，请用 ./course login 检查授权和页面")


async def switch(page, phase):
    prev, last = None, -10
    for i in range(72):
        s = await page.evaluate(JS["stages"], dict(phase=phase, select=i>=2 and i-last>=10))
        if s.get("changed"):
            last = i
        sections = s.get("chapters", [])
        if s["phase"] == phase and sections and sections == prev:
            if not s["expected"] or s["expected"] == sum(c["total"] for c in sections):
                return sections
            if i >= 55:
                print("警告：网页章节合计与阶段标注不一致，请核对目录", phase)
                return sections
        prev = sections
        await asyncio.sleep(.4)
    raise Problem("未能确认阶段切换到 "+phase)


async def chapter(page, phase, title, pick=None):
    results, last, stalled = {}, -10, 0
    for i in range(60):
        try:
            s = await page.evaluate(JS["stages"], dict(phase=phase, chapter=title, pick=pick,includePlain=INCLUDE_PLAIN, expand=i-last>=10))
        except BrowserError as e:
            if pick and not page.is_closed() and "Execution context" in str(e):
                return
            raise
        if s.get("picked"):
            return
        if s.get("changed"):
            last = i
        before = len(results)
        for item in s.get("items", []):
            if item["media"] in ("文档", "视频"):
                results[ident(item)] = item
        stalled = stalled+1 if len(results) == before else 0
        if s.get("displayed") and (s["total"] and s["displayed"] >= s["total"] or stalled >= 10):
            if not pick:
                if s["displayed"] < s["total"]:
                    raise Problem(f"{title} 目录没有加载完整")
                return list(results.values())
            break
        await asyncio.sleep(.4)
    raise Problem("未能定位编号课时或章节 "+title)


async def index(page, phase=None):
    labels = await stages(page)
    rows, warnings = [], []
    phases = [p for p in labels if not phase or p.endswith(phase)]
    if not phases:
        warnings.append("未发现阶段 "+str(phase))
    for label in phases:
        print("读取", label)
        try:
            sections = await switch(page,label)
            for c in sections:
                try:
                    found = await chapter(page,label,c["name"])
                    rows.extend(found)
                    if c["total"] and c["total"]!=len(found):
                        warnings.append(f"{label} / {c['name']} 网页 {c['total']} 项，识别 {len(found)} 项，请检查编号和类型")
                except Problem as e:
                    warnings.append(str(e))
        except Problem as e:
            warnings.append(str(e))
    return list({ident(r): r for r in rows}.values()), warnings


async def check_page(page, row):
    path = r"/(alive|live|video)/" if row["media"] == "视频" else "/document/"
    expected = normal(row["name"])
    stable = 0
    for i in range(60):
        await asyncio.sleep(.45)
        if page.is_closed():
            break
        if not page.url.startswith(ORIGIN+"/") or not re.search(path, urlsplit(page.url).path):
            continue
        try:
            if not expected or normal(await page.title()) not in (expected, expected+"小鹅通"):
                stable = 0
                continue
            s = await view(page)
            if row["media"] == "视频" and not s["video"] and i < 16:
                continue
            if row["media"] == "文档" and not s["buttons"] and i < 10:
                if not (await page.evaluate(JS["scan"]))["rows"]:
                    continue
            stable += 1
            if stable >= 2:
                return
        except BrowserError:
            stable = 0
    raise Problem("未能核实课时标题、类型或页面地址，跳过以免错存")


async def open_row(page, row):
    for attempt in range(2):
        try:
            await stages(page)
            await switch(page, row["phase"])
            old = list(page.context.pages)
            await chapter(page, row["phase"], row["chapter"], row["name"])
            await asyncio.sleep(.6)
            item = next((p for p in page.context.pages if p not in old and p.url.startswith(ORIGIN+"/")), page)
            await check_page(item, row)
            return item
        except LoginRequired:
            raise
        except (Problem, BrowserError):
            if attempt:
                raise
            print("重新核对页面", row["name"])


def doc_ext(file):
    with file.open("rb") as f:
        sig = f.read(16)
    if sig.startswith(b"%PDF-"):
        with file.open("rb") as f:
            f.seek(max(file.stat().st_size-4096, 0))
            if b"%%EOF" in f.read():
                return ".pdf"
    if sig.startswith(bytes.fromhex("d0cf11e0a1b11ae1")):
        with file.open("rb") as f:
            tail = b""
            while data := f.read(65536):
                if "PowerPoint Document".encode("utf-16le") in tail+data:
                    return ".ppt"
                tail = data[-40:]
    if zipfile.is_zipfile(file):
        with zipfile.ZipFile(file) as z:
            if "ppt/presentation.xml" in z.namelist() and "[Content_Types].xml" in z.namelist():
                return ".pptx"
    raise Problem("未下载到有效的 PDF、PPT 或 PPTX")


class SameName(Exception):
    pass


async def native(page, req, dst, check=None):
    try:
        async with page.expect_download(timeout=12000) as pending:
            if not (await view(page, **req)).get("clicked"):
                raise Problem("下载按钮已变化")
        download = await pending.value
        try:
            if check:
                check(download.suggested_filename)
            await download.save_as(dst)
        except (asyncio.CancelledError, SameName):
            with contextlib.suppress(BrowserError):
                await download.cancel()
            raise
        finally:
            with contextlib.suppress(BrowserError):
                await download.delete()
    except BrowserTimeout:
        raise Problem("页面未触发浏览器下载") from None


async def fetch_file(url, dst):
    stop = threading.Event()
    job = asyncio.create_task(asyncio.to_thread(fetch, url, dst, stop))
    try:
        await asyncio.shield(job)
    finally:
        stop.set()
        await asyncio.gather(job, return_exceptions=True)


async def original(page, video, dst, check=None):
    regex = r"\.(mp4|webm|mov|m4v)$" if video else r"\.(pdf|pptx?)$"
    initial = page.url
    handled, tabs = set(), set()
    for _ in range(5):
        state = await view(page)
        rows = (await page.evaluate(JS["scan"]))["rows"]
        links = [r for r in rows if re.search(regex, r["name"], re.I) and r["url"].startswith("https://")]
        if video and len(links) > 1:
            links = [r for r in links if r.get("player")]
            if len(links) != 1:
                links = []
        for row in links:
            if row["url"] in handled:
                continue
            handled.add(row["url"])
            try:
                if check:
                    check(row["name"])
                if not row.get("player") and row["url"].startswith(ORIGIN+"/"):
                    await native(page, dict(action="file", url=row["url"], name=row["name"]), dst, check)
                else:
                    await fetch_file(row["url"], dst)
                if not video:
                    doc_ext(dst)
                return True
            except (OSError, Problem, BrowserError):
                if page.url != initial:
                    raise Problem("下载时发生页面跳转")
        for i, label in enumerate(state["buttons"]):
            if (i, label) in handled or (video and re.search("课件|附件|讲义|文档|PDF|PPT", label, re.I)):
                continue
            handled.add((i, label))
            try:
                await native(page, dict(index=i), dst, check)
                if not video:
                    doc_ext(dst)
                return True
            except (Problem, BrowserError):
                if page.url != initial:
                    raise Problem("下载时发生页面跳转")
        tab = next((t for t in state["tabs"] if t not in tabs), None)
        if video or not tab:
            break
        tabs.add(tab)
        await view(page, tab=tab)
        await asyncio.sleep(1.5)
    return False


async def save_item(page, row, root, encoder, jobs, allow_record, check=None):
    src, out = root/"source.bin", root/"result.mp4"
    if row["media"] == "文档":
        if not await original(page, False, src, check):
            raise Problem("未找到可下载的 PDF、PPT 或 PPTX，请检查网页是否仅提供预览")
        return src, doc_ext(src), "文档原件"
    info = await prepare(page) if (await view(page))["video"] else {}
    duration = info.get("duration")
    parts, explicit_clear = await playlists(page, duration)
    if await original(page, True, src):
        try:
            await encoder.convert(src, out, duration)
            return out, ".mp4", "视频原件"
        except Problem as e:
            print("原件未通过校验", e)
    if duration:
        latest, declared = await playlists(page, duration)
        if latest:
            parts, explicit_clear = latest, declared
    if parts:
        try:
            await download_ts(parts, src)
            await encoder.convert(src, out, duration)
            return out, ".mp4", "标准 HLS · METHOD=NONE" if explicit_clear else "标准 HLS"
        except Problem as e:
            if explicit_clear:
                raise
            print("分片未通过校验", e)
    if not allow_record or not info:
        raise Problem("没有可用的高速来源，未录制")
    src.unlink(missing_ok=True)
    pages = [page]
    target = max(1, min(jobs, int(duration/9)))
    async def extra():
        p = await page.context.new_page()
        await goto(p, page.url)
        await check_page(p, row)
        meta = await prepare(p)
        await playlists(p, meta["duration"])
        if abs(meta["duration"]-duration) > .4:
            raise Problem("出现不同时长的播放器，已停止")
        return p
    if target > 1:
        extras = await asyncio.gather(*(extra() for _ in range(target-1)), return_exceptions=True)
        for result in extras:
            if isinstance(result, BaseException):
                raise result
            pages.append(result)
    await record(pages, info, encoder, root, out)
    return out, ".mp4", f"原速录制 {target} 路"
