"""自行编码 UHD HDR 基础层，为每一帧生成并注入 Dolby Vision 8.1 RPU。"""

import json
import shutil
import struct
import subprocess
from pathlib import Path
from tempfile import TemporaryDirectory

COUNT = 96


def ffmpeg(*args):
    subprocess.run([shutil.which("ffmpeg") or "ffmpeg", "-nostdin", "-v", "error", "-y", *args],
                   check=True)


def dovi_box(path: Path) -> None:
    """为本脚本生成的单视频轨 MP4 补写与实际 RPU 对应的配置盒，兼容旧版 FFmpeg。"""
    data = bytearray(path.read_bytes())

    def locate(start: int, stop: int, kind: bytes) -> tuple[int, int]:
        while start + 8 <= stop:
            size, name = struct.unpack_from(">I4s", data, start)
            if size < 8 or start + size > stop:
                raise ValueError("不支持的测试文件布局")
            if name == kind:
                return start, start + size
            start += size
        raise ValueError(f"本次生成的测试文件缺少 {kind!r}")

    # mdat 必须在 moov 前。这样插入配置不会改变任何媒体块的文件偏移。
    _, end = locate(0, len(data), b"mdat")
    parents = []
    start, stop = end, len(data)
    for name in (b"moov", b"trak", b"mdia", b"minf", b"stbl", b"stsd", b"hvc1"):
        head, stop = locate(start, stop, name)
        parents.append(head)
        start = head + (16 if name == b"stsd" else 8)
    if b"dvvC" in data[start:stop] or b"dvcC" in data[start:stop]:
        return
    # 版本 1.0，profile 8、level 6（UHD 24 fps），含 RPU 与 BL，无 EL，兼容 HDR10。
    config = bytes([1, 0, 8 << 1, 6 << 3 | 5, 1 << 4]) + bytes(19)
    box = struct.pack(">I4s", len(config) + 8, b"dvvC") + config
    for head in parents:
        size = struct.unpack_from(">I", data, head)[0]
        struct.pack_into(">I", data, head, size + len(box))
    data[stop:stop] = box
    path.write_bytes(data)


def verify(path: Path) -> None:
    raw = subprocess.check_output([
        shutil.which("ffprobe") or "ffprobe", "-v", "error", "-select_streams", "v:0",
        "-show_streams", "-show_frames", "-show_entries",
        "stream_side_data:frame_side_data=side_data_type",
        "-of", "json", path,
    ])
    info = json.loads(raw)
    record = next(x for x in info["streams"][0]["side_data_list"] if "dv_profile" in x)
    assert [record[key] for key in (
        "dv_profile", "dv_level", "rpu_present_flag", "el_present_flag", "bl_present_flag",
        "dv_bl_signal_compatibility_id",
    )] == [8, 6, 1, 0, 1, 1], record
    frames = info["frames"]
    assert len(frames) == COUNT
    for frame in frames:
        types = {s["side_data_type"] for s in frame["side_data_list"]}
        assert "Dolby Vision Metadata" in types, types
    print(f"验证 {path.name}，Dolby Vision 8.1，{COUNT} 帧均已解出 RPU 元数据", flush=True)


def generate_dolby(folder: Path, tool: Path) -> None:
    target = folder / "HEVC10-DV81.mp4"
    if not target.exists():
        with TemporaryDirectory(dir=folder) as work:
            root = Path(work)
            config = root / "config.json"
            config.write_text(json.dumps({
                "cm_version": "V40", "length": COUNT,
                "level6": {"max_display_mastering_luminance": 1000,
                           "min_display_mastering_luminance": 1, "max_content_light_level": 1000,
                           "max_frame_average_light_level": 400},
            }), encoding="utf-8")
            raw = root / "base.hevc"
            rpu = root / "rpu.bin"
            video = root / "rpu.hevc"
            clip = root / "dv.mp4"
            # 禁用 B 帧，裸流重封装时按 24 Hz 顺序生成显示时间戳。
            ffmpeg("-f", "lavfi", "-i", "testsrc2=s=3840x2160:r=24:d=4", "-c:v", "libx265",
                   "-pix_fmt", "yuv420p10le", "-preset", "ultrafast", "-g", "24", "-bf", "0",
                   "-x265-params", "log-level=error:pools=4:frame-threads=2:hdr10=1:bframes=0:"
                   "master-display=G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L(10000000,1):"
                   "max-cll=1000,400:colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc", raw)
            subprocess.run([tool, "generate", "-j", config, "-o", rpu], check=True)
            subprocess.run([tool, "inject-rpu", "-i", raw, "--rpu-in", rpu, "-o", video],
                           check=True)
            ffmpeg("-r", "24", "-i", video, "-f", "lavfi", "-i", "anullsrc=r=48000:cl=5.1:d=4",
                   "-c:v", "copy", "-tag:v", "hvc1", "-c:a", "eac3", "-b:a", "640k", clip)
            dovi_box(clip)
            verify(clip)
            clip.replace(target)
    else:
        verify(target)
    alternate = folder / "HEVC10-DV81-TrueHD.mkv"
    if not alternate.exists():
        ffmpeg("-i", target, "-c:v", "copy", "-c:a", "truehd", "-strict", "-2", alternate)
    verify(alternate)
