"""Local media processing. Never give a remote playlist or remote URL to FFmpeg."""
import asyncio
import base64
import contextlib
import json
import math
import os
import re
import secrets
import time
from array import array
from dataclasses import dataclass
from pathlib import Path
from urllib.parse import urljoin, urlsplit
from urllib.request import build_opener, HTTPRedirectHandler

BASE = Path(__file__).resolve().parent
JS = {p.stem: p.read_text(encoding="utf-8-sig").strip() for p in (BASE / "js").glob("*.js")}


class Problem(Exception):
    pass


class Restricted(Problem):
    pass


async def process(*args):
    p = await asyncio.create_subprocess_exec(*map(str, args), stdout=asyncio.subprocess.PIPE,
                                             stderr=asyncio.subprocess.PIPE)
    try:
        stdout, stderr = await p.communicate()
    except BaseException:
        if p.returncode is None:
            with contextlib.suppress(ProcessLookupError):
                p.kill()
        await p.wait()
        raise
    if p.returncode:
        if b'No space left' in stderr:
            raise Problem("磁盘空间不足")
        raise Problem(f"{args[0]} 处理失败，请检查输入文件、编码器及磁盘空间")
    return stdout


async def ff(*args):
    await process("ffmpeg", "-nostdin", "-loglevel", "error", "-y", "-xerror", *args)


async def probe(path):
    info = json.loads(await process("ffprobe", "-v", "error", "-protocol_whitelist", "file",
                                    "-format_whitelist", "mov,matroska,mpegts", "-show_streams",
                                    "-of", "json", path))
    def track(kind):
        for s in info["streams"]:
            if s["codec_type"] == kind and not s.get("disposition", {}).get("attached_pic"):
                return s
        raise Problem("缺少视频或音频轨道")
    return track("video"), track("audio")


def rate30(v):
    return all(v.get(k) == "30/1" for k in ("avg_frame_rate", "r_frame_rate"))


async def verify(path, duration=None, frames=None):
    v, a = await probe(path)
    vd, ad = float(v.get("duration", 0)), float(a.get("duration", 0))
    if not rate30(v) or min(ad, vd) <= 0 or abs(vd-ad) > 1.5:
        raise Problem("音视频时长或 30 fps 校验失败")
    if duration and abs(vd-duration) > max(1.5, duration*.002):
        raise Problem("成品与课时时长不符")
    if frames and (int(v.get("nb_frames", 0)) != frames or abs(vd-ad) > .12 or
                   int(a["sample_rate"]) != 48000 or a["channels"] != 2):
        raise Problem("录制帧数或音频规格校验失败")


CPU = ["-c:v", "libx264", "-preset", "veryfast", "-crf", "17", "-threads", "3"]
GPU = ["-c:v", "h264_nvenc", "-preset", "p4", "-tune", "hq", "-rc", "vbr", "-cq", "18", "-b:v", "0"]
AAC = ["-c:a", "aac", "-ar", "48000", "-ac", "2", "-b:a", "256k"]
PCM = ["-f", "s16le", "-ar", "48000", "-ac", "2"]
LOCAL = ["-protocol_whitelist", "file", "-threads", "2"]


class Encoder:
    def __init__(self):
        self.codec = CPU

    async def detect(self):
        if os.getenv("COURSE_CPU") == "1":
            print("视频编码器", self.codec[1])
            return
        try:
            await ff("-f", "lavfi", "-i", "color=s=640x360", "-frames:v", "2", *GPU, "-f", "null", "-")
            self.codec = GPU
        except Problem:
            pass
        print("视频编码器", self.codec[1])

    async def encode(self, before, after):
        codec = self.codec
        try:
            await ff(*before, *codec, *after)
        except Problem:
            if codec is CPU:
                raise
            print("NVENC 不可用，切换至 CPU")
            self.codec = CPU
            await ff(*before, *CPU, *after)

    async def convert(self, src, out, duration=None):
        v, a = await probe(src)
        before = [*LOCAL, "-format_whitelist", "mov,matroska,mpegts", "-i", src,
                  "-map", "0:V:0", "-map", "0:a:0"]
        audio = ["-c:a", "copy"] if a["codec_name"] in ("aac", "mp3", "alac") else AAC
        after = [*audio, "-movflags", "+faststart", "-f", "mp4", out]
        if rate30(v) and v["codec_name"] in ("h264", "hevc", "av1"):
            await ff(*before, "-c:v", "copy", *after)
        else:
            await self.encode([*before, "-vf", "fps=30,scale=ceil(iw/2)*2:ceil(ih/2)*2,format=yuv420p"], after)
        await verify(out, duration)


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


def fetch(url, path=None, stop=None):
    u = urlsplit(url)
    if u.scheme != "https" or not u.hostname or u.username is not None or u.password is not None:
        raise Problem("仅接受 HTTPS 文件")
    with build_opener(NoRedirect).open(url, timeout=35) as resp:
        if resp.status != 200:
            raise Problem("文件不可直接下载")
        if path:
            with path.open("wb") as f:
                while not stop or not stop.is_set():
                    data = resp.read(512*1024)
                    if not data:
                        break
                    f.write(data)
            return
        data = resp.read(24*1024*1024+1)
        if (not data or len(data) > 24*1024*1024 or len(data) % 188 or
                data[::188] != b'G' * (len(data)//188)):
            raise Problem("不是标准 TS 分片")
        return data


CLEAR_TAG = "#EXT-X-KEY:METHOD=NONE"


def parse_list(url, body, duration):
    lines = [x.strip() for x in body.lstrip("\ufeff").splitlines() if x.strip()]
    # RFC 8216 §4.3.2.4. NONE cannot carry extra attributes, apply to
    # SESSION-KEY, or undo any protection seen earlier in this playlist.
    for line in lines:
        if line == CLEAR_TAG or not line.upper().startswith(("#EXT-X-KEY", "#EXT-X-SESSION-KEY")):
            continue
        tag = "会话密钥" if line.upper().startswith("#EXT-X-SESSION-KEY") else "分片密钥"
        method = re.match(r"^#EXT-X-(?:SESSION-)?KEY:METHOD=(AES-128|SAMPLE-AES|SAMPLE-AES-CTR)(?:,|$)", line)
        if method:
            raise Restricted(f"候选播放列表声明{tag}方法 {method[1]}，已跳过")
        raise Restricted(f"候选播放列表含{tag}标签，无法确认全部分片为明文，已跳过")
    parts = _parse_media(url, lines, duration)
    if CLEAR_TAG in lines and not parts:
        raise Restricted("列表声明 METHOD=NONE，但未匹配完整点播内容或时长，已跳过")
    return parts


def _parse_media(url, lines, duration):
    if not duration or not lines or lines[0] != "#EXTM3U" or "#EXT-X-ENDLIST" not in lines:
        return []
    parts, seconds, pending = [], 0., False
    for i, line in enumerate(lines):
        if line=="#EXT-X-ENDLIST" and i!=len(lines)-1:
            return []
        if line.startswith(("#EXT-X-BYTERANGE", "#EXT-X-MAP", "#EXT-X-STREAM-INF",
                            "#EXT-X-MEDIA:", "#EXT-X-GAP", "#EXT-X-I-FRAMES-ONLY")):
            return []
        if line.startswith("#EXTINF:"):
            val = line[8:].split(",")[0]
            if pending or not re.fullmatch(r"\d+(?:\.\d+)?", val) or float(val) <= 0:
                return []
            seconds += float(val)
            pending = True
        elif not line.startswith("#"):
            part = urljoin(url, line)
            u = urlsplit(part)
            if not pending or u.scheme != "https" or u.netloc != urlsplit(url).netloc or u.username is not None:
                return []
            parts.append(part)
            pending = False
    return parts if not pending and abs(seconds-duration) <= max(1.5, duration*.002) else []


async def playlists(page, duration):
    state = await page.evaluate("() => window.__courseShelfPlaylists?.()")
    found = []
    for item in (state or {}).get("items", []):
        if item["plain"]:
            body = await page.evaluate("url => window.__courseShelfPlaylists(url)", item["url"])
            parts = parse_list(item["url"], body, duration)
            if parts:
                found.append((parts, any(line.strip()==CLEAR_TAG for line in body.splitlines())))
    return found[-1] if found else ([],False)


async def download_ts(parts, path):
    async def get(url):
        for attempt in range(3):
            try:
                return await asyncio.to_thread(fetch, url)
            except OSError:
                if attempt == 2:
                    raise Problem("分片下载失败") from None
                await asyncio.sleep(attempt+1)
    start = time.monotonic()
    with path.open("wb") as f:
        for i in range(0, len(parts), 6):
            batch = await asyncio.gather(*(get(u) for u in parts[i:i+6]), return_exceptions=True)
            for data in batch:
                if isinstance(data, BaseException):
                    raise data
                f.write(data)
            if i % 60 == 0 or i+6 >= len(parts):
                print(f"分片 {min(i+6,len(parts))}/{len(parts)}，{f.tell()/1e6/max(.01,time.monotonic()-start):.1f} MB/s")


async def prepare(page):
    for _ in range(60):
        info = await page.evaluate(JS["record"], {"action": "prepare", "id": "vod"})
        if info.get("error"):
            raise Restricted(info["error"])
        if info.get("duration"):
            return info
        await asyncio.sleep(.5)
    raise Problem("未能读取点播时长，请检查登录、播放权限和浏览器编解码器")


@dataclass
class Piece:
    index: int
    start: int
    end: int
    total: int
    root: Path
    shift: int = 0

    @property
    def frames(self):
        return self.end-self.start

    @property
    def lead(self):
        return min(self.start, 90)

    def file(self, ext):
        return self.root / f"part{self.index:05d}.{ext}"


async def capture(page, part):
    key = secrets.token_hex(8)
    req = dict(id=key, action="start", offset=(part.start-part.lead)/30,
               seconds=(part.frames+part.lead)/30 + (1 if part.end == part.total else 2.5),
               quality=True, preload=True, speed=1)
    last, progress, stamp = time.monotonic(), -1, 0
    try:
        result = await page.evaluate(JS["record"], req)
        with part.file("webm").open("wb") as f:
            while True:
                if result.get("error"):
                    raise Problem(result["error"])
                if result.get("chunk"):
                    f.write(base64.b64decode(result["chunk"], validate=True))
                pos = result.get("position", 0)
                now = time.monotonic()
                if pos > progress:
                    progress, last = pos, now
                if now-last > 75:
                    raise Problem("播放器停滞超过 75 秒")
                if now-stamp >= 30 or result.get("ended"):
                    print(f"分段 {part.index+1} · {pos:.1f}/{req['seconds']:.1f} 秒 · 丢帧 {result.get('dropped',0)}")
                    stamp = now
                if result.get("ended"):
                    if not result.get("done") or pos < (part.frames+part.lead)/30-.45:
                        raise Problem("分段提前结束")
                    return
                if not result.get("more"):
                    await asyncio.sleep(.08)
                result = await page.evaluate(JS["record"], {"id": key, "action": "poll"})
    finally:
        with contextlib.suppress(Exception):
            await page.evaluate(JS["record"], {"id": key, "action": "close"})


async def encode_part(part, info, encoder):
    raw, out = part.file("webm"), part.file("mp4")
    w, h = info["width"]//2*2, info["height"]//2*2
    vf = (f"fps=30:start_time=0,tpad=stop_mode=clone:stop_duration=0.35,"
          f"trim=start_frame={part.lead}:end_frame={part.lead+part.frames},"
          f"setpts=PTS-STARTPTS,scale={w}:{h},format=yuv420p")
    await encoder.encode([*LOCAL, "-f", "matroska", "-i", raw, "-map", "0:V:0", "-filter_threads", "2", "-vf", vf],
                         ["-bf", "0", "-g", "60", "-video_track_timescale", "90000", out,
                          "-map", "0:a:0", "-c:a", "pcm_s16le", *PCM, part.file("pcm")])
    count = await process("ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries",
                          "stream=nb_frames", "-of", "csv=p=0", out)
    if int(count) != part.frames or part.file("pcm").stat().st_size/4 < (part.frames+part.lead)*1600-12000:
        raise Problem("录制片段不完整，请降低并行路数")
    raw.unlink()


def envelope(path, center, seconds):
    with path.open("rb") as f:
        f.seek((center-seconds*24000)*4)
        data = array("h", f.read(seconds*192000))
    return [math.log1p(sum(x*x for x in data[i:i+192])) for i in range(0, len(data), 192)]


def align(left, right):
    a = envelope(left.file("pcm"), (left.lead+left.frames)*1600+left.shift, 2)
    b = envelope(right.file("pcm"), right.lead*1600, 4)
    if len(a) < 1000 or len(b) < 2000:
        return 0
    mean = sum(a)/1000
    a = [x-mean for x in a]
    aa = sum(x*x for x in a)
    best, shift = .58, 0
    for i in range(1001):
        y = b[i:i+1000]
        yy = sum(x*x for x in y)-sum(y)**2/1000
        score = sum(x*t for x,t in zip(a,y))/math.sqrt(max(1., aa*yy))
        if score > best+1e-6:
            best, shift = score, (i-500)*96
    return shift


async def join_audio(parts, path):
    fade, tail = 1440, None
    with path.open("wb") as dest:
        for i, part in enumerate(parts):
            if i:
                part.shift = align(parts[i-1], part)
            with part.file("pcm").open("rb") as f:
                size = os.fstat(f.fileno()).st_size//4
                length = part.frames*1600
                start = part.lead*1600+part.shift
                if part.end == part.total:
                    start = max(part.lead*1600-12000, 0, min(start, size-length))
                f.seek(start*4)
                if tail is not None:
                    head = array("h", f.read(fade*4))
                    if len(tail) != fade*2 or len(head) != fade*2:
                        raise Problem("音轨重叠不足")
                    for j, old in enumerate(tail):
                        head[j] = round(old+(head[j]-old)*(j//2)/(fade-1))
                    dest.write(head.tobytes())
                    length -= fade
                while length:
                    await asyncio.sleep(0)
                    data = f.read(min(length, 48000*8)*4)
                    if not data:
                        if length > 12000:
                            raise Problem("音频提前结束")
                        data = bytes(length*4)
                    dest.write(data)
                    length -= len(data)//4
                tail = array("h", f.read(fade*4))


async def record(pages, info, encoder, root, out):
    total = round(info["duration"]*30)
    n = len(pages)
    count = max(1, min(total//270, n*math.ceil(total/(n*7200))))
    cuts = [round(i*total/count/30)*30 for i in range(count)]+[total]
    parts = [Piece(i, cuts[i], cuts[i+1], total, root) for i in range(count)]
    print(f"原速并行 {min(n,count)} 路，共 {count} 段，目标 {total} 帧")
    queue = iter(parts)

    async def worker(page):
        for part in queue:
            for attempt in range(2):
                try:
                    await capture(page, part)
                    await encode_part(part, info, encoder)
                    break
                except Problem as e:
                    if attempt or "保护" in str(e) or "限制" in str(e):
                        raise
                    print(f"分段 {part.index+1} 重试一次，{e}")

    tasks = [asyncio.create_task(worker(p)) for p in pages]
    try:
        await asyncio.gather(*tasks)
    finally:
        for t in tasks:
            t.cancel()
        await asyncio.gather(*tasks, return_exceptions=True)
    listing = root / "pieces.txt"
    listing.write_text("".join(f"file {p.file('mp4').name}\n" for p in parts), encoding="ascii")
    audio = root / "joined.pcm"
    await join_audio(parts, audio)
    await ff(*LOCAL, "-f", "concat", "-safe", "1", "-i", listing, *PCM, "-i", audio,
             "-map", "0:v:0", "-map", "1:a:0", "-c:v", "copy", *AAC, "-movflags", "+faststart", out)
    await verify(out, info["duration"], total)
