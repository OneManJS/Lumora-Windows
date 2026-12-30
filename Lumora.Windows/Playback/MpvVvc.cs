using System.Runtime.InteropServices;

namespace Lumora.Windows.Playback;

internal sealed partial class MpvEngine
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeHook
    {
        public nint Name;
        public ulong Id;
    }

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_hook_add(nint ctx, ulong request, string name, int priority);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_hook_continue(nint ctx, ulong id);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_set_property_string(nint ctx, string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string value);

    private const ulong VvcLoad = 15;
    private VvcInput? _vvc;
    internal bool LegacyVvc { get; private set; }
    internal static int VvcStreams => VvcInput.Count;

    private void PrepareLegacyVvc(string? file)
    {
        _vvc = VvcInput.Prepare(_handle, file, ref Video.VvcRegistration);
        if (_vvc != null && mpv_hook_add(_handle, VvcLoad, "on_load", 0) < 0)
        {
            _vvc.Discard();
            _vvc = null;
        }
    }

    // 保留用户打开的原始路径，让同名外挂字幕、进度与片名继续匹配。仅在打开数据流时替换输入。
    private static void ContinueLoad(nint handle, NativeEvent evt, MpvEngine? owner)
    {
        var hook = Marshal.PtrToStructure<NativeHook>(evt.Data);
        try
        {
            if (evt.Request != VvcLoad || owner?._vvc is not { } input || owner.LegacyVvc) return;
            owner.LegacyVvc = mpv_set_property_string(handle, "stream-open-filename", input.Address) >= 0;
            if (!owner.LegacyVvc) input.Discard();
        }
        finally { mpv_hook_continue(handle, hook.Id); }
    }
}
