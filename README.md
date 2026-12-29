# 课匣 8.1 · Linux 服务器版

8.1 支持带标准 METHOD=NONE 声明的完整明文点播列表。出现加密声明、会话密钥标签、混合状态或无法判定的密钥属性时，仍会停止该视频的 HLS 归档和备用录制。提示描述候选列表中的声明，不推断全部画质或整门课程的加密状态。诊断不会保存密钥地址或标签原文。

这是独立的命令行源码发行包。使用 MobaXterm 从 Windows 操作服务器。安装需要联网，归档时服务器也必须能访问课程站点和资源服务器。无需在 Windows 上安装 Python、FFmpeg 或油猴。

内置课程为 [27零壹计算机考研408全程班](https://appmrmhrls02762.h5.xet.pomoho.com/p/course/ecourse/course_30axMiVYrLspKrLBLgS60u45dTv?sub_course_list_mode=0)。程序按网页顺序处理各阶段，默认匹配以两位或更多数字、英文句点、空白和标题开头的课时，例如 *01. 绪论*、*100. 网络层*。锁定、未开放或标题和页面类型不匹配的条目会跳过。

保留整课及单课时归档、PPT/PPTX/PDF 原件下载、MP4、30 fps 原速多路录制、目录分类、清单和跳过已完成课时。原 Windows 版仍可单独使用。Linux 版没有 Windows 图形侧栏、系统托盘、任意网页手动选区、旧版倍速模式和本地文件管理界面。登录状态和旧版任务记录不会自动迁移。

## 1　连接前准备

- 自动安装的目标环境为 **Debian 12 或 Ubuntu 22.04 / 24.04，x86_64，Python 3.10 及以上**。建议使用专属的、有 sudo 权限的普通用户。安装脚本只在安装系统软件时调用 sudo。不要以 root 运行应用。
- 安装需要系统软件源、PyPI 和浏览器来源可访问。Debian 默认使用系统 Chromium。Ubuntu 没有可用浏览器时，脚本下载并通过 apt 安装 Google Chrome 官方稳定版 deb，可能同时添加其软件更新源。已有 Chrome 或 Chromium 时优先复用。浏览器需要支持 H.264、AAC、MediaRecorder 和 captureStream。
- 初次建议 4 核、8 GB 内存起步，用 1 或 2 路验证。长视频建议先预留几十 GB 的空闲空间，成品、原件、分段和音频临时文件会同时占用磁盘。通过 df -h 查看实际容量。
- 仅在你信任的服务器上运行。浏览器登录资料保存在服务器账号目录，服务器管理员可能有权读取。仅归档获准保存的课程，确认平台允许同时播放后再增加路数。程序不提取密钥，不处理受保护的媒体。录制和跳转进度可能影响最近学习记录。

## 2　用 MobaXterm 上传

1. 启动 MobaXterm，确认右上角的 X server 已启动。选择 Session → SSH，填写 Remote host、用户名和端口。需要密钥时在 Advanced SSH settings 选择私钥。
2. 勾选 SSH 会话的 **X11-Forwarding** 后连接。左侧 SFTP 文件栏切换到当前用户主目录，拖入整个 **CourseShelf-Linux.tar.gz**。不要解压后逐个上传，也无需上传 Windows 版、用户目录或 Cookie。
3. 在右侧远程 SSH 终端执行以下命令。不要在 MobaXterm 的本地终端执行。

~~~bash
cd ~
uname -m
cat /etc/os-release
df -h ~
tar -xzf CourseShelf-Linux.tar.gz
cd ~/CourseShelf-Linux
bash install.sh
~~~

如果一并上传了同目录的校验文件，可以在解压前执行 `sha256sum -c CourseShelf-Linux.tar.gz.sha256`。安装脚本在本目录创建 .venv，换机器后应从原始压缩包重新安装，避免复制虚拟环境。脚本不会改动 SSH 配置或开放公网服务。

## 3　验证服务器环境

~~~bash
cd ~/CourseShelf-Linux
./course doctor
./course selftest
~~~

doctor 显示可用编码器、浏览器路径、FFmpeg、输出目录、剩余空间和登录用的 DISPLAY。selftest 创建临时浏览器配置和本地模拟课程，拦截模拟页全部请求，无需登录真实课程。它会检查三阶段编号、PDF 下载按钮、PPTX 识别、播放列表筛选、TS 封装、帧率转换和双路录制。成功末行会显示 20 秒、600 帧、30 fps、48 kHz 双声道且非静音。临时文件在测试后清理。

若显卡驱动或硬件编码器不稳定，可在本次命令前指定 CPU 编码。

~~~bash
COURSE_CPU=1 ./course selftest
~~~

## 4　登录并检查目录

安装前如果服务器没有 xauth，先断开并重连 SSH。请在 **tmux 外** 执行登录。

~~~bash
cd ~/CourseShelf-Linux
echo "$DISPLAY"
./course login
~~~

DISPLAY 正常时一般类似 localhost:10.0。MobaXterm 会把服务器的浏览器窗口显示在你的 Windows 桌面。使用购买课程的账号登录，确认能进入课程目录。**保留浏览器打开，回到 SSH 终端按 Enter**。程序会再次打开预设课程，显示可见阶段并正常关闭浏览器以保存当前配置。

~~~bash
./course list
./course list --phase 基础课 --kind 文档
~~~

检查各阶段和课时标题。每行开头的 12 位 ID 用于单节归档，来自课时的阶段、章节、标题和类型。list 只读目录，不会保存媒体。若页面仅展示试看内容，先确认购买账号和服务器上的会话是否有效。登录过期时重新运行 login。登录状态保存在 ~/.local/share/courseshelf/profile，勿公开、打包或分享。

## 切换课程和预建目录

默认保留示例课程。切换到其他已授权的小鹅通课程时，将整条 HTTPS 目录网址放在单引号内。请提供稳定的目录链接，避免使用临时令牌或登录回调。建议给不同课程设置独立的目录名。

~~~bash
./course use 'https://example.com/p/course/ecourse/替换成真实课程' --name '另一门课程'
./course login
./course tree
./course list --phase 复试攻略详讲
./course save --all --jobs 2
~~~

仅执行 ./course use 可恢复默认课程。设置保存在当前账号的 ~/.local/share/courseshelf/course.json。切换后需重新选择当前课时起点。

tree 会按网页顺序建立各阶段、章节、视频和文档目录，不会开始下载。课程文件夹下的 catalog.json 包含按网页顺序排列的课时和 order 序号。无阶段、无章节时分别使用“课程目录”和“未分章节”。文件夹沿用网页名称，文件系统排序不代表网页顺序。仅支持兼容目录结构及同店铺课时。

可给 tree、list、save 增加 --include-plain 参数，将明确标为视频或文档的未编号课时按章节内位置补号。请在建目录和归档时使用相同的筛选参数。--phase 可指定任意阶段名称或后缀。

## 5　从当前页开始、跳过任务和同名文件

**从当前页面开始**　先在 tmux 外运行 ./course login。登录后在弹出的浏览器打开目标视频或文档，保持该标签页可见，等标题加载完成再回到终端按 Enter。终端显示“已记录起点”后即可在普通 SSH 或 tmux 里执行以下命令。

~~~bash
cd ~/CourseShelf-Linux
./course save --from-current --jobs 2
~~~

起点保存在当前用户的 ~/.local/share/courseshelf/current.json，只存标题、页面类型和路径。再次 login 会重置起点。程序按目录顺序从该课时开始，包含该课时，视频从头保存。标题、类型与页面路径不能唯一对应时会停止。可以加 --phase 强化课 限定阶段。--from-current 与 --all、--first、--id 四选一。

**运行中跳过**　在 MobaXterm 新开一个同用户 SSH 终端，无需再次登录课程，执行以下命令。主任务会清理当前课时的临时文件，继续下一项。跳过只对本轮有效。目录扫描时没有可跳过的课时。Ctrl+C 仍用于停止整轮。

~~~bash
cd ~/CourseShelf-Linux
./course skip
~~~

**预先排除指定任务**　先运行 ./course list，再把下方的示例 ID 换成实际课时 ID。可重复指定 --skip。

~~~bash
./course save --all --skip 012345abcdef --skip fedcba987654
~~~

**重名自动跳过**　目标文件夹已有相同文件名及扩展名时，即使没有完成记录，也会保留原文件，不生成带序号的副本。不同章节或不同扩展名互不影响。文档格式可能要在下载入口才能确认。重名检查不会验证旧文件内容，若需重下损坏文件，请先将其移出目标目录。为避免覆盖，成品通过硬链接提交，请使用支持硬链接的本地文件系统，例如 ext4 或 XFS。

### 先试一节，再保存全课

建议先保存第一个已开放、尚未完成的文档，检查目录及文件内容。

~~~bash
./course save --first --kind 文档
./course status
~~~

以下命令按需选择执行。按 ID 保存时将示例替换为 list 输出的真实 ID。首个视频可能有数小时，建议先在下一节介绍的 tmux 窗口内运行。

~~~bash
./course save --id 012345abcdef --jobs 1
./course save --first --kind 视频 --jobs 2
./course save --all --phase 强化课 --kind 文档
./course save --all --phase 冲刺课 --jobs 2
./course save --all --no-record
~~~

- --no-record 只尝试直接文件和标准明文 HLS。无法高速获取的课时会列为待检查。去掉该选项重跑即可尝试备用录制。
- --jobs 控制单个视频的并行播放路数上限，范围 1 至 8。省略时按逻辑 CPU 数量的一半选取，至少 1、最多 6。按课时逐个归档，短视频自动减少路数。账号只允许一路时使用 --jobs 1。
- HLS 仅接受与课时时长匹配的标准未加密、音视频合一、同源 HTTPS TS 点播分片，最多并行下载 6 片。非标准列表无法保证高速获取。检测到加密声明、无法确认的密钥标签、播放器保护或禁止下载限制时会跳过。只有预览而没有可用下载入口的文档会进入待检查清单。
- 录制采用原速多路，每段留重叠区，按音频能量对齐并淡化接缝。优先 PCM，兼容时退回 Opus，最终为 48 kHz 双声道 AAC，目标 256 kb/s。AAC 是有损格式。视频输出 30 fps，低帧率源会重复已有帧。合适的直接文件优先复用原音轨。首次测试后请试听接缝并检查画音同步。3 小时视频在 4 路原速录制下理论采集时间约 45 分钟，另有加载、缓冲、编码和合并开销。实际速度取决于服务器及平台。

## 6　断开 SSH 后继续运行整课任务

在登录和自检完成后启动 tmux。第一条命令会进入新的终端会话。

~~~bash
tmux new -s course
~~~

在新会话内执行以下命令。需要改变输出目录时，在这里按第 7 节设置环境变量，再启动任务。

~~~bash
cd ~/CourseShelf-Linux
./course save --all --jobs 2
~~~

看到任务开始后，按 **Ctrl+B**，松开后再按 **D**。看到 detached 提示后可以关闭 SSH。浏览器在服务器的 Xvfb 虚拟显示器上运行。服务器关机、重启或管理员终止会话仍会中断任务。

重新连接 SSH 后可执行以下命令回到任务。

~~~bash
tmux ls
tmux attach -t course
~~~

停止任务时，在该会话内按 Ctrl+C。正常停止后保留成品，未完成课时下次从头处理。重新执行同一保存命令会按记录核对路径、文件大小和修改时间。已完成且未变动的文件会跳过。不要同时开启两个任务使用同一登录配置。

## 7　取回文件、日志与更换目录

默认输出位置示意如下。

~~~text
~/CourseShelf-Data/
├── catalog.json                 最近一次筛选结果
├── completed.json               已完成文件及校验信息
├── archive.log                  归档结果和待检查记录
└── 27零壹计算机考研408全程班/
    ├── 零壹408基础课/
    │   └── 网页章节名/
    │       ├── 视频/01. 绪论.mp4
    │       └── 文档/02. 讲义.pdf
    ├── 零壹408强化课/
    └── 零壹408冲刺课/
~~~

在 MobaXterm 左侧 SFTP 刷新主目录，打开 CourseShelf-Data，把成品拖回 Windows。无需下载浏览器配置、.venv 或 .work- 开头的临时目录。右侧终端可随时查看进度和磁盘。

~~~bash
cd ~/CourseShelf-Linux
./course status
tail -n 40 ~/CourseShelf-Data/archive.log
df -h ~/CourseShelf-Data
~~~

使用数据盘时，先确认目录可写。以下示例中的 /data 是已挂载且有权限的数据盘。环境变量只对当前终端及其子进程有效。重连后或新开 tmux 窗口时请设置相同的路径，保证读取同一份完成记录。

~~~bash
export COURSE_OUTPUT="/data/$USER/CourseShelf-Data"
mkdir -p "$COURSE_OUTPUT"
./course doctor
./course save --all --jobs 2
~~~

## 8　排错

| 情况 | 处理 |
|---|---|
| DISPLAY 为空或浏览器不弹出 | 启动 MobaXterm X server，勾选会话 X11-Forwarding，确认服务器装有 xauth，重新连接。在普通 SSH 会话执行 xdpyinfo。仍不行时请管理员检查 sshd 是否允许 X11Forwarding。无需手填 DISPLAY 或开放 X11 公网端口。 |
| 没有 sudo 权限 | 由管理员安装 install.sh 中列出的系统包和一个支持 H.264/AAC 的浏览器，然后按下方命令创建用户环境。 |
| 找不到浏览器或无法启动 | 确保执行账号是普通用户，浏览器沙箱可用。若 Ubuntu 上的 Snap Chromium 无法读写配置，可换用已安装的 Google Chrome 并指定 COURSE_BROWSER。 |
| 自检没有音轨或无法读取时长 | 检查浏览器编解码器、播放器音轨和系统 FFmpeg，先用支持 H.264/AAC 的系统浏览器再运行自检。 |
| 登录后仍提示授权 | 以同一个 Linux 用户启动命令，确认服务端网络和账号权限。临时会话可能不会跨浏览器重启保留。重新登录后再次核对 list。 |
| 出现卡顿、丢帧或分页播放冲突 | 降低到 --jobs 1，查看 free -h、df -h，并用 COURSE_CPU=1 排除显卡问题。 |
| 中断后重跑 | 检查 completed.json 和 archive.log。已完成课时和同名文件会自动跳过。手动跳过项会重新进入队列。强制断电可能遗留 .work- 临时目录，确认没有归档任务运行后再人工检查。 |

已有系统依赖时的手动安装方式如下。浏览器路径按实际情况调整。

~~~bash
cd ~/CourseShelf-Linux
python3 -m venv .venv
.venv/bin/python -m pip install -r requirements.txt
chmod +x course
export COURSE_BROWSER=/usr/bin/google-chrome-stable
./course doctor
./course selftest
~~~

可参考 [MobaXterm 官方文档的 X11 转发和 SSH 文件栏说明](https://mobaxterm.mobatek.net/documentation.html) 与 [Playwright 的浏览器和媒体编解码器说明](https://playwright.dev/python/docs/browsers)。
