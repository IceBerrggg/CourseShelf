# CourseShelf · 课匣 8.1

把已获准留存的小鹅通课程按网页顺序整理成目录，支持 Windows 桌面和 Linux 服务器。首次使用预填示例课程网址，需在店铺自行登录。仓库不包含任何课程媒体、登录状态或个人归档清单。

## 8.1 更新

修正 HLS 明文声明误判。完整且时长匹配的未加密点播列表允许单独的 `METHOD=NONE` 声明。若候选列表含加密声明、会话密钥标签或无法确定的属性，程序会停止该视频的 HLS 归档和备用录制。提示仅描述候选列表声明，不代表整门课程的状态。程序不提取密钥或解密媒体。

## Windows x64

在 PowerShell 执行以下命令。Windows 10/11 需要 WebView2、.NET Framework 4.8。视频处理需将 FFmpeg 和 ffprobe 加入 PATH。

```powershell
git clone --depth 1 --single-branch -b windows https://github.com/IceBerrggg/CourseShelf.git CourseShelf-Windows
cd CourseShelf-Windows
Expand-Archive -LiteralPath .\CourseShelf-Windows-x64.zip -DestinationPath .\Windows
.\Windows\CourseShelf.exe
```

也可使用 build.ps1 从源码构建。右侧输入另一门课的目录网址，指定独立的文件夹名称，再点“打开课程”。登录后可先点“按网页顺序建目录（不下载）”，核对课程目录.txt 后再开始归档。

[Windows 操作说明](windows/README.md) · [构建和测试](windows/BUILD.md)

## Linux x86_64

在 Debian 12 或 Ubuntu 22.04 / 24.04 上使用有 sudo 权限的普通账号。首次登录需要 SSH X11 转发，可用 MobaXterm。安装脚本会安装系统依赖和浏览器。

```bash
git clone --depth 1 --single-branch -b linux https://github.com/IceBerrggg/CourseShelf.git CourseShelf-Linux
cd CourseShelf-Linux
bash install.sh
./course selftest
./course login
./course tree
./course save --all --jobs 2
```

更换课程时，在 login 前执行 `./course use '课程目录网址' --name '课程名'`。仅执行 `./course use` 可恢复示例课程。详见 [Linux 与 MobaXterm 手册](linux/README.md)。

## 功能范围

- 按店铺网页实际展示的阶段和章节顺序建索引。兼容无阶段、无章节的标准课时列表。默认仅识别两位及以上数字、英文句点和空白开头的课时。可选收录无编号视频及文档。
- 保存网页提供的 PDF、PPT、PPTX 和允许保存的点播内容。按目标文件名自动跳过同名文件。支持从选定课时开始、跳过当前任务及 30 fps 并行录制。
- 目录索引只表示页面上能看到这些课时。店铺自定义模板、跨站跳转、登录失效、预览、直播和受保护媒体可能无法归档。程序不解密视频，不提取密钥。请只在平台及课程方允许的范围内使用，多路播放可能影响学习记录。
- 登录资料留在本机。请使用常规课程入口，勿将带有登录凭证的链接、用户配置、归档清单或媒体提交到仓库。

main 分支同时包含两个平台。windows 和 linux 分支可分别独立克隆。
