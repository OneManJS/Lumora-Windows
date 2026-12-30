using System.Globalization;
using System.Runtime.InteropServices;
using Lumora.Windows.Server;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]

namespace Lumora.Windows.Playback;

internal enum PlayerEvent { Loaded, ChaptersChanged, Playing, Ended, Failed, CommandFailed, SeekFailed, CacheChanged }
internal enum DecoderMode { Auto, CopyBack, Software }
internal sealed record Track(string Id, string Title, bool Selected, int? Index, string? ExternalFile, string? Language,
    string? Name = null, bool Default = false, bool Forced = false, bool Commentary = false, bool Secondary = false);
internal sealed record PlaybackTuning(double Volume, bool Muted, double Rate, double Crop, double SubtitleScale,
    bool SubtitlesOff, string? AudioLanguage, string? SubtitleLanguage = null, CaptionStyle? Captions = null);

/// <summary>使用 libmpv 客户端 ABI。工作线程初始化，完成后由界面串行消费事件，停止轮询后异步释放。</summary>
internal sealed partial class MpvEngine : IAsyncDisposable
{
    private const string Lib = "libmpv-2.dll";
    private nint _handle;
    private ulong _nextCommand = 10_000;
    private readonly Dictionary<ulong, Action<bool>> _replies = [];
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeEvent
    {
        public int Id;
        public int Error;
        public ulong Request;
        public nint Data;
    }

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint mpv_create();
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_initialize(nint ctx);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern void mpv_terminate_destroy(nint ctx);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_set_option_string(nint ctx, string key,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_command_async(nint ctx, ulong request, nint[] args);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint mpv_wait_event(nint ctx, double timeout);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint mpv_get_property_string(nint ctx, string property);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern void mpv_free(nint pointer);

    // 0.41 的 auto-safe 还会为不受支持的片源创建 Vulkan 回拷设备。
    // 实测在 Windows 上反复失败会累积事件句柄。限定尝试顺序，仍保留 NVDEC 对 HEVC 4:4:4 的支持。
    public static string DecoderOption(DecoderMode mode) => mode switch
    {
        DecoderMode.Software => "no",
        DecoderMode.CopyBack => "d3d11va-copy,dxva2-copy,nvdec-copy",
        _ => "d3d11va,d3d11va-copy,nvdec-copy"
    };

    internal sealed record Settings(nint Window, double Start, bool Silent, string? LocalFile, DecoderMode Decoder,
        PlaybackTuning? Tuning, bool Paused, bool Follow, OutputProfile Output, NetworkMode Network, RenderProfile Render,
        DecoderThreads Threads = DecoderThreads.Auto);

    internal int RequestedThreads { get; private set; }

    private MpvEngine(nint handle, VideoOutput video)
    {
        _handle = handle;
        Video = video;
    }

    internal static MpvEngine Open(Settings settings, MpvEngine? idle)
    {
        if (idle != null)
        {
            try
            {
                if (idle.Video.Matches(settings))
                {
                    idle.Video.Stage = "设置新文件";
                    idle.ConfigureMedia(settings, reuse: true);
                    idle.PrepareLegacyVvc(settings.LocalFile);
                    idle.Video.Stage = "重建观察项";
                    idle.Observe();
                    idle.ObserveLists();
                    idle.Video.Stage = "完成初始化";
                    return idle;
                }
            }
            catch (InvalidOperationException)
            {
                // 某些驱动或内核只允许在初始化时设置选项。回到完整初始化路径。
            }
            catch
            {
                idle.Destroy();
                throw;
            }
            idle.Destroy();
        }
        var handle = mpv_create();
        if (handle == 0) throw new InvalidOperationException("无法创建播放内核。");
        var engine = new MpvEngine(handle, new VideoOutput(settings.Window, settings.Silent, settings.LocalFile != null,
            settings.Render.Backend));
        try
        {
            engine.ConfigureCore();
            engine.ConfigureMedia(settings, reuse: false);
            if (mpv_initialize(handle) < 0) throw new InvalidOperationException("播放内核初始化失败。");
            engine.PrepareLegacyVvc(settings.LocalFile);
            engine.Observe();
            engine.ObserveLists();
            engine.Video.Stage = "完成初始化";
            return engine;
        }
        catch
        {
            engine.Destroy();
            throw;
        }
    }

    private void ConfigureCore()
    {
        Option("config", "no");
        Option("load-scripts", "no");
        Option("ytdl", "no");
        Option("terminal", "no");
        Option("input-default-bindings", "no");
        Option("input-vo-keyboard", "no");
        Option("osc", "no");
        Option("save-position-on-quit", "no");
        Option("vd-lavc-software-fallback", "3");
        // 在 0.41 的默认名单上补充 DVD、电视录像常见的 MPEG-2，驱动不支持时仍允许回退软解。
        Option("hwdec-codecs", "h264,vc1,hevc,vp8,vp9,av1,prores,prores_raw,ffv1,dpx,mpeg2video");
        RenderProfile.ConfigureBackend(Video.Backend, Option);
        Option("vo", "gpu-next,gpu");
        Option("wid", Video.Window.ToInt64().ToString(Invariant));
        if (Video.Silent) Option("ao", "null");
        Option("user-agent", LibraryClient.Agent);
        Option("network-timeout", "25");
        if (Video.Local) Option("demuxer-max-bytes", "128MiB");
        else
        {
            Option("cache", "yes");
            Option("cache-on-disk", "no");
            Option("cache-pause-initial", "no");
        }
    }

    private void ConfigureMedia(Settings settings, bool reuse)
    {
        var tuning = settings.Tuning;
        if (reuse) ResetFileOptions();
        Option("force-window", settings.Follow || settings.Output.Passthrough ? "no" : "yes");
        Option("pause", settings.Paused ? "yes" : "no");
        Option("keep-open", settings.Follow ? "yes" : "no");
        Option("start", settings.Start > 0 ? settings.Start.ToString("0.###", Invariant) : "none");
        // 只允许本地文件查找同名字幕，切换目录时也要明确清空上一部的字幕搜索路径。
        Option("sub-auto", Video.Local ? "exact" : "no");
        if (settings.LocalFile is { } file)
        {
            Option("sub-file-paths", LocalFiles.SubtitleFolders(file));
            ConfigureTransport(file);
        }
        Option("hwdec", DecoderOption(settings.Decoder));
        // 同一视频输出会复用到下一部，回到自动档也要显式清掉上一次的请求。发生软解回退时仍可沿用。
        RequestedThreads = DecoderThreadPolicy.Request(settings.Threads, Environment.ProcessorCount);
        Option("vd-lavc-threads", RequestedThreads.ToString(Invariant));
        settings.Render.Apply(Option);
        settings.Output.ApplyVideo(Option);
        settings.Output.ApplyAudio(Option);
        Option("af", SoundEffects.Filter(settings.Output.ActiveSound));
        Option("slang", LanguagePreference.Priority(tuning?.SubtitleLanguage, "zh,chi,zho,chs,cht,eng"));
        Option("alang", LanguagePreference.Priority(tuning?.AudioLanguage, "zh,chi,zho,cmn,yue,eng,jpn"));
        Option("sid", tuning?.SubtitlesOff == true ? "no" : "auto");
        Option("volume", (tuning?.Volume ?? 75).ToString(Invariant));
        Option("mute", tuning?.Muted == true ? "yes" : "no");
        Option("speed", (tuning?.Rate ?? 1).ToString(Invariant));
        Option("sub-scale", (tuning?.SubtitleScale ?? 1).ToString(Invariant));
        tuning?.Captions?.Apply(Option);
        Option("panscan", (tuning?.Crop ?? 0).ToString(Invariant));
        if (!Video.Local) NetworkBuffer.For(settings.Network).Apply(Option);
    }

    private void Option(string name, string value)
    {
        if (mpv_set_option_string(_handle, name, value) < 0)
            throw new InvalidOperationException($"播放内核不支持此选项：{name}");
    }

    public bool Command(params string[] arguments) =>
        Send(arguments[0] switch { "loadfile" => 1, "seek" => 3, _ => 2 }, arguments);

    // 外挂字幕和截图都可能在稍后才完成，不能用入队成功代替执行成功。
    internal void CommandWithReply(Action<bool> completed, params string[] arguments)
    {
        var id = ++_nextCommand;
        if (Send(id, arguments)) _replies[id] = completed;
        else completed(false);
    }

    private bool Send(ulong request, string[] arguments) => Send(_handle, request, arguments);

    private static bool Send(nint handle, ulong request, string[] arguments)
    {
        if (handle == 0) return false;
        // 逐个传参，不拼接命令行。文件名的空格、引号、中文都按原文传递。
        var args = new nint[arguments.Length + 1];
        try
        {
            for (int i = 0; i < arguments.Length; i++)
                args[i] = Marshal.StringToCoTaskMemUTF8(arguments[i]);
            return mpv_command_async(handle, request, args) >= 0;
        }
        finally
        {
            foreach (var pointer in args) Marshal.FreeCoTaskMem(pointer);
        }
    }

    public IEnumerable<PlayerEvent> Events()
    {
        while (_handle != 0)
        {
            var evt = Marshal.PtrToStructure<NativeEvent>(mpv_wait_event(_handle, 0));
            switch (evt.Id)
            {
                case 0: yield break;
                case 3 when evt.Request == InitialTracks:
                    ReadingTracks = false;
                    if (evt.Error >= 0) UpdateList(evt);
                    if (HaveInitialTracks()) yield return PlayerEvent.Loaded;
                    break;
                case 3 when evt.Request == CacheRequest:
                    ReadCache(evt);
                    yield return PlayerEvent.CacheChanged;
                    break;
                case 5 when evt.Request == FrameRequest:
                    FinishFrame(evt);
                    break;
                case 5 when _replies.Remove(evt.Request, out var complete):
                    complete(evt.Error >= 0);
                    break;
                case 5 when evt.Error < 0:
                    yield return evt.Request switch
                    {
                        1 => PlayerEvent.Failed, 3 => PlayerEvent.SeekFailed, _ => PlayerEvent.CommandFailed
                    };
                    break;
                case 7:
                    // 只有自然结束才可能完播。停止、重定向和读取失败不能冒充正常结尾。
                    var reason = Marshal.ReadInt32(evt.Data);
                    EndError = reason == 4 ? Marshal.ReadInt32(evt.Data, sizeof(int)) : 0;
                    if (reason == 0) yield return PlayerEvent.Ended;
                    else if (reason != 5) yield return PlayerEvent.Failed;
                    break;
                case 8:
                    ReadInitialTracks();
                    if (HaveInitialTracks()) yield return PlayerEvent.Loaded;
                    break;
                case 20: SeekSerial++; break;
                case 21:
                    RestartedSeek = SeekSerial;
                    yield return PlayerEvent.Playing;
                    break;
                case 22 when evt.Request is TrackRequest or ChapterRequest:
                    UpdateList(evt);
                    if (evt.Request == ChapterRequest) yield return PlayerEvent.ChaptersChanged;
                    else if (HaveInitialTracks()) yield return PlayerEvent.Loaded;
                    break;
                case 22:
                    if (_watchCue != 0 && evt.Request >= _watchCue) ReadDialogue(evt);
                    else OnProperty(evt);
                    break;
                case 25:
                    ContinueLoad(_handle, evt, this);
                    break;
            }
        }
    }

    internal int EndError { get; private set; }

    public string? Get(string name)
    {
        if (_handle == 0) return null;
        if (_properties.TryGetValue(name, out var cached)) return cached;
        return ReadProperty(_handle, name);
    }

    private static string? ReadProperty(nint handle, string name)
    {
        nint result = mpv_get_property_string(handle, name);
        if (result == 0) return null;
        try { return Marshal.PtrToStringUTF8(result); }
        finally { mpv_free(result); }
    }

    public double Number(string key, double fallback = 0) =>
        double.TryParse(Get(key), NumberStyles.Float, Invariant, out var n) && double.IsFinite(n) ? n : fallback;

    public void SetNumber(string key, double value)
    {
        if (PositionLine(key) is { } line)
        {
            line.Requested = value;
            PositionCaption(line);
            return;
        }
        Command("set", key, value.ToString("0.###", Invariant));
    }

    private nint Detach()
    {
        NotifyWindow(0);
        var handle = Interlocked.Exchange(ref _handle, 0);
        _vvc?.Discard();
        _vvc = null;
        _frameReply = null;
        _replies.Clear();
        return handle;
    }

    private void Destroy()
    {
        var handle = Detach();
        Video.Stage = "结束未启动的内核";
        if (handle != 0) mpv_terminate_destroy(handle);
    }

    public async ValueTask DisposeAsync()
    {
        var handle = Detach();
        if (handle != 0) await Task.Run(() =>
        {
            Video.Stage = "正在结束内核";
            mpv_terminate_destroy(handle);
            Video.Stage = "已结束内核";
        });
    }
}
