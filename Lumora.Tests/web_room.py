"""使用独立的无头浏览器和隔离数据库，双向验证拾光网页与原生播放器。"""

import asyncio
import re
from pathlib import Path

from playwright.async_api import Page, async_playwright


async def check_browser(work: Path, address: str, password: str, output: Path) -> None:
    async with async_playwright() as pw:
        browser = await pw.chromium.launch(channel="chrome", headless=True)
        try:
            page = await browser.new_page(viewport={"width": 1280, "height": 800})
            page.set_default_timeout(18000)
            await exercise(page, work, address, password, output)
            # 播放器已通过“返回详情”正常退出，再卸载页面和关闭浏览器。
            await page.goto("about:blank")
            await page.close()
        finally:
            await browser.close()


async def exercise(page: Page, work: Path, address: str, password: str, output: Path) -> None:
    def signal(key: str, value: str = "ok") -> None:
        path = work / key
        temp = path.with_suffix(".tmp")
        temp.write_text(value, encoding="utf-8")
        temp.rename(path)

    async def wait(key: str) -> str:
        async with asyncio.timeout(45):
            while not (work / key).exists():
                await asyncio.sleep(0.06)
        return (work / key).read_text(encoding="utf-8")

    def button(name: str):
        return page.get_by_role("button", name=name, exact=True).first

    async def video(query: str) -> None:
        await page.wait_for_function(
            f"()=>{{const v=document.querySelector('video');return v && ({query})}}",
        )

    async def leave_player() -> str:
        # 走真实的卸载路径，确保停止上报成功再重新进场或结束浏览器。
        await button("一起看").wait_for()
        async with page.expect_request_finished(
            lambda request: request.method == "POST"
            and request.url.split("?", 1)[0].lower().endswith("/sessions/playing/stopped")
        ) as stopped:
            await button("返回详情").click()
        request = await stopped.value
        response = await request.response()
        assert response and response.ok, "网页停止上报失败"
        event = request.post_data_json
        assert str(event["ItemId"]) == "7004101" and event["PlaySessionId"], "停止上报关联错误"
        await page.wait_for_url(address + "play/7004101")
        await media.wait_for(state="detached")
        await button("继续播放").wait_for()
        return event["PlaySessionId"]

    media = page.locator("video")
    invite = await wait("invite")
    assert re.fullmatch(re.escape(address) + r"watch#together=[A-Z2-9]{10}", invite)
    await page.goto(invite)
    await page.locator("input[name=username]").fill("同行者")
    await page.locator("input[name=password]").fill(password)
    await page.locator("input[name=password]").press("Enter")
    await button("加入房间").click()
    await video("v.readyState>=2 && v.paused")
    await button("一起看 · 房主已暂停").click()
    await page.get_by_text("从电脑发来问候").first.wait_for()
    await page.get_by_label("房间消息").fill("网页也准备好了")
    await page.get_by_label("房间消息").press("Enter")
    await button("收起一起看").click()
    await video("!v.paused && v.currentTime>0.5")
    signal("playing")
    await video("v.currentTime>=21 && v.playbackRate===1.5")
    signal("web-seek")
    await video("v.paused && !v.seeking")
    await page.wait_for_timeout(500)
    signal("web-paused", str(await media.evaluate("v=>v.currentTime")))
    first_session = await leave_player()
    print("通过 · 浏览器实际加入、收发消息并跟随 Windows 房主", flush=True)
    await button("继续播放").click()
    await video("v.readyState>=2 && v.currentTime>=20 && v.currentTime<35")
    await button("一起看").click()
    await button("暂停并创建房间").click()
    await button("复制邀请链接").wait_for()
    code = await page.locator("p").filter(has_text=re.compile(r"^[A-Z2-9]{10}$")).first.inner_text()
    signal("web-code", code)
    await wait("ready")
    await page.get_by_label("房间消息").fill("这次由网页控制播放")
    await button("发送消息").click()
    await button("收起一起看").click()
    await button("播放").click()
    await media.evaluate("v=>{v.currentTime=41;v.playbackRate=1.25}")
    await wait("following")
    await media.evaluate("v=>v.pause()")
    signal("host-paused", str(await media.evaluate("v=>v.currentTime")))
    await wait("finish")
    await button("一起看 · 我是房主").click()
    await page.screenshot(path=output / "party-web-host.png")
    await button("结束房间").click()
    await button("确认").click()
    second_session = await leave_player()
    assert second_session != first_session, "网页第二次进入播放仍复用已停止的旧会话"
    print("通过 · 浏览器实际建房、控制及解散，两次返回详情均完成独立会话的停止上报", flush=True)
