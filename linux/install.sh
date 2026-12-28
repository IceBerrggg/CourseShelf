#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "$0")"
if [[ $(id -u) == 0 ]]; then
    echo "请以有 sudo 权限的普通用户安装，不要执行 sudo ./install.sh。" >&2
    exit 1
fi
source /etc/os-release
if [[ "$ID" != debian && "$ID" != ubuntu ]]; then
    echo "安装脚本适用于 Debian 或 Ubuntu，其他发行版请参考 README.md 手动安装。" >&2
    exit 1
fi
if [[ $(uname -m) != x86_64 ]]; then
    echo "本发行包的自动安装面向 x86_64，其他架构请手动配置浏览器和依赖。" >&2
    exit 1
fi
sudo apt-get update
sudo apt-get install -y ca-certificates python3 python3-venv python3-pip ffmpeg fonts-noto-cjk \
    xvfb xauth x11-utils tmux util-linux curl
python3 -c 'import sys; sys.exit(0 if sys.version_info >= (3,10) else "需要 Python 3.10+")'
if ! command -v google-chrome-stable >/dev/null && ! command -v google-chrome >/dev/null &&
   ! command -v chromium >/dev/null && ! command -v chromium-browser >/dev/null && [[ -z "${COURSE_BROWSER:-}" ]]; then
    if [[ "$ID" == debian ]]; then
        sudo apt-get install -y chromium
    else
        echo "Ubuntu 未找到浏览器，即将安装 Google Chrome 官方稳定版及其系统依赖。"
        tmp=$(mktemp -d)
        trap 'rm -f -- "$tmp/chrome.deb"; rmdir -- "$tmp"' EXIT
        curl -fSL --proto '=https' --proto-redir '=https' --retry 2 \
             https://dl.google.com/linux/direct/google-chrome-stable_current_amd64.deb -o "$tmp/chrome.deb"
        sudo apt-get install -y "$tmp/chrome.deb"
    fi
fi
python3 -m venv .venv
.venv/bin/python -m pip install --disable-pip-version-check -r requirements.txt
chmod +x course
./course doctor
echo "安装完成。先执行 ./course selftest，再通过 X11 执行 ./course login。"
