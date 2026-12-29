"""Local integration fixture. Intercept all browser requests in a temporary profile."""
import asyncio
import re
from types import SimpleNamespace
from unittest.mock import patch
import zipfile
from course_site import ORIGIN, URL, index, open_row, save_item, doc_ext
PHASES = ("选修课","冲刺课","复试攻略")
from course_site import current_anchor, from_anchor, SameName
from media import Problem, Restricted, ff, parse_list, verify, process

CATALOG = """
<div class="catalog_box">
%s
<div class="chapter_box"><div class="chapter_title">测试章 (2小节)</div>
<div class="sections_list_item"><span class="sections_title_info" onclick="location.href='/video/test'">01. 视频测试</span><span class="secitons_type">回放</span></div>
<div class="sections_list_item"><span class="sections_title_info" onclick="location.href='/document/test'">02. 资料测试</span><span class="secitons_type">课件</span></div>
<div class="sections_list_item"><span class="sections_title_info">1. 无效课时</span><span class="secitons_type">课件</span></div>
</div></div>
<script>document.querySelectorAll('.subcourse-card__wrapper').forEach(el=>el.onclick=()=>{
document.querySelector('.subcourse-card__selected').classList.remove('subcourse-card__selected')
el.classList.add('subcourse-card__selected')})</script>
""" % "".join('<div class="subcourse-card__wrapper %s"><div class="subcourse-card__title">模拟%s</div>2小节</div>' %
              ("subcourse-card__selected" if i==0 else "", p) for i,p in enumerate(PHASES))
DOC = """<title>02. 资料测试</title><button onclick="document.querySelector('a').click()">下载文档</button>
<a download="test.pdf" style="display:none"></a>
<script>document.querySelector('a').href=URL.createObjectURL(new Blob(['%PDF-1.4 fixture %%EOF'],{type:'application/pdf'}))</script>"""
VIDEO = """<title>01. 视频测试</title><video src="/sample.mp4" preload="auto" width="480"></video>"""


def require(test, msg):
    if not test:
        raise Problem("自检失败，"+msg)


async def queue_test(page, rows, root, encoder):
    import main as app
    old = app.OUTPUT, app.STATE
    app.OUTPUT, app.STATE = root/"output",root/"state"
    args = SimpleNamespace(jobs=1,no_record=False)
    try:
        doc = rows[1]
        anchor = await current_anchor(page.context)
        require(anchor and anchor["media"]=="文档","当前文档页面识别")
        selected = await from_anchor(page, rows[:2],anchor)
        require(selected == [doc],"从当前文档开始")
        async def request():
            for _ in range(300):
                if any(p.stat().st_size for p in app.OUTPUT.rglob("part*.webm")):
                    app.request_skip()
                    return
                await asyncio.sleep(.1)
            raise Problem("未检测到正在写入的录制文件")
        pending = asyncio.create_task(request())
        try:
            await app.save_one(page,rows[0],args,encoder)
        except app.Skipped:
            pass
        else:
            raise Problem("未跳过任务")
        finally:
            await pending
        require(not list(app.OUTPUT.rglob(".work-*")),"清理跳过项")
        video = await current_anchor(page.context)
        require(video and video["media"]=="视频","当前视频页面识别")
        require(await from_anchor(page,rows[:2],video)==rows[:2],"包含视频起点及后续文档")
        path, _ = await app.save_one(page,doc,args,encoder)
        require(path.exists(),"跳过后继续处理下一项")
        path.write_bytes(b"existing file")
        try:
            await app.save_one(page,doc,args,encoder)
        except SameName:
            pass
        else:
            raise Problem("已有文档未跳过")
        require(path.read_bytes()==b"existing file" and len(list(app.OUTPUT.rglob("*.pdf")))==1,"重名不覆盖")
        mp4 = app.target(rows[0],".mp4")
        mp4.touch()
        require(app.existing(rows[0]) and not app.existing(rows[2]),"重名仅限同一目录")
        print("当前页面起点、手动跳过、继续下一项和同名保护通过")
    finally:
        app.OUTPUT, app.STATE = old


async def run(context, root, encoder):
    url = ORIGIN+"/list.m3u8"
    data = "#EXTM3U\n#EXTINF:20,\nx.ts\n#EXT-X-ENDLIST"
    require(parse_list(url, data, 20) == [ORIGIN+"/x.ts"], "标准列表")
    require(not parse_list(url, data.replace("x.ts", "https://other.invalid/x.ts"), 20), "跨站列表")
    require(not parse_list(url, data, 60), "时长筛选")
    none = "#EXT-X-KEY:METHOD=NONE"
    clear = data.replace("#EXTINF",none+"\n#EXTINF")
    require(parse_list(url, clear, 20)==[ORIGIN+"/x.ts"],"明确声明明文的列表")
    blocked = ["#EXT-X-KEY:METHOD=AES-128", "#EXT-X-KEY:METHOD=SAMPLE-AES",
               "#EXT-X-KEY:METHOD=UNKNOWN", "#EXT-X-SESSION-KEY:METHOD=NONE",
               "#EXT-X-SESSION-KEY:METHOD=SAMPLE-AES", none+',URI="not-for-logs"',
               none+",METHOD=AES-128", "#EXT-X-KEY:", "#EXT-X-KEY:METHOD=none"]
    for tag in blocked:
        for playlist in (clear.replace(none,tag+"\n"+none),clear+"\n"+tag):
            try:
                parse_list(url,playlist,20)
            except Restricted as err:
                require("not-for-logs" not in str(err),"日志泄漏标签参数")
            else:
                raise Problem("自检失败，受限列表未跳过")
    print("HLS 明文声明、混合声明、会话标签和异常属性检查通过")
    ppt = root/"test.pptx"
    with zipfile.ZipFile(ppt, "w") as z:
        for key in ("ppt/presentation.xml", "[Content_Types].xml"):
            z.writestr(key, "<xml/>")
    require(doc_ext(ppt) == ".pptx", "PPTX 检测")
    clip = root/"sample.mp4"
    await ff("-f", "lavfi", "-i", "testsrc2=s=480x270:r=15:d=20", "-f", "lavfi", "-i",
             "sine=f=523:r=48000:d=20", "-c:v", "libx264", "-preset", "ultrafast",
             "-c:a", "aac", "-movflags", "+faststart", clip)
    await encoder.convert(clip, root/"converted.mp4", 20)
    print("本地 15 → 30 fps 转换通过")
    ts = root/"sample.ts"
    await ff("-i", root/"converted.mp4", "-c", "copy", "-f", "mpegts", ts)
    await encoder.convert(ts, root/"remux.mp4", 20)
    print("明文 TS → MP4 封装通过")
    payload = clip.read_bytes()
    async def route(r):
        u = r.request.url
        if u == url:
            return await r.fulfill(body=clear, content_type="application/vnd.apple.mpegurl")
        if u == ORIGIN+"/sample.mp4":
            m = re.match(r"bytes=(\d+)-(\d*)", r.request.headers.get("range", ""))
            headers = {"Accept-Ranges":"bytes"}
            start, end = 0, len(payload)-1
            if m:
                start, end = int(m[1]), min(int(m[2] or end), end)
                headers["Content-Range"] = f"bytes {start}-{end}/{len(payload)}"
            return await r.fulfill(status=206 if m else 200, content_type="video/mp4", headers=headers,
                                   body=payload[start:end+1])
        if u == ORIGIN+"/test.pdf":
            return await r.fulfill(body=b"%PDF-1.4\nfixture\n%%EOF", content_type="application/pdf",
                                   headers={"Content-Disposition":"attachment; filename=test.pdf"})
        body = {URL:CATALOG, ORIGIN+"/video/test":VIDEO, ORIGIN+"/document/test":DOC}.get(u)
        if body:
            return await r.fulfill(body='<meta charset="utf-8">'+body, content_type="text/html; charset=utf-8")
        await r.abort()
    await context.route("**/*", route)
    page = context.pages[0] if context.pages else await context.new_page()
    rows, warnings = await index(page)
    require(len(rows)==6 and not warnings and all(x["name"].startswith(("01. ", "02. ")) for x in rows),
            "三个阶段与编号规则")
    print("三个阶段及编号筛选通过")
    require([r["phase"] for r in rows[::2]]==["模拟"+p for p in PHASES],"阶段顺序")
    from media import JS
    flat = await context.new_page()
    await flat.set_content('<div class="catalog_box"><div class="sections_list_item"><b class="sections_title_info">复试策略</b><span class="sections_type">视频</span></div></div>')
    simple=await flat.evaluate(JS["stages"],dict(phase="课程目录",chapter="未分章节",includePlain=True))
    require(simple["items"][0]["name"]=="01. 复试策略","无阶段、无章节、无编号")
    await flat.close()
    await page.bring_to_front()
    item = await open_row(page, rows[1])
    _, ext, _ = await save_item(item, rows[1], root, encoder, 1, False)
    require(ext==".pdf", "文档下载")
    print("页面下载按钮与 PDF 检查通过")
    await queue_test(page,rows,root,encoder)
    item = await open_row(page, rows[0])
    await item.evaluate("async url => (await fetch(url)).text()", url)
    await item.wait_for_function("() => window.__courseShelfPlaylists().items.some(x => x.plain)")
    def fixture_fetch(part):
        require(part==ORIGIN+"/x.ts","分片地址")
        return ts.read_bytes()
    with patch("media.fetch",fixture_fetch):
        exported, _, how = await save_item(item, rows[0], root, encoder, 1, False)
    require("METHOD=NONE" in how,"明确声明明文的 HLS 导出")
    await verify(exported,20)
    print("明确声明明文的 HLS 导出 MP4 通过")
    item = await open_row(page, rows[0])
    out, _, method = await save_item(item, rows[0], root, encoder, 2, True)
    await verify(out, 20, 600)
    require("2 路" in method, "并行录制")
    pcm = await process("ffmpeg", "-v", "error", "-i", out, "-map", "0:a", "-f", "s16le", "-")
    require(all(any(pcm[i:i+192000]) for i in range(0, 19*192000, 192000)), "录制音轨为空")
    print("自检通过 · 模拟课程 20 秒 / 双路 / 600 帧 / 30 fps / 48 kHz 双声道 / 非静音")
