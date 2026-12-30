"""构造连续时钟的分段 TS，核对播放中途的分辨率、色深、色域及硬件支持变化。"""

import shutil
import subprocess
import sys
from pathlib import Path
from tempfile import TemporaryDirectory

PROFILES = [
    ("960x540", 25, "yuv420p", "bt709", "bt709"),
    ("1920x1080", 50, "yuv420p10le", "smpte2084", "bt2020"),
    ("1280x720", 30, "yuv422p10le", "bt709", "bt709"),
    ("1280x720", 24, "yuv420p10le", "arib-std-b67", "bt2020"),
    ("960x540", 25, "yuv420p", "bt709", "bt709"),
]


def generate_dynamic(folder: Path, ffmpeg: str) -> None:
    target = folder / "Adaptive-Video.ts"
    if target.is_file():
        return
    folder.mkdir(exist_ok=True, parents=True)
    command = [ffmpeg, "-loglevel", "error", "-nostdin", "-y"]
    with TemporaryDirectory(dir=folder) as temp:
        root = Path(temp)
        listing = []
        for i, (size, fps, pix, gamma, primaries) in enumerate(PROFILES):
            print("生成", size, fps, pix, gamma, flush=True)
            src = f"testsrc2=s={size}:r={fps}:d=4"
            matrix = "bt709" if primaries == "bt709" else "bt2020nc"
            path = root / f"{i}.ts"
            subprocess.run([
                *command, "-f", "lavfi", "-i", src, "-vf", "format=" + pix,
                "-c:v", "libx265", "-preset", "ultrafast", "-pix_fmt", pix,
                "-color_primaries", primaries, "-color_trc", gamma, "-colorspace", matrix,
                "-x265-params",
                "log-level=error:bframes=0:repeat-headers=1:pools=4:frame-threads=2:"
                f"colorprim={primaries}:transfer={gamma}:colormatrix={matrix}",
                "-g", str(fps), "-muxdelay", "0", str(path),
            ], check=True)
            listing.append(f"file '{path.name}'\nduration 4\n")
        manifest = root / "list.txt"
        manifest.write_text("".join(listing), encoding="utf-8")
        movie = root / target.name
        subprocess.run([
            *command, "-f", "concat", "-safe", "1", "-i", str(manifest),
            "-f", "lavfi", "-i", f"anullsrc=r=48000:cl=stereo:d={4 * len(PROFILES)}",
            "-map", "0:v", "-map", "1:a", "-c:v", "copy", "-c:a", "aac", "-muxdelay", "0",
            str(movie),
        ], check=True)
        movie.replace(target)


if __name__ == "__main__":
    generate_dynamic(Path(sys.argv[1]) / "matrix", shutil.which("ffmpeg") or "ffmpeg")
