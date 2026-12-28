import os
import json
import shutil
from contextlib import asynccontextmanager
from playwright.async_api import async_playwright
from media import JS, Problem
from course_site import ORIGIN


def browser_path():
    candidates = [os.getenv("COURSE_BROWSER")] if os.getenv("COURSE_BROWSER") else [
        "google-chrome-stable", "google-chrome", "chromium", "chromium-browser"]
    for program in candidates:
        if path := shutil.which(program):
            return path
    raise Problem("找不到 Chrome 或 Chromium，请运行安装脚本或设置 COURSE_BROWSER")


@asynccontextmanager
async def launch(profile, login=False, test=False):
    profile.mkdir(mode=0o700, parents=True, exist_ok=True)
    async with async_playwright() as pw:
        ctx = await pw.chromium.launch_persistent_context(
            str(profile), executable_path=browser_path(), chromium_sandbox=True,
            headless=test and os.name=="nt", accept_downloads=True,
            locale="zh-CN", viewport={"width": 1280, "height": 800},
            service_workers="block" if test else "allow",
            ignore_default_args=["--mute-audio"],
            args=["--autoplay-policy=no-user-gesture-required", "--disable-background-timer-throttling",
                  "--disable-backgrounding-occluded-windows", "--disable-renderer-backgrounding",
                  "--disable-features=AudioFocusEnforcement", "--no-default-browser-check",
                  "--disable-session-crashed-bubble", "--ozone-platform=x11"] +
                 (["--disable-gpu"] if login else []))
        try:
            await ctx.add_init_script(script=JS["playlist"]+"("+json.dumps(ORIGIN)+");")
            yield ctx
        finally:
            await ctx.close()
