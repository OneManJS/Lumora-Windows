using System.Buffers.Binary;

namespace Lumora.Windows.Playback;

/// <summary>
/// 部分旧版 FFmpeg 将 H.266 写成 V_QUICKTIME，并在参数前加了空的 QuickTime 描述。
/// 只在播放器读到的 Tracks 副本里换用 VVC 标识和原参数。保留媒体数据、字幕、音轨、索引和全部文件偏移。
/// </summary>
internal sealed record LegacyVvcHeader(int Offset, byte[] Data)
{
    internal const int Limit = 64 * 1024;

    // 支持内核多次定位、拆分读取和跨过轨道边界的短读。仅覆盖本次读入的交集。
    internal void Apply(long position, Span<byte> bytes)
    {
        if (position < 0 || position >= Offset + Data.Length) return;
        int source = Math.Max(0, (int)position - Offset), destination = Math.Max(0, Offset - (int)position);
        int count = Math.Min(bytes.Length - destination, Data.Length - source);
        if (count > 0) Data.AsSpan(source, count).CopyTo(bytes[destination..]);
    }

    private const uint Ebml = 0x1A45DFA3, Segment = 0x18538067, Tracks = 0x1654AE6B, Cluster = 0x1F43B675;
    private readonly record struct Element(uint Id, int Start, int Body, int End)
    {
        public int Length => End - Body;
        public ReadOnlySpan<byte> Value(ReadOnlySpan<byte> source) => source[Body..End];
    }

    internal static LegacyVvcHeader? Read(ReadOnlySpan<byte> source, long fileLength)
    {
        if (source.Length is < 128 or > Limit || fileLength < source.Length ||
            source.IndexOf("V_QUICKTIME"u8) < 0) return null;
        int position = 0;
        if (!Next(source, ref position, out var ebml) || ebml.Id != Ebml || !Matroska(source, ebml)) return null;
        if (!Integer(source, ref position, true, out var id) || id != Segment ||
            !Integer(source, ref position, false, out var length)) return null;
        if (length < 0) length = fileLength - position;
        if (length > fileLength - position) return null;
        var segment = source[..(int)Math.Min(source.Length, length + position)];
        while (position < segment.Length)
        {
            if (!Next(segment, ref position, out var child) || child.Id is Cluster or 0xBF) return null;
            if (child.Id == Tracks) return ReadTracks(segment, child);
        }
        return null;
    }

    private static bool Matroska(ReadOnlySpan<byte> data, Element header)
    {
        int at = header.Body;
        bool found = false;
        while (at < header.End)
        {
            if (!Next(data[..header.End], ref at, out var child)) return false;
            if (child.Id != 0x4282) continue;
            if (found || !child.Value(data).SequenceEqual("matroska"u8)) return false;
            found = true;
        }
        return found;
    }

    private static LegacyVvcHeader? ReadTracks(ReadOnlySpan<byte> source, Element tracks)
    {
        var data = tracks.Value(source);
        int at = 0;
        byte[]? copy = null;
        Element checksum = default;
        while (at < data.Length)
        {
            if (!Next(data, ref at, out var child)) return null;
            if (child.Id == 0xBF)
            {
                // 只接受首位、长度正确且原校验有效的 CRC-32。损坏的头部留给内核处理。
                if (child.Start != 0 || child.Length != 4 ||
                    BinaryPrimitives.ReadUInt32LittleEndian(child.Value(data)) != Crc(data[child.End..])) return null;
                checksum = child;
            }
            if (child.Id != 0xAE) continue;
            if (!FindVideo(data, child, out var codec, out var extra)) continue;
            if (copy != null) return null;
            copy = data.ToArray();
            Replace(copy, data, codec, extra);
        }
        if (copy == null) return null;
        if (checksum.Id != 0)
            BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(checksum.Body), Crc(copy.AsSpan(checksum.End)));
        return new LegacyVvcHeader(tracks.Body, copy);
    }

    private static bool FindVideo(ReadOnlySpan<byte> data, Element entry, out Element codec, out Element extra)
    {
        int at = entry.Body;
        codec = extra = default;
        bool video = false;
        while (at < entry.End)
        {
            if (!Next(data[..entry.End], ref at, out var child)) return false;
            switch (child.Id)
            {
                case 0x83:
                    if (video || child.Length != 1 || data[child.Body] != 1) return false;
                    video = true;
                    break;
                case 0x86:
                    if (codec.Id != 0 || !child.Value(data).SequenceEqual("V_QUICKTIME"u8)) return false;
                    codec = child;
                    break;
                case 0x63A2:
                    if (extra.Id != 0 || !QuickTimeVvc(child.Value(data))) return false;
                    extra = child;
                    break;
                // 轨内独立校验、内容压缩或加密不适用此兼容路径。
                case 0xBF or 0x6D80:
                    return false;
            }
        }
        return video && codec.Id != 0 && extra.Id != 0 && extra.Start >= codec.End;
    }

    private const int Prefix = 90;

    private static bool QuickTimeVvc(ReadOnlySpan<byte> data)
    {
        if (data.Length is < Prefix + 14 or > 16_000 || BinaryPrimitives.ReadUInt32BigEndian(data) != data.Length ||
            !data[4..8].SequenceEqual("vvc1"u8) || data[8..Prefix].IndexOfAnyExcept((byte)0) >= 0)
            return false;
        var units = data[Prefix..];
        // 部分旧版 FFmpeg 使用四字节长度前缀，显式启用 Annex B 时改用四字节起始码。
        return units[0] == 0xFF ? Configuration(units) : AnnexB(units);
    }

    private static bool Configuration(ReadOnlySpan<byte> data)
    {
        // VVCDecoderConfigurationRecord，限带 PTL、长度前缀为 4 字节的配置。
        int layers = (data[2] >> 4) & 7, constraintBytes = data[4] & 63;
        if (layers == 0 || (data[3] & 31) != 31 || constraintBytes == 0 || (data[4] & 0xC0) != 0) return false;
        int pos = 7 + constraintBytes;
        if (pos >= data.Length) return false;
        if (layers > 1)
        {
            int flags = data[pos++];
            if ((flags & (255 >> (layers - 1))) != 0) return false;
            pos += System.Numerics.BitOperations.PopCount((uint)flags);
        }
        if (pos >= data.Length) return false;
        int profiles = data[pos++];
        pos += profiles * 4 + 6; // 子配置、宽高及平均帧率
        if (pos >= data.Length) return false;
        int arrays = data[pos++];
        bool sps = false, pps = false;
        for (int i = 0; i < arrays; i++)
        {
            if (pos >= data.Length || (data[pos] & 0x60) != 0) return false;
            int type = data[pos++] & 31, count = 1;
            if (type is not (12 or 13))
            {
                if (pos + 2 > data.Length) return false;
                count = BinaryPrimitives.ReadUInt16BigEndian(data[pos..]);
                pos += 2;
            }
            if (count == 0 || type is not (12 or 13 or 14 or 15 or 16 or 17 or 18 or 23 or 24)) return false;
            for (int n = 0; n < count; n++)
            {
                if (pos + 2 > data.Length) return false;
                int bytes = BinaryPrimitives.ReadUInt16BigEndian(data[pos..]);
                pos += 2;
                if (bytes < 3 || pos + bytes > data.Length || (data[pos] & 0xC0) != 0 ||
                    (data[pos + 1] & 7) == 0 || (data[pos + 1] >> 3) != type) return false;
                pos += bytes;
            }
            sps |= type == 15;
            pps |= type == 16;
        }
        return pos == data.Length && sps && pps;
    }

    private static bool AnnexB(ReadOnlySpan<byte> units)
    {
        ReadOnlySpan<byte> start = [0, 0, 0, 1];
        bool sps = false, pps = false;
        while (!units.IsEmpty)
        {
            if (units.Length < 7 || !units.StartsWith(start) || (units[4] & 0xC0) != 0 || (units[5] & 7) == 0)
                return false;
            switch (units[5] >> 3)
            {
                case 15: sps = true; break;
                case 16: pps = true; break;
                case 12 or 13 or 14 or 17 or 18 or 23 or 24: break;
                default: return false;
            }
            int next = units[6..].IndexOf(start);
            if (next < 0) break;
            if (next == 0) return false;
            units = units[(6 + next)..];
        }
        return sps && pps;
    }

    private static void Replace(Span<byte> copy, ReadOnlySpan<byte> source, Element codec, Element extra)
    {
        ReadOnlySpan<byte> name = "V_MPEGI/ISO/VVC"u8;
        var target = copy[codec.Start..extra.End];
        target[0] = 0x86;
        target[1] = (byte)(0x80 | name.Length);
        name.CopyTo(target[2..]);
        var middle = source[codec.End..extra.Start];
        middle.CopyTo(target[(2 + name.Length)..]);
        target = target[(2 + name.Length + middle.Length)..];
        var config = extra.Value(source)[Prefix..];
        BinaryPrimitives.WriteUInt16BigEndian(target, 0x63A2);
        BinaryPrimitives.WriteUInt16BigEndian(target[2..], (ushort)(0x4000 | config.Length));
        config.CopyTo(target[4..]);
        var padding = target[(4 + config.Length)..];
        // 剩余空间为一个合法的 EBML Void，Tracks 和 TrackEntry 的长度均不变。
        padding[0] = 0xEC;
        padding[1] = (byte)(0x80 | (padding.Length - 2));
        padding[2..].Clear();
    }

    private static bool Next(ReadOnlySpan<byte> source, ref int at, out Element result)
    {
        int start = at;
        result = default;
        if (!Integer(source, ref at, true, out var id) || !Integer(source, ref at, false, out var size) ||
            size < 0 || size > source.Length - at) return false;
        result = new Element((uint)id, start, at, at + (int)size);
        at = result.End;
        return true;
    }

    // EBML 标识保留前导位，长度去掉前导位，全 1 表示未知长度，仅允许外层 Segment 使用。
    private static bool Integer(ReadOnlySpan<byte> data, ref int at, bool id, out long value)
    {
        value = 0;
        if ((uint)at >= data.Length || data[at] == 0) return false;
        int width = 1, bit = 128;
        while ((data[at] & bit) == 0) { bit >>= 1; width++; }
        if (width > (id ? 4 : 8) || width > data.Length - at) return false;
        value = id ? data[at] : data[at] & (bit - 1);
        for (int i = 1; i < width; i++) value = (value << 8) | data[at + i];
        at += width;
        if (!id && value == (1L << (7 * width)) - 1) value = -1;
        return true;
    }

    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        uint value = uint.MaxValue;
        foreach (byte next in bytes)
        {
            value ^= next;
            for (int i = 0; i < 8; i++) value = (value >> 1) ^ ((value & 1) == 1 ? 0xEDB88320u : 0u);
        }
        return ~value;
    }
}
