using System.IO;
using System.Runtime.InteropServices;
using Lumora.Windows.Playback;

internal static partial class Program
{
    // 用随包播放库的独立 PCM 文件输出测量合成单频信号，不接触扬声器和系统默认音量。
    private static class SoundProbe
    {
        private const string Lib = "libmpv-2.dll";
        private const int Rate = 48000;

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        private static extern nint mpv_create();
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        private static extern int mpv_set_option_string(nint handle,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        private static extern int mpv_initialize(nint handle);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        private static extern int mpv_command(nint handle, nint[] args);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        private static extern nint mpv_wait_event(nint handle, double seconds);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        private static extern void mpv_terminate_destroy(nint handle);

        private static void Generate(string input)
        {
            (int Hz, double Amplitude)[] tones = [(60, .1), (2500, .1), (960, .018), (960, .88), (960, .018), (2500, .97)];
            int length = Rate * tones.Length * 4;
            using var output = new BinaryWriter(File.Create(input));
            output.Write("RIFF"u8);
            output.Write(length + 36);
            output.Write("WAVEfmt "u8);
            output.Write(16);
            output.Write((short)1);
            output.Write((short)2);
            output.Write(Rate);
            output.Write(Rate * 4);
            output.Write((short)4);
            output.Write((short)16);
            output.Write("data"u8);
            output.Write(length);
            foreach (var tone in tones)
            for (int i = 0; i < Rate; i++)
            {
                var sample = (short)(Math.Sin(2 * Math.PI * tone.Hz * i / Rate) * tone.Amplitude * 32767);
                output.Write(sample);
                output.Write(sample);
            }
        }

        private static void Render(string input, string path, SoundMode mode)
        {
            var h = mpv_create();
            if (h == 0) throw new InvalidOperationException("无法创建声音测量内核");
            void Set(string key, string value)
            {
                if (mpv_set_option_string(h, key, value) < 0) throw new InvalidOperationException($"测量设置失败 {key}");
            }
            try
            {
                Set("config", "no");
                Set("load-scripts", "no");
                Set("terminal", "no");
                Set("video", "no");
                Set("audio-display", "no");
                Set("untimed", "yes");
                Set("ao", "pcm");
                Set("ao-pcm-file", path);
                Set("ao-pcm-waveheader", "no");
                Set("audio-format", "s16");
                Set("audio-channels", "stereo");
                Set("volume", "100");
                if (mode != SoundMode.Original) Set("af", SoundEffects.Filter(mode));
                if (mpv_initialize(h) < 0) throw new InvalidOperationException("无法初始化 PCM 输出");
                nint[] command = [Marshal.StringToCoTaskMemUTF8("loadfile"), Marshal.StringToCoTaskMemUTF8(input), 0];
                try
                {
                    if (mpv_command(h, command) < 0) throw new InvalidOperationException("无法读取测试信号");
                }
                finally { foreach (var arg in command) Marshal.FreeCoTaskMem(arg); }
                var deadline = Environment.TickCount64 + 12000;
                while (Environment.TickCount64 < deadline)
                {
                    var id = Marshal.ReadInt32(mpv_wait_event(h, .25));
                    if (id == 7) return;
                    if (id == 1) break;
                }
                throw new TimeoutException("PCM 测量超时");
            }
            finally { mpv_terminate_destroy(h); }
        }

        internal static void CheckLevels(string directory)
        {
            var input = Path.Combine(directory, "测试信号.wav");
            Generate(input);
            (double Bass, double Voice, double Quiet, double Loud, double Peak) Measure(SoundMode mode)
            {
                var path = Path.Combine(directory, $"{mode}.raw");
                Render(input, path, mode);
                var data = File.ReadAllBytes(path);
                if (Math.Abs(data.Length / 4 - 6 * Rate) > 480)
                    throw new InvalidOperationException("PCM 实际长度与测试信号不符");
                double Decibels(int second)
                {
                    double sum = 0;
                    for (int i = Rate / 2; i < Rate * 8 / 10; i++)
                    {
                        var amplitude = BitConverter.ToInt16(data, (second * Rate + i) * 4) / 32768d;
                        sum += amplitude * amplitude;
                    }
                    return 10 * Math.Log10(sum / (Rate * .3));
                }
                double peak = 0;
                for (int i = 0; i < data.Length; i += 2)
                    peak = Math.Max(peak, Math.Abs(BitConverter.ToInt16(data, i) / 32768d));
                var result = (Decibels(0), Decibels(1), Decibels(2), Decibels(3), peak);
                Console.WriteLine($"{SoundEffects.Name(mode)} · 60 Hz 与 2500 Hz 分别 {result.Item1:0.0} / " +
                    $"{result.Item2:0.0} dBFS，强弱差 {result.Item4 - result.Item3:0.0} dB，峰值 {peak:0.000}");
                return result;
            }
            var raw = Measure(SoundMode.Original);
            var voice = Measure(SoundMode.Dialogue);
            var night = Measure(SoundMode.Night);
            Check(Math.Abs(raw.Bass - raw.Voice) < .1 && raw.Peak is > .965 and < .975,
                "原声 60 Hz 和 2500 Hz 等幅输出，保留原峰值");
            Check(voice.Bass < raw.Bass - 6 && voice.Voice - raw.Voice is > 2.8 and < 3.2 && voice.Peak <= .941,
                "对白模式衰减低频并提高人声频段，限制峰值");
            Check(night.Loud - night.Quiet < raw.Loud - raw.Quiet - 10 && night.Quiet >= raw.Quiet &&
                night.Peak <= .601, "夜间模式缩小强弱音差且抑制突发峰值");
        }
    }
}
