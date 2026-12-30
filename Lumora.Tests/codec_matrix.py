"""离线生成解码样片，默认只需 FFmpeg。可选的 --vvc-mkv 另需支持 VVC 的 PyAV。"""

import shutil
import subprocess
import sys
from itertools import product
from os import getenv
from pathlib import Path

from dynamic_video import generate_dynamic
from hdr_chart import generate_hdr

HEVC_MAIN10 = (
    "-c:v libx265 -pix_fmt yuv420p10le -preset ultrafast -crf 22 "
    "-x265-params log-level=error:pools=6:frame-threads=3"
)

# 名称、尺寸、原始帧率、时长、视频参数。两段隔行视频的运动来自相邻时刻，供去隔行验证。
CASES = [
    ("Angle-AVC.mkv", "640x480", 30, 6,
     "-c:v libx264 -pix_fmt yuv420p -preset veryfast -crf 22"),
    ("Test.av1", "640x360", 24, 4,
     "-c:v libaom-av1 -cpu-used 8 -row-mt 1 -crf 36 -pix_fmt yuv420p10le -f obu -an"),
    ("Motion-50i.ts", "720x576", 50, 6,
     "-vf tinterlace=interleave_top -c:v mpeg2video -flags +ildct+ilme "
     "-top 1 -b:v 6M -pix_fmt yuv420p"),
    ("MPEG2-50i.ts", "720x576", 50, 6,
     "-vf tinterlace=interleave_top -c:v mpeg2video -flags +ildct+ilme "
     "-top 1 -b:v 6M -pix_fmt yuv420p"),
    ("AVC-50i.mkv", "1920x1080", 50, 5,
     "-vf tinterlace=interleave_top -c:v libx264 -x264-params tff=1 "
     "-pix_fmt yuv420p -preset ultrafast"),
    ("HEVC-422.mkv", "1280x720", 24, 4,
     "-c:v libx265 -preset ultrafast -pix_fmt yuv422p10le -x265-params log-level=error:pools=4"),
    ("AVC-444.mkv", "960x540", 30, 4,
     "-c:v libx264 -pix_fmt yuv444p -preset veryfast -crf 20"),
    ("VP9-10.webm", "1280x720", 30, 4,
     "-c:v libvpx-vp9 -deadline realtime -cpu-used 6 -profile:v 2 "
     "-pix_fmt yuv420p10le -crf 33 -b:v 0"),
    ("H266.mp4", "640x360", 24, 4,
     "-c:v libvvenc -preset faster -pix_fmt yuv420p10le -qp 32"),
    ("HEVC-60.mkv", "3840x2160", 60, 12, HEVC_MAIN10),
]


def generate(folder: Path, nvenc: bool = False, sustain: bool = False, ultra: bool = False,
             chroma: bool = False) -> None:
    folder.mkdir(exist_ok=True, parents=True)
    ffmpeg = shutil.which("ffmpeg") or "ffmpeg"
    cases = list(CASES)
    if chroma:
        # 12 位编码需要支持多位深的 libx265。由 RGB 测试图直接转换，避免先抽样为 4:2:0。
        for depth, pixels in [(8, "yuv444p"), (10, "yuv444p10le"), (12, "yuv444p12le")]:
            cases.append((f"HEVC-444-{depth}.mkv", "1280x720", 30, 5,
                          f"-c:v libx265 -preset ultrafast -pix_fmt {pixels} "
                          "-x265-params log-level=error:pools=4:frame-threads=2"))
    if ultra:
        cases.extend([
            ("AV1-4K60.mkv", "3840x2160", 60, 22,
             "-c:v libsvtav1 -preset 11 -pix_fmt yuv420p10le -crf 28 "
             "-svtav1-params lp=6:tile-columns=2"),
            ("HEVC-8K.mkv", "7680x4320", 30, 22, HEVC_MAIN10),
        ])
    if sustain:
        # 连续生成非循环图像，避免拼接处的音频填充与时间戳跳变干扰丢帧计数。
        cases.append(("Sustain-60.mkv", "3840x2160", 60, 72, HEVC_MAIN10))
    for name, size, rate, duration, args in cases:
        output = folder / name
        if output.is_file():
            continue
        if nvenc and name in ("HEVC-60.mkv", "Sustain-60.mkv"):
            args = ("-vf format=p010le -c:v hevc_nvenc -profile:v main10 -preset p3 -tune hq "
                    "-rc cbr -b:v 100M -bufsize 120M")
        if nvenc and name == "HEVC-8K.mkv":
            args = ("-vf format=p010le -c:v hevc_nvenc -profile:v main10 -preset p3 -tune hq "
                    "-rc cbr -b:v 160M -bufsize 192M")
        audio = "libopus" if name.endswith(".webm") else "aac"
        video = f"testsrc2=s={size}:rate={rate}:duration={duration}"
        if name.startswith("HEVC-444-"):
            video = f"testsrc=s={size}:rate={rate}:duration={duration}"
        if name == "Motion-50i.ts":
            # 每场移动 10 像素，逐行测量左右边缘可直接检出去隔行前的梳齿。
            video = (f"color=black:s={size}:r={rate}:d={duration}[bg];"
                     f"color=white:s=80x384:r={rate}:d={duration}[bar];"
                     "[bg][bar]overlay=x='mod(n*10,600)+20':y=96:eval=frame")
        temp = output.with_suffix(".part" + output.suffix)
        print(f"生成 {name}", flush=True)
        try:
            subprocess.run([
                ffmpeg, "-nostdin", "-v", "error", "-y",
                "-f", "lavfi", "-i", video,
                "-f", "lavfi", "-i", f"anullsrc=r=48000:cl=stereo:d={duration}",
                "-threads", "4", *args.split(), "-g", str(rate), "-c:a", audio, str(temp),
            ], check=True)
            temp.replace(output)
        finally:
            temp.unlink(missing_ok=True)

    _multi_video(folder, ffmpeg)
    generate_dynamic(folder, ffmpeg)
    generate_hdr(folder, ffmpeg)
    # 比较纯音频和无有效画面的视频，另使用无容器的编码流验证本地入口与未知时长播放。
    for name, source, flags in [
        ("Audio.mkv", "AVC-444.mkv", ["-vn"]),
        ("EmptyVideo.mkv", "AVC-444.mkv", ["-bsf:v", "filter_units=remove_types=1|5"]),
        ("Test.h264", "AVC-444.mkv", ["-an", "-f", "h264"]),
        ("Test.hevc", "HEVC-422.mkv", ["-an", "-f", "hevc"]),
        ("Test.vvc", "H266.mp4", ["-an", "-f", "vvc"]),
        ("Test.ivf", "VP9-10.webm", ["-an", "-f", "ivf"]),
        ("Test.m2v", "MPEG2-50i.ts", ["-an", "-f", "mpeg2video"]),
    ]:
        output = folder / name
        if output.exists():
            continue
        temp = output.with_suffix(".part" + output.suffix)
        try:
            # 较早的 FFmpeg 默认选择仅适用于 Intel 的 vvc_qsv 做探测，这里只需封装转换。
            decoder = ["-c:v", "vvc", "-strict", "-2"] if source == "H266.mp4" else []
            subprocess.run([
                ffmpeg, "-nostdin", "-v", "error", "-y", *decoder, "-i", str(folder / source),
                "-c", "copy", *flags, str(temp),
            ], check=True)
            temp.replace(output)
        finally:
            temp.unlink(missing_ok=True)


def _multi_video(folder: Path, ffmpeg: str) -> None:
    # 用不同画幅、色深和编码区分视角，另删去其中一条或两条视频轨的数据，保留头信息和声音。
    for name, missing in [
        ("Angles.mkv", ()), ("BadDefault.mkv", (0,)),
        ("BadBackup.mkv", (1,)), ("BadBoth.mkv", (0, 1)),
    ]:
        path = folder / name
        if path.exists():
            continue
        temp = path.with_suffix(".part.mkv")
        command = [ffmpeg, "-nostdin", "-v", "error", "-y",
                   "-stream_loop", "2", "-i", str(folder / "Angle-AVC.mkv"),
                   "-stream_loop", "4", "-i", str(folder / "HEVC-422.mkv"),
                   "-map", "0:v", "-map", "1:v", "-map", "0:a", "-c", "copy", "-t", "16",
                   "-disposition:v:0", "default", "-disposition:v:1", "0",
                   "-metadata:s:v:0", "title=正面机位", "-metadata:s:v:1", "title=侧面机位"]
        if 0 in missing:
            command.extend(["-bsf:v:0", "filter_units=remove_types=1|5"])
        if 1 in missing:
            command.extend(["-bsf:v:1", "filter_units=remove_types=0-31"])
        try:
            subprocess.run([*command, str(temp)], check=True)
            temp.replace(path)
        finally:
            temp.unlink(missing_ok=True)

    # 附加封面不是可切换的视频轨。
    path = folder / "WithCover.mp4"
    if not path.exists():
        temp = path.with_suffix(".part.mp4")
        try:
            subprocess.run([
                ffmpeg, "-nostdin", "-v", "error", "-y", "-i", str(folder / "Angle-AVC.mkv"),
                "-f", "lavfi", "-i", "color=c=blue:s=240x240:d=0.04",
                "-map", "0:v", "-map", "1:v", "-map", "0:a", "-c", "copy",
                "-c:v:1", "mjpeg", "-disposition:v:1", "attached_pic", str(temp),
            ], check=True)
            temp.replace(path)
        finally:
            temp.unlink(missing_ok=True)


def generate_vvc_mkv(folder: Path) -> None:
    """使用支持 V_MPEGI/ISO/VVC 的封装器，不复用旧 FFmpeg 写出的 V_QUICKTIME。"""
    import av

    source = folder / "H266.mp4"
    path = folder / "H266-Std.mkv"
    temp = path.with_suffix(".part.mkv")

    def packets(file: Path) -> tuple[bytes, list[bytes]]:
        with av.open(str(file)) as media:
            video = media.streams.video[0]
            return video.codec_context.extradata, [bytes(p) for p in media.demux(video) if p.size]

    try:
        with av.open(str(source)) as source_file, av.open(str(temp), "w") as output:
            tracks = {t.index: output.add_stream_from_template(t, opaque=True)
                      for t in source_file.streams if t.type in ("video", "audio")}
            for packet in source_file.demux():
                if packet.dts is not None and packet.stream.index in tracks:
                    packet.stream = tracks[packet.stream.index]
                    output.mux(packet)
        reference = packets(source)
        standard = b"V_MPEGI/ISO/VVC" in temp.read_bytes()
        if not standard or not reference[1] or packets(temp) != reference:
            raise ValueError("请核对 PyAV 的 VVC 支持，封装前后的参数与视频包必须一致。")
        print(f"H.266 MKV · PyAV {av.__version__} · {len(reference[1])} 个视频包与参数一致")
        temp.replace(path)
    finally:
        temp.unlink(missing_ok=True)


def generate_classic(folder: Path) -> None:
    """独立复测相机录像、旧电视封装和移动端常见容器，不要求每台开发机安装 Theora。"""
    ffmpeg = shutil.which("ffmpeg") or "ffmpeg"
    samples = [
        ("mts", "mpeg2video", "mpegts", "-mpegts_m2ts_mode 1"),
        ("mpg", "mpeg1video", "mpeg", ""),
        ("mpeg", "mpeg2video", "mpeg", ""),
        ("vob", "mpeg2video", "vob", ""),
        ("wmv", "wmv2", "asf", ""),
        ("asf", "msmpeg4v2", "asf", ""),
        ("flv", "flv", "flv", ""),
        ("f4v", "libx264", "f4v", "-preset ultrafast"),
        ("3gp", "mpeg4", "3gp", ""),
        ("divx", "mpeg4", "avi", "-vtag DIVX"),
        ("mxf", "mpeg2video", "mxf", "-pix_fmt yuv422p"),
        ("ogv", "libtheora", "ogv", "-q:v 6"),
        ("rm", "rv20", "rm", ""),
        ("rmvb", "rv20", "rm", ""),
    ]
    folder.mkdir(parents=True, exist_ok=True)
    for ext, encoder, container, flags in samples:
        # 两个 RealMedia 扩展名只考察容器入口，不能据此推断所有 RV 版本均可解码。
        target = folder / f"Classic.{ext}"
        temp = target.with_suffix(f".part.{ext}")
        size = "720x576" if ext == "mxf" else "480x272"
        try:
            # 部分旧版 Windows 构建的 Theora 编码器会产生损坏的帧间数据，允许单独选择编码器。
            binary = getenv("LUMORA_TEST_THEORA_FFMPEG") if ext == "ogv" else None
            subprocess.run([
                binary or ffmpeg, "-v", "error", "-nostdin", "-y", "-f", "lavfi", "-i",
                f"testsrc2=s={size}:r=25:d=5", "-an", "-c:v", encoder, "-g", "12",
                "-b:v", "2200k", "-threads", "2", *flags.split(), "-f", container, str(temp)
            ], check=True)
            check = subprocess.run([
                ffmpeg, "-v", "error", "-xerror", "-nostdin", "-i", str(temp),
                "-map", "0:v:0", "-f", "framecrc", "-",
            ], stdout=subprocess.PIPE)
            frames = sum(line.startswith(b"0,") for line in check.stdout.splitlines())
            if check.returncode or frames != 125:
                hint = "请用 LUMORA_TEST_THEORA_FFMPEG 指向可靠的 FFmpeg。" if ext == "ogv" else ""
                raise ValueError(f"{target.name} 未完整解码出 125 帧。{hint}")
            temp.replace(target)
            print(f"本地封装 · {target.name} · {encoder}")
        finally:
            temp.unlink(missing_ok=True)


def generate_legacy_vvc(folder: Path) -> None:
    """旧版 FFmpeg 可复现写入 V_QUICKTIME 的两种 H.266 封装，不重新编码音视频。"""
    ffmpeg = shutil.which("ffmpeg") or "ffmpeg"
    formats = [("AnnexB", ["-bsf:v", "vvc_mp4toannexb"]), ("Record", [])]
    for (kind, flags), long_file in product(formats, (False, True)):
        label = f"Long-{kind}" if long_file else kind
        loop = ["-stream_loop", "63"] if long_file else []
        target = folder / f"H266-Legacy-{label}.mkv"
        temp = target.with_suffix(".part.mkv")
        try:
            subprocess.run([
                ffmpeg, "-v", "error", "-nostdin", "-y", *loop, "-c:v", "vvc", "-strict", "-2",
                "-i", str(folder / "H266.mp4"), "-map", "0:v:0", "-map", "0:a:0",
                "-c", "copy", *flags, "-avoid_negative_ts", "disabled", "-strict", "-2", str(temp),
            ], check=True)
            with temp.open("rb") as source:
                head = source.read(65536)
            offset = head.find(b"vvc1" + bytes(82))
            marker = b"\x00\x00\x00\x01" if flags else b"\xff"
            if b"V_QUICKTIME" not in head or offset < 0 or not head.startswith(marker, offset + 86):
                raise ValueError("此版 FFmpeg 未生成目标旧封装，请使用 N-116839 或兼容版本。")
            if long_file and temp.stat().st_size <= 4 * 1024 * 1024:
                raise ValueError("长样片不足以跨越独立预览的解封装缓存。")
            temp.replace(target)
            print(f"旧版 H.266 · {label} · {target.name}")
        finally:
            temp.unlink(missing_ok=True)


if __name__ == "__main__":
    generate(Path(sys.argv[1]) / "matrix", "--nvenc" in sys.argv[2:],
             "--sustain" in sys.argv[2:], "--ultra" in sys.argv[2:], "--chroma" in sys.argv[2:])
    if "--vvc-mkv" in sys.argv[2:]:
        generate_vvc_mkv(Path(sys.argv[1]) / "matrix")
    if "--legacy-vvc" in sys.argv[2:]:
        generate_legacy_vvc(Path(sys.argv[1]) / "matrix")
    if "--classic" in sys.argv[2:]:
        generate_classic(Path(sys.argv[1]) / "matrix" / "classic")
