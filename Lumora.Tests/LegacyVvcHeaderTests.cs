using System.Buffers.Binary;
using System.IO;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private static void CheckLegacyVvcHeader()
    {
        // 即使构建机上的新版 FFmpeg 无法输出旧格式，也必须覆盖头部读写与拒绝路径。
        static byte[] Element(string id, byte[] value) =>
            [.. Convert.FromHexString(id), (byte)(0x40 | value.Length >> 8), (byte)value.Length, .. value];

        static byte[] Document(byte[] units, byte type = 1, string codec = "vvc1", bool twice = false,
            bool encoded = false, bool firstCluster = false, bool duplicateName = false)
        {
            var fileType = Element("1A45DFA3", Element("4282", "matroska"u8.ToArray()));
            byte[] privateBytes = [0, 0, 0, 0, .. System.Text.Encoding.ASCII.GetBytes(codec), .. new byte[82], .. units];
            BinaryPrimitives.WriteInt32BigEndian(privateBytes, privateBytes.Length);
            var name = Element("86", "V_QUICKTIME"u8.ToArray());
            byte[] picture = [.. Element("B0", [2, 128]), .. Element("BA", [1, 104])];
            var entry = Element("AE", [
                .. Element("D7", [1]), .. Element("83", [type]), .. name, .. duplicateName ? name : Array.Empty<byte>(),
                .. Element("E0", picture), .. Element("63A2", privateBytes),
                .. encoded ? Element("6D80", []) : Array.Empty<byte>()
            ]);
            var tracks = Element("1654AE6B", twice ? [.. entry, .. entry] : entry);
            var cluster = Element("1F43B675", [0, 1, 2, 3, 4, 5]);
            return [.. fileType, .. Element("18538067", firstCluster ? [.. cluster, .. tracks] : [.. tracks, .. cluster])];
        }

        var annex = Convert.FromHexString("000000010079123456000000010081ABCDEF");
        var record = Convert.FromHexString("FF00655F010223800000028001680000028F00010005007912345690000100050081ABCDEF");
        static LegacyVvcHeader? Parse(byte[] bytes) => LegacyVvcHeader.Read(bytes, bytes.LongLength);
        var source = Document(annex);
        var test = (byte[])source.Clone();
        var header = Parse(test) ?? throw new InvalidOperationException("未识别旧版 VVC 合成片头");
        var end = header.Offset + header.Data.Length;
        Check(test.SequenceEqual(source) && Parse(Document(record)) != null &&
            header.Data.AsSpan().IndexOf("V_MPEGI/ISO/VVC"u8) >= 0 && header.Data.AsSpan().IndexOf(annex) >= 0 &&
            header.Data.AsSpan().IndexOf("V_QUICKTIME"u8) < 0, "识别 Annex B 与配置记录，保留原始参数和输入");
        var expected = (byte[])source.Clone();
        header.Data.CopyTo(expected, header.Offset);
        foreach (int chunk in new[] { 1, 5, 16, 127, 512 })
        {
            var bytes = (byte[])source.Clone();
            for (int at = 0; at < bytes.Length; at += chunk)
                header.Apply(at, bytes.AsSpan(at, Math.Min(bytes.Length - at, chunk)));
            if (!bytes.SequenceEqual(expected)) throw new InvalidDataException($"分块读取不一致，块大小 {chunk}");
        }
        header.Apply(long.MaxValue, test);
        header.Apply(-1, test);
        Check(test.SequenceEqual(source) && Parse(expected) == null &&
            expected.AsSpan(end).SequenceEqual(source.AsSpan(end)), "分块短读、跨界与极大偏移不会改动媒体数据或再次替换");
        for (int i = 0; i < end; i++)
            if (LegacyVvcHeader.Read(source.AsSpan(0, i), source.Length) != null)
                throw new InvalidDataException($"接受了第 {i} 字节截断的轨道头");
        var fake = (byte[])source.Clone();
        fake[fake.AsSpan().IndexOf("vvc1"u8) + 29] = 1;
        byte[][] invalid = [
            fake, Document(annex, 2), Document(annex, codec: "hvc1"), Document(annex, encoded: true),
            Document(annex, duplicateName: true), Document(annex, twice: true), Document(annex, firstCluster: true),
            Document(annex[..9]), Document(annex[9..]), Document(record[..^1]), Document([.. record, 0]),
            Document([.. annex, 0, 0, 0, 1, 0, 0]), [.. source, .. new byte[LegacyVvcHeader.Limit]]
        ];
        Check(invalid.All(bytes => Parse(bytes) == null) && LegacyVvcHeader.Read(source, source.Length - 1) == null,
            "拒绝错误轨道、伪描述、缺失参数、加密、损坏、越界或含糊的旧封装");
        var random = new Random(1660);
        for (int n = 0; n < 10_000; n++)
        {
            byte[] sample = n % 2 == 0 ? (byte[])source.Clone() : Document(record);
            for (int k = 0; k <= n % 5; k++) sample[random.Next(sample.Length)] ^= (byte)random.Next(1, 256);
            var result = LegacyVvcHeader.Read(sample, sample.Length);
            if (result == null) continue;
            if (result.Offset <= 0 || result.Offset + result.Data.Length > sample.Length)
                throw new InvalidDataException("识别结果超出了输入片头");
            result.Apply(0, sample);
        }
        Check(true, "遍历截断边界及一万次固定种子片头扰动，无越界和未处理异常");
    }
}
