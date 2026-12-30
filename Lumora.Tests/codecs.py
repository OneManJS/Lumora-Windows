"""生成合成解码样片，不依赖第三方影片、音乐或外部媒体服务。"""

import shutil
import subprocess
import sys
from pathlib import Path

CASES = [
    ("HEVC10-HDR10.mkv", "3840x2160", "libx265", "yuv420p10le", "eac3", "5.1",
     "-preset ultrafast -x265-params log-level=error:pools=4:frame-threads=2:hdr10=1:"
     "master-display=G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L(10000000,1):"
     "max-cll=1000,400:colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc"),
    ("AV1-10.mkv", "1280x720", "libaom-av1", "yuv420p10le", "flac", "stereo",
     "-cpu-used 8 -row-mt 1 -threads 6 -crf 37"),
    ("VP9.webm", "1280x720", "libvpx-vp9", "yuv420p", "libopus", "stereo",
     "-deadline realtime -cpu-used 6 -threads 4"),
    ("AVC-10.mkv", "1280x720", "libx264", "yuv420p10le", "dca", "5.1", "-preset ultrafast"),
    ("HEVC.mkv", "1280x720", "libx265", "yuv420p", "truehd", "5.1",
     "-preset ultrafast -x265-params log-level=error:pools=4"),
    ("MPEG2i.ts", "720x576", "mpeg2video", "yuv420p", "ac3", "5.1",
     "-flags +ildct+ilme -top 1 -b:v 5M"),
    ("AVC.mp4", "1920x1080", "libx264", "yuv420p", "aac", "stereo", "-preset ultrafast"),
    ("ProRes.mov", "960x540", "prores_ks", "yuv422p10le", "pcm_s16le", "stereo",
     "-profile:v 2 -threads 4"),
    ("HEVC10-HLG.mkv", "1920x1080", "libx265", "yuv420p10le", "ac3", "5.1",
     "-preset ultrafast -x265-params log-level=error:pools=4:frame-threads=2:"
     "colorprim=bt2020:transfer=arib-std-b67:colormatrix=bt2020nc"),
]


def generate(folder: Path) -> None:
    folder.mkdir(exist_ok=True, parents=True)
    for name, size, codec, pixel, audio, channels, extra in CASES:
        output = folder / name
        if output.exists():
            continue
        print(f"生成 {name}", flush=True)
        subprocess.run([
            shutil.which("ffmpeg") or "ffmpeg", "-v", "error", "-y",
            "-f", "lavfi", "-i", f"testsrc2=s={size}:r=24:d=4",
            "-f", "lavfi", "-i", f"anullsrc=r=48000:cl={channels}:d=4",
            "-c:v", codec, "-pix_fmt", pixel, *extra.split(), "-g", "24",
            "-c:a", audio, "-strict", "-2", str(output),
        ], check=True)


def high_rate(folder: Path) -> None:
    """额外生成 45 秒高码率 4K 片源，需要 NVENC Main10 和约 550 MB 可用空间。"""
    folder.mkdir(exist_ok=True, parents=True)
    subprocess.run([
        shutil.which("ffmpeg") or "ffmpeg", "-nostdin", "-v", "error", "-y",
        "-f", "lavfi", "-i", "testsrc2=s=3840x2160:rate=24:duration=45",
        "-f", "lavfi", "-i", "anullsrc=r=48000:cl=5.1:d=45",
        "-vf", "format=p010le", "-c:v", "hevc_nvenc", "-profile:v", "main10",
        "-preset", "p3", "-tune", "hq", "-rc", "cbr", "-b:v", "100M", "-bufsize", "120M",
        "-g", "48", "-c:a", "eac3", "-b:a", "640k", str(folder / "HEVC10-High.mkv"),
    ], check=True)


def controls(folder: Path) -> None:
    """65 秒、24 帧的静音片，供精确定位、循环与本地队列使用。"""
    folder.mkdir(exist_ok=True, parents=True)
    subprocess.run([
        shutil.which("ffmpeg") or "ffmpeg", "-nostdin", "-v", "error", "-y",
        "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=24:duration=65",
        "-vcodec", "libx264", "-pix_fmt", "yuv420p", "-crf", "24", "-preset", "veryfast",
        "-g", "48", "-an", str(folder / "回看练习.mp4"),
    ], check=True)


if __name__ == "__main__":
    if sys.argv[1] == "--controls":
        controls(Path(sys.argv[2]))
        raise SystemExit
    if sys.argv[1] == "--network":
        high_rate(Path(sys.argv[2]))
        raise SystemExit
    generate(Path(sys.argv[1]))
    if len(sys.argv) > 2:
        from dolby_fixture import generate_dolby

        generate_dolby(Path(sys.argv[1]), Path(sys.argv[2]).resolve(strict=True))
