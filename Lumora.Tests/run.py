"""隔离运行 Windows 客户端与当前代码库的 FastAPI、SQLite 和真实 libmpv。"""

import asyncio
import gc
import json
import math
import os
import random
import re
import secrets
import shutil
import socket
import subprocess
import sys
import time
from datetime import datetime
from pathlib import Path
from tempfile import TemporaryDirectory

import uvicorn
from PIL import Image, ImageDraw, ImageFont, ImageOps

HERE = Path(__file__).resolve().parent
ROOT = Path(os.environ.get("LUMORA_SERVER_ROOT") or HERE.parents[1] / "Lumora").resolve()
sys.path.insert(0, str(ROOT))

from app.config import Settings  # noqa: E402
from app.db import Database  # noqa: E402
from app.factory import create_app  # noqa: E402
from app.models import Library, MediaItem, MediaMarker, User, UserLibraryAccess  # noqa: E402
from app.services.auth import hash_password  # noqa: E402
from app.services.catalog.people import sync_item_people  # noqa: E402
from tests.support.auth import seed_user_tokens  # noqa: E402


def video(folder: Path, *, panorama: bool = False, english: bool = False) -> Path:
    path = folder / "光影 测试.mkv"
    sub = folder / "字幕.srt"
    sub.write_text(
        "1\n00:00:00,000 --> 00:01:24,000\nThe first star is out.\n" if english else
        "1\n00:00:00,200 --> 00:00:10,000\n拾光 · 字幕测试\n", encoding="utf-8",
    )
    source = ["-f", "lavfi", "-i", "testsrc2=s=640x360:r=24:d=85"]
    if panorama:
        with Image.open(HERE.parent / "Lumora.Windows" / "Twilight.jpg") as image:
            ImageOps.fit(image, (640, 360)).save(folder / "山景.png")
        source = ["-loop", "1", "-framerate", "24", "-t", "85", "-i", str(folder / "山景.png")]
    subprocess.run(
        [
            shutil.which("ffmpeg") or str(ROOT / "media-tools/win_x64/ffmpeg.exe"),
            "-v", "error", *source,
            "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo:d=85", "-i", str(sub),
            "-map", "0:v", "-map", "1:a", "-map", "1:a", "-map", "2:s",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-preset", "ultrafast",
            "-crf", "24", "-g", "48",
            "-c:a", "aac", "-c:s", "srt", "-metadata:s:a:0", "language=zho",
            "-metadata:s:a:1", "language=eng",
            *(["-metadata:s:s:0", "language=eng"] if english else []), str(path),
        ],
        check=True,
    )
    return path


def make_poster(folder: Path, number: int, name: str) -> str | None:
    """使用仓库自有插画制作隔离测试库的封面，保留无图条目。"""
    if number in (2, 9):
        return None
    path = folder / f"cover-{number}.jpg"
    assets = ROOT / "frontend-next/src"
    with Image.open(HERE.parent / "Lumora.Windows" / "Twilight.jpg") as source:
        scene = source.convert("RGB")
        center = 0.5
        if number in (0, 3, 4, 7, 8):
            with Image.open(assets / "features/settings/theme-scenes.webp") as sheet:
                w, h = sheet.width // 2, sheet.height // 2
                x, y = w if number in (7, 8) else 0, h if number in (4, 8) else 0
                scene = sheet.crop((x, y, x + w, y + h)).convert("RGB")
                center = 0.77
        if number in (5, 6):
            with Image.open(assets / "shared/ui/tide/moonrise.webp") as sea:
                scene = sea.convert("RGB")
                center = 0.66
        if number in (3, 6):
            ImageOps.fit(scene, (640, 360)).save(path, quality=92)
            return str(path)
        if number in (0, 1, 4, 5):
            scene.save(folder / f"scene-{number}.jpg", quality=96)
        if number == 12:
            scene = ImageOps.colorize(scene.convert("L"), "#0a1e29", "#f7edde", "#439773")
        art = ImageOps.fit(scene, (360, 540), centering=(center, 0.5))
        if number == 10:
            art = Image.new("RGB", (360, 540), "#171d34")
            draw = ImageDraw.Draw(art)
            for y in range(540):
                color = (40 + y // 4, 25 + y // 6, 65 + y // 8)
                draw.line([(0, y), (360, y)], fill=color)
            draw.ellipse((80, 100, 280, 300), fill="#f0b08e")
            rng = random.Random(37)
            for x in range(0, 359, 30):
                top = rng.randrange(210, 392)
                draw.rectangle((x, top, x + 30, 540), fill="#1d1b32")
                for k in range(19):
                    if rng.choice([True, False]):
                        draw.rectangle((x + 10, top + k * 22 + 7, x + 17, top + k * 22 + 10),
                                       fill="#fbce87")
        if number == 11:
            art = Image.new("RGB", (360, 540), "#102b39")
            draw = ImageDraw.Draw(art)
            for i in range(225):
                t = i / 15
                radius = 152 - i / 2
                x = 180 + math.cos(t) * radius
                y = 270 + math.sin(t) * radius
                draw.ellipse((x - 62, y - 75, x + 62, y + 75),
                             outline=(25 + i, 136 + i // 2, 177 - i // 3))
        draw = ImageDraw.Draw(art, "RGBA")
        for y in range(340, 540):
            draw.line((0, y, 360, y), fill=(7, 9, 22, y - 340))
        font_dir = Path(os.environ.get("WINDIR", "C:/Windows")) / "Fonts"
        try:
            title = ImageFont.truetype(str(font_dir / "msyhbd.ttc"), 43)
            small = ImageFont.truetype(str(font_dir / "arial.ttf"), 14)
            draw.text((180, 436), " ".join(name), anchor="mm", font=title, fill="#fff8eb")
            draw.text((180, 488), "L U M O R A   /   C I N E M A", anchor="mm", font=small,
                      fill="#ece1d0")
        except OSError:
            pass  # 无中文字体的测试环境仍可运行图片解码验收。
        art.save(path, quality=94)
    return str(path)


def probe(path: Path) -> list[dict]:
    return json.loads(subprocess.check_output([
        shutil.which("ffprobe") or str(ROOT / "media-tools/win_x64/ffprobe.exe"),
        "-v", "error", "-show_streams", "-of", "json", str(path),
    ]))["streams"]


async def prepare(
    root: Path, password: str, web: Path | None = None, theater: Path | None = None,
    *, playback: bool = False,
) -> tuple[Settings, Path]:
    movies = root / "movies"
    movies.mkdir()
    path = video(movies)
    episode_clip = video(root, panorama=True, english=playback)
    # 下一集将英语从第二音轨移到第三音轨，确保没有沿用上集的轨道编号。
    alternate = root / "音轨重排.mkv"
    subprocess.run([
        shutil.which("ffmpeg") or str(ROOT / "media-tools/win_x64/ffmpeg.exe"),
        "-v", "error", "-i", str(episode_clip), "-map", "0:v", "-map", "0:a:0",
        "-map", "0:a:0", "-map", "0:a:1", "-map", "0:s", "-c", "copy",
        "-metadata:s:a:1", "language=jpn", "-disposition:a:1", "0", str(alternate),
    ], check=True)
    sidecar = path.with_suffix(".zh.srt")
    sidecar.write_text(
        "1\n00:00:00,000 --> 00:01:20,000\n拾光外挂字幕验收\n", encoding="utf-8",
    )
    sources = {3: episode_clip, 6: alternate}
    streams = {clip: probe(clip) for clip in (path, episode_clip, alternate)}
    durations = {}
    if playback:
        short = root / "短版.mkv"
        subprocess.run([
            shutil.which("ffmpeg") or str(ROOT / "media-tools/win_x64/ffmpeg.exe"),
            "-v", "error", "-i", str(episode_clip), "-t", "12",
            "-map", "0:v", "-map", "0:a", "-c", "copy", str(short),
        ], check=True)
        sources.update({4: alternate, 5: short})
        streams[short] = probe(short)
        durations[5] = 12
    if theater:
        from theater_fixture import add_media

        durations = add_media(root, theater, sources, streams, probe)
    if web:
        # 网页直接播放带静音音轨的 MP4，避免将转码启动开销计入房间同步。
        clip = root / "跨端联调.mp4"
        subprocess.run([
            shutil.which("ffmpeg") or str(ROOT / "media-tools/win_x64/ffmpeg.exe"),
            "-v", "error", "-i", str(episode_clip), "-map", "0:v:0", "-map", "0:a:0",
            "-c", "copy", "-movflags", "+faststart", str(clip),
        ], check=True)
        sources[4] = clip
        streams[clip] = probe(clip)
    settings = Settings(
        environment="test",
        database_url=f"sqlite:///{root / 'library.db'}",
        instance_dir=root / "instance",
        data_dir=root / "data",
        frontend_dist=web or root / "frontend",
        logs_dir=root / "logs",
        library_watch_enabled=False,
        media_roots=str(movies),
        admin_username="admin",
        admin_password=password,
    )
    await seed_user_tokens(settings)
    database = Database(settings)
    try:
        async with database.session() as session:
            session.add(Library(
                id="cinema", name="家庭影院", path=str(movies), enabled=True,
                marker_intro_enabled=playback, marker_credits_enabled=playback,
            ))
            session.add_all([
                User(id="visitor", username="同行者", password_hash=hash_password(password)),
                User(id="outside", username="无权限", password_hash=hash_password(password)),
            ])
            await session.flush()
            session.add(UserLibraryAccess(user_id="visitor", library_id="cinema"))
            for number, (name, kind) in enumerate([
                ("远山来信", "Movie"), ("山海之间", "Series"), ("第一季", "Season"),
                ("星空", "Episode"), ("日落之后", "Movie"), ("远方的海", "Movie"),
                ("归途", "Episode"), ("城市微光", "Movie"), ("行星轨道", "Movie"),
                ("旧日回声", "Movie"), ("黎明公路", "Movie"), ("潮汐", "Movie"),
                ("林间漫步", "Movie"),
            ]):
                clip = sources.get(number, path)
                target = path if number == 0 else movies / f"{name}{clip.suffix}"
                cover = make_poster(movies, number, name)
                scene = movies / f"scene-{number}.jpg"
                if kind in ("Series", "Season"):
                    target = movies / name
                    target.mkdir()
                    if cover:
                        os.link(cover, target / "poster.jpg")
                        cover = str(target / "poster.jpg")
                    if scene.exists():
                        os.link(scene, target / "fanart.jpg")
                        scene = target / "fanart.jpg"
                elif number > 0:
                    os.link(clip, target)
                tracks = streams[clip].copy()
                if playback and kind == "Episode":
                    external = target.with_suffix(".zh-Hans.srt")
                    external.write_text(
                        "1\n00:00:00,000 --> 00:01:24,000\n第一颗星星亮了。\n", encoding="utf-8",
                    )
                    tracks.append({
                        "Index": len(tracks), "Type": "Subtitle",
                        "Codec": "subrip", "Language": "zho",
                        "DisplayTitle": "简体中文", "IsExternal": True, "Source": "sidecar",
                        "ExternalPath": str(external),
                    })
                if number == 0:
                    tracks.append({
                        "Index": 4, "Type": "Subtitle", "Codec": "subrip", "Language": "zho",
                        "IsExternal": True, "Source": "sidecar", "ExternalPath": str(sidecar),
                    })
                seconds = durations.get(number, 85)
                item = MediaItem(
                    id="7004101" if web and number == 4 else f"film{number}",
                    title=name, sort_title=name, search_text=name,
                    path=str(target), library_id="cinema", relative_path=target.name,
                    item_type=kind, is_folder=kind in ("Series", "Season"), year=2026,
                    series_id="film1" if number in (2, 3, 6) else None,
                    parent_id={2: "film1", 3: "film2", 6: "film2"}.get(number),
                    season_id="film2" if kind == "Episode" else None,
                    index_number={2: 1, 3: 1, 6: 2}.get(number),
                    parent_index_number=1 if kind == "Episode" else None,
                    created_at=datetime(
                        2026, 1, [21, 19, 1, 2, 25, 23, 3, 24, 22, 4, 17, 18, 16][number],
                    ),
                    image_path=cover,
                    backdrop_url=str(scene) if scene.exists() else None,
                    original_title="Letters from the North" if number == 0 else "",
                    metadata_details={
                        "CommunityRating": 7.4 + number / 5 if number < 9 else 8.5,
                        "People": [
                            {"Type": "Director", "Name": "方予安"},
                            {"Type": "Actor", "Name": "林映雪", "Role": "小夏"},
                            {"Type": "Actor", "Name": "夏梧"},
                            {"Type": "Actor", "Name": "韩子墨"},
                        ],
                        "SeriesName": "山海之间" if kind == "Episode" else None,
                    },
                    genres={4: ["武侠", "冒险"], 7: ["科幻", "悬疑"], 8: ["科幻", "冒险"]}.get(
                        number, ["短片", "风光"],
                    ),
                    overview={
                        0: "多年后，小夏收到一封来自北方的信。沿着信纸背面手绘的路线，她再一次穿过"
                           "松林和冰封的山谷，来到父亲曾经守望极光的湖边。",
                        4: "十年后，孤身归来的剑客重返故关。夕阳将尽，一封迟来的密信，"
                           "让他踏上穿越群山的最后一程。",
                        5: "在一座没有灯塔的小岛上，少年和父亲修复了一条搁浅的帆船。",
                        7: "午夜列车驶出隧道，陌生的灯火亮起，整座城市陷入同一场梦境。",
                        8: "为了寻找失联的探测器，领航员踏上一个拥有两颗太阳的星球。",
                        1: "沿着山脊出发，走过无人居住的隘口，寻找山的另一面。"
                           "两段旅程记录了山海之间的光与影。",
                        3: "沿着湖畔的微光，摄影师在海拔四千米的山口等待流星雨。",
                        6: "天色渐明，一行人穿过潮湿的松林，终于看见了海岸线。",
                    }.get(number, "暮色从山顶漫向湖边。最后一缕阳光消失之前，远处的群山依次亮起。"),
                    size=target.stat().st_size, extension=clip.suffix,
                    media_info={"RunTimeTicks": round(seconds * 10_000_000), "streams": tracks,
                                "format": {"duration": str(seconds)}},
                    metadata_status="matched",
                )
                if playback and number in (0, 4, 5):
                    item.version_group_id = "movie-cuts"
                    item.metadata_details["LumoraVersionGroupId"] = "movie-cuts"
                if theater and number == 0:
                    item.media_info["chapters"] = [
                        {"start_time": value, "tags": {"title": title}}
                        for value, title in (("0", "序幕"), ("24", "雪线"), ("56", "极光"))
                    ]
                session.add(item)
                if number == 0:
                    await sync_item_people(session, item, item.metadata_details["People"])
            if playback:
                await session.flush()
                for kind, start, end in (("intro", 0, 15500), ("credits", 73000, 85000)):
                    session.add(MediaMarker(
                        id=kind, library_id="cinema", media_item_id="film3", marker_type=kind,
                        start_ms=start, end_ms=end, source="manual",
                    ))
            if theater:
                from theater_fixture import add_pages

                add_pages(session, movies, episode_clip, streams[episode_clip])
    finally:
        await database.close()
    return settings, path


class Latency:
    """仅测试慢网场景。在真实服务前延迟响应，不修改数据或模拟接口返回。"""

    def __init__(self, app):
        self.app = app

    async def __call__(self, scope, receive, send):
        if scope["type"] == "http":
            path = scope["path"].lower()
            if re.search(r"/users/[^/]+/items/film\d+$", path):
                await asyncio.sleep(0.45)
            elif path.endswith("/sessions/playing/progress"):
                await asyncio.sleep(0.75)
            elif path.endswith("/sessions/playing/stopped"):
                await asyncio.sleep(1.05)
            elif path.endswith("/items"):
                await asyncio.sleep(0.24)
            elif "/images/" in path:
                await asyncio.sleep(0.08)
        await self.app(scope, receive, send)


def serve_browser_test(server: uvicorn.Server, sock: socket.socket) -> None:
    # Windows 的 Python 3.12 Proactor 释放被 Chrome 取消的 Range 连接时，可能因
    # WinError 10054 漏减连接数。仅直放互通测试用独立的 Selector 循环服务 HTTP，
    # 主循环仍用 Proactor 启动桌面客户端和浏览器，不改生产服务或全局事件循环策略。
    asyncio.run(server.serve(sockets=[sock]), loop_factory=asyncio.SelectorEventLoop)


async def main(temp: Path) -> None:
    web = Path(sys.argv[sys.argv.index("--web") + 1]).resolve() if "--web" in sys.argv else None
    theater = None
    if "--theater" in sys.argv:
        theater = Path(sys.argv[sys.argv.index("--theater") + 1]).resolve()
    if web and theater:
        raise ValueError("网页互通和影院测试请分开运行")
    if web and not (web / "index.html").is_file():
        raise ValueError("请指定已构建的网页目录")
    binary = HERE / "bin/Release/net10.0-windows/win-x64/Lumora.Tests.dll"
    # 批量验收由 PowerShell 统一构建并核对程序，避免不同专项再次还原或编译成不同版本。
    if "--no-build" not in sys.argv:
        subprocess.run(
            ["dotnet", "build", str(HERE), "-c", "Release", "--no-incremental"], check=True,
        )
    if not binary.is_file():
        raise FileNotFoundError("尚未构建 Windows 客户端测试程序")
    output = (
        Path(sys.argv[sys.argv.index("--output") + 1]).resolve()
        if "--output" in sys.argv else HERE.parent / "output/windows-check"
    )
    output.mkdir(parents=True, exist_ok=True)
    with socket.socket() as sock:
        password = secrets.token_urlsafe(24)
        settings, path = await prepare(
            temp, password, web, theater,
            playback=any(
                mode in sys.argv
                for mode in (
                    "--player", "--transitions", "--watched", "--timer",
                    "--danmaku", "--cues", "--later",
                )
            ),
        )
        sock.bind(("127.0.0.1", 0))
        app = create_app(settings)
        server = uvicorn.Server(uvicorn.Config(
            Latency(app) if "--experience" in sys.argv else app,
            log_level="warning", access_log=False, host="127.0.0.1",
            # 网页关闭时可能仍有未读完的原画请求，给临时测试服务设定明确的收尾时间。
            timeout_graceful_shutdown=10,
        ))
        if web and sys.platform == "win32":
            serving = asyncio.create_task(asyncio.to_thread(serve_browser_test, server, sock))
        else:
            serving = asyncio.create_task(server.serve(sockets=[sock]))
        try:
            while not server.started:
                if serving.done():
                    await serving
                    raise RuntimeError("测试服务器未能启动")
                await asyncio.sleep(0.1)
            address = f"http://127.0.0.1:{sock.getsockname()[1]}/"
            proc = await asyncio.create_subprocess_exec(
                "dotnet", str(binary),
                address, str(path), str(output),
                *(arg for arg in sys.argv[1:] if arg != "--no-build"),
                env={**os.environ, "LUMORA_TEST_PASSWORD": password},
            )
            async def check_exit() -> None:
                code = await asyncio.wait_for(proc.wait(), timeout=180)
                if code:
                    raise RuntimeError(f"客户端验收失败，退出码 {code}")

            try:
                async with asyncio.TaskGroup() as group:
                    group.create_task(check_exit())
                    if web:
                        from web_room import check_browser

                        group.create_task(asyncio.wait_for(
                            check_browser(path.parent, address, password, output), timeout=150,
                        ))
            finally:
                if proc.returncode is None:
                    proc.kill()
                    await proc.wait()
        finally:
            server.should_exit = True
            await serving


def run() -> None:
    # 先等服务端事件循环、异步生成器和执行器全部退出，再删除本次生成的 SQLite 与样片。
    directory = TemporaryDirectory(prefix="lumora-windows-")
    try:
        asyncio.run(main(Path(directory.name)))
    finally:
        for attempt in range(6):
            try:
                directory.cleanup()
                break
            except PermissionError as exc:
                # Windows 的文件句柄可能由后台线程稍后释放。持续占用或真实权限问题仍然报错。
                if getattr(exc, "winerror", None) != 32 or attempt == 5:
                    raise
                gc.collect()
                time.sleep(0.1 * 2**attempt)


if __name__ == "__main__":
    run()
