"""构建杜比视界、HDR、HLG、长剧集与多页电影的隔离验收目录。"""

import json
import os
import shutil
import subprocess
from collections.abc import Callable
from datetime import datetime
from pathlib import Path

from sqlalchemy.ext.asyncio import AsyncSession

from app.models import MediaItem
from app.services.video_metadata import video_range_fields

SAMPLES = {
    4: "HEVC10-DV81.mp4",
    5: "HEVC10-DV81-TrueHD.mkv",
    11: "HEVC10-HDR10.mkv",
    12: "HEVC10-HLG.mkv",
}


def add_media(
    root: Path,
    media: Path,
    sources: dict[int, Path],
    streams: dict[Path, list[dict]],
    probe: Callable[[Path], list[dict]],
) -> dict[int, float]:
    durations = {}
    for number, name in SAMPLES.items():
        clip = root / name
        shutil.copyfile(media / name, clip)
        rows = probe(clip)
        for row in rows:
            if row["codec_type"] == "video":
                row.update(video_range_fields(row))
        sources[number] = clip
        streams[clip] = rows
        binary = shutil.which("ffprobe") or str(
            Path(__file__).resolve().parents[3] / "media-tools/win_x64/ffprobe.exe"
        )
        info = json.loads(
            subprocess.check_output(
                [
                    binary,
                    "-v",
                    "error",
                    "-show_format",
                    "-of",
                    "json",
                    str(clip),
                ]
            )
        )
        durations[number] = float(info["format"]["duration"])
    return durations


def add_pages(session: AsyncSession, folder: Path, clip: Path, streams: list[dict]) -> None:
    """只在额外验收模式追加数据，不改变普通回归使用的固定目录。"""
    season = folder / "第二季"
    season.mkdir()
    # 剧照与单集在同一个媒体目录内，和服务器真实图片范围要求一致。
    for art in (3, 6):
        os.link(folder / f"cover-{art}.jpg", season / f"cover-{art}.jpg")
    session.add(
        MediaItem(
            id="season02",
            title="第二季",
            sort_title="第二季",
            search_text="第二季",
            path=str(season),
            library_id="cinema",
            relative_path=season.name,
            item_type="Season",
            is_folder=True,
            parent_id="film1",
            series_id="film1",
            index_number=2,
        )
    )
    for episode, total in ((True, 62), (False, 90)):
        for n in range(1, total + 1):
            name = f"沿海旅行 {n:02d}" if episode else f"光影纪事 {n:02d}"
            target = (season if episode else folder) / f"{name}{clip.suffix}"
            os.link(clip, target)
            art = (3, 6)[n % 2] if episode else (7, 8, 10, 11, 12)[n % 5]
            session.add(
                MediaItem(
                    id=f"s2e{n}" if episode else f"extra{n}",
                    title=name,
                    sort_title=name,
                    search_text=name,
                    path=str(target),
                    library_id="cinema",
                    relative_path=str(target.relative_to(folder)),
                    item_type="Episode" if episode else "Movie",
                    is_folder=False,
                    year=2025,
                    series_id="film1" if episode else None,
                    parent_id="season02" if episode else None,
                    season_id="season02" if episode else None,
                    index_number=n if episode else None,
                    parent_index_number=2 if episode else None,
                    created_at=datetime(2025, 1, 1),
                    image_path=str(target.parent / f"cover-{art}.jpg"),
                    metadata_details={"SeriesName": "山海之间"} if episode else {},
                    size=target.stat().st_size,
                    extension=clip.suffix,
                    media_info={
                        "RunTimeTicks": 850_000_000,
                        "streams": streams,
                        "format": {"duration": "85"},
                    },
                    metadata_status="matched",
                )
            )
