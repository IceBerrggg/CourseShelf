# 编译与测试

7.1 的默认回归还会从模拟强化课文档开始，检查包含当前课时、跳过进行中的任务、继续处理下一章、停止整轮、保留无索引同名视频、手动导入同名保护及单节录制重名保护。取消下载和取消录制使用独立的测试章节。

在 Windows x64 上用 PowerShell 运行 .\build.ps1。脚本下载并核验固定版本的 Microsoft.Web.WebView2 NuGet 包，使用 Windows .NET Framework 自带的 C# 编译器生成 Windows\CourseShelf.exe，复制 WebView2 程序集、加载库和许可证。HTML 和 JavaScript 已嵌入 exe。

测试需要 FFmpeg 以及 WebView2 运行时。在此目录运行下列命令。测试版会打开透明测试窗体，在随机回环端口提供仅供测试使用的课程网页，使用独立的临时浏览器配置和文件目录，输出日志及截图到 build\test。正式版不包含模拟服务器。

    .\build.ps1 -Test
    ffmpeg -loglevel error -f lavfi -i color=c=teal:s=160x120:d=0.5 -vcodec libx264 -y build\test\sample.mp4
    ffmpeg -loglevel error -f lavfi -i color=c=teal:s=160x120:d=0.5 -vcodec libvpx -y build\test\sample.webm
    ffmpeg -v error -f lavfi -i testsrc2=size=480x270:rate=24 -f lavfi -i sine=frequency=500:sample_rate=48000 -t 32 -c:v libx264 -pix_fmt yuv420p -c:a aac -movflags +faststart -y build\test\playback.mp4
    ffmpeg -v error -i build/test/playback.mp4 -c:v libx264 -preset ultrafast -g 48 -c:a copy -hls_time 2 -hls_list_size 0 -hls_playlist_type vod -hls_segment_filename 'build/test/seg%03d.ts' -y build/test/demo.m3u8
    Start-Process -FilePath .\build\test\CourseShelf.exe -WindowStyle Hidden -Wait
    Get-Content build\test\test.log

运行测试程序时加 --speed-test 可单独试录本地 6×、8× 样本。完整回归测试的日志末尾应显示 PASS ALL。覆盖可见链接和普通视频识别、去重、批量保存、网页原生下载、错误内容过滤、中文目录、网页打印、网址参数过滤、文件冲突和取消下载。整课测试使用本地模拟登录门槛、HttpOnly 测试 Cookie、折叠目录、三阶段切换、两位和三位课时编号、排除无效标题、下载按钮、标题错配、仅限在线的播放器、手动辅助识别和 WebM 转 MP4。MP4、WebM 和 PDF 使用本地生成的样本，PPT 和 PPTX 使用仅供测试格式识别、传输和归档的二进制样本，未测试 PowerPoint 渲染。高速下载测试使用 16 片本地 HLS，模拟临时错误和乱序返回，校验并发、重试、MP4 双轨时长和取消清理，并排除加密标记、直播、范围请求和跨站分片。另有页面加载起始阶段的 Fetch、XHR、二进制响应、查询参数、相对地址、去重、页面内切课清空、标题选择和仅用页面脚本提供的播放列表生成 MP4 测试。默认测试不依赖真实店铺或用户登录。

测试版可选参数 --public-page 使用独立测试浏览器配置，只查看预设课程的公开页面并在日志记录可见内容和授权提示识别结果。此模式需要网络。正式版不包含该测试入口。测试版的 --catalog-check 会使用本机课匣浏览器登录状态，逐章核对真实目录并在三个阶段各抽测一份文档。同时传入 --catalog-check --hls-check 可只检查基础课首节是否匹配普通 HLS，跳过文档抽测。只在获准使用对应课程账号时单独运行，可能更新网页最近学习记录。

## 长视频专项测试

先编译测试版。在没有长视频样本时运行一次生成脚本，生成带计时画面的 1080p、每秒 2 帧、3 小时 33 分钟测试片。源文件和 1,278 个十秒分片约占 1.85 GB。浏览器通过本机回环访问测试服务器，关闭备用录制，点击单节保存。耗时包括识别、传输、合并和成品校验，不含样本生成和公网传输。一次运行还需要约 2 GB 临时存储。

    .\build.ps1 -Test
    .\tests\MakeLongFixture.ps1
    Start-Process -FilePath .\build\test\CourseShelf.exe -ArgumentList "--long-local" -WindowStyle Hidden -Wait
    Get-Content build\test\test.log -Tail 12

已获授权的真实课程可单独运行测试版并传入 --catalog-check --long-check --interactive。请在测试窗口里登录，返回课程目录。此模式在三阶段各抽查第一章视频中首个已解锁课时，遇到超过 3 小时且支持直接保存的课时即尝试导出，首个成功后停止，不启动备用录制。测试可能更新学习记录。结果在测试版同目录的 test.log 中，测试文件保存在日志首行所示的测试目录下。

## 首节回放实测

以下参数只用于本机已有授权的基础课首节实验，可能改变网页的学习进度。该段仅说明早期倍速实验，正式版的 30 帧模式使用独立的原速并行实现。仅用于允许录制且允许同时播放的普通网页回放。需等待前一次测试完全退出后再运行下一项。

- 测试版参数 --catalog-check --video-check --whole-playback 在同一浏览器中通过最多四个网页播放器按时间段采集首节。加 --one-player 可限定为一个播放器。每段约 355 秒，成功片段保存在 build/test/capture-* 下，按顺序合并到实测导出目录。实验目录按标题和时长命名，会复用先前完成的片段，不能跨课程混用。
- 此次首节流媒体时长为 12780.166 秒。追加 --joins 会对这节课的 35 个接缝分别补录 30 秒，并单独复核两段静音。此步骤的数据保存在同一试验目录中，不自动改动已合并的视频。
- 本次音频补拼和独立校验另用 FFmpeg 和 Python 在本机完成。tests/junctions.py 是针对该节具体时长、分段和已生成文件的复核脚本，依赖 NumPy 和 SciPy。请从课匣工程根目录运行。参数 fix 计算两侧声音的时间偏移，生成各接缝修订数据。确认所有位置都已匹配后，参数 assemble 按顺序生成 16 kHz 单声道浮点 PCM 文件 patched.raw，供重新封装使用。源视频轨保留。不得把本次实测时间当成正式版单路录制的速度。

## 7.0 原速并行验证

测试版的 --quality-local 可单独测试默认原速并行、30 fps 输出、取消和旧版录制。若 build/test/playback30.mp4 存在，备用录制测试优先使用这个 32 秒的运动和扫频样本。

    ffmpeg -v error -nostdin -f lavfi -i testsrc2=size=1280x720:rate=30 -f lavfi -i "aevalsrc=0.12*sin(2*PI*(300*t+80*t*t)):s=48000" -t 32 -c:v libx264 -threads 6 -preset veryfast -crf 21 -pix_fmt yuv420p -c:a aac -b:a 192k -movflags +faststart -y build/test/playback30.mp4

已获授权并支持并行播放的课程可用测试版参数 --catalog-check --video-check --quality-check 对基础课第一节第 45 分钟起的 128 秒进行原速并行采样，追加 --eight 使用 8 路。仅用于测试，可能更新学习进度。测试日志中 rate 是网页播放质量计数器在该时段的帧数除以时长，包含丢弃帧。最终帧率和时长以 ffprobe 校验为准。
