"""生成有明确输入亮度、灰阶和原色位置的 10 位 HDR 测试图。仅供比较渲染结果。"""

import subprocess
from array import array
from pathlib import Path


def _pq(luminance: float) -> float:
    """将 cd/m² 转为 SMPTE ST 2084 的归一化电信号。"""
    x = (luminance / 10000) ** (2610 / 16384)
    return ((3424 / 4096 + (2413 / 128) * x) / (1 + (2392 / 128) * x)) ** (2523 / 32)


def _yuv(rgb: tuple[float, float, float]) -> tuple[int, int, int]:
    # BT.2020 非恒定亮度，10 位电视范围。灰阶色度应始终为 512。
    red, green, blue = map(_pq, rgb)
    y = 0.2627 * red + 0.678 * green + 0.0593 * blue
    return (
        round(64 + 876 * y),
        round(512 + 448 * (blue - y) / 0.9407),
        round(512 + 448 * (red - y) / 0.7373),
    )


def _chart(peak: int) -> bytes:
    levels = [
        0,
        0.1,
        0.5,
        1,
        2,
        5,
        10,
        20,
        30,
        50,
        75,
        100,
        125,
        150,
        180,
        203,
        300,
        500,
        700,
        peak,
    ]
    shades = [(n, n, n) for n in levels]
    colors = [
        (150, 0, 0),
        (0, 150, 0),
        (0, 0, 150),
        (100, 50, 20),
        (20, 50, 100),
        (20, 100, 50),
        (100, 20, 50),
        (50, 100, 20),
        (50, 20, 100),
        (203, 150, 120),
    ] * 2
    bands = [list(map(_yuv, row)) for row in (shades, colors)]
    # 每条色块 64 × 360 像素，按 yuv420p10le 的 Y、U、V 平面依次写入。
    return b"".join(
        array("H", [color[plane] for color in row for _ in range(64 // sub)]).tobytes()
        * (360 // sub)
        for plane, sub in ((0, 1), (1, 2), (2, 2))
        for row in bands
    )


def generate_hdr(folder: Path, ffmpeg: str) -> None:
    for peak in (1000, 4000):
        path = folder / f"PQ-{peak}.mkv"
        if path.exists():
            continue
        temp = path.with_suffix(".part.mkv")
        try:
            subprocess.run(
                [
                    ffmpeg,
                    "-v",
                    "error",
                    "-nostdin",
                    "-y",
                    "-f",
                    "rawvideo",
                    "-video_size",
                    "1280x720",
                    "-pixel_format",
                    "yuv420p10le",
                    "-r",
                    "24",
                    "-i",
                    "pipe:0",
                    "-vf",
                    "loop=loop=239:size=1:start=0",
                    "-c:v",
                    "libx265",
                    "-pix_fmt",
                    "yuv420p10le",
                    "-preset",
                    "ultrafast",
                    "-x265-params",
                    "log-level=error:pools=4:frame-threads=2:hdr10=1:lossless=1:"
                    "master-display=G(13250,34500)B(7500,3000)R(34000,16000)"
                    f"WP(15635,16450)L({10000 * peak},1):"
                    f"max-cll={peak},400:colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc",
                    "-g",
                    "24",
                    "-an",
                    str(temp),
                ],
                input=_chart(peak),
                check=True,
            )
            temp.replace(path)
        finally:
            temp.unlink(missing_ok=True)
