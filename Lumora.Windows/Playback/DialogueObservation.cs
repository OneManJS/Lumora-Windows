using System.Globalization;
using System.Runtime.InteropServices;

namespace Lumora.Windows.Playback;

internal sealed partial class MpvEngine
{
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_unobserve_property(nint ctx, ulong request);

    private ulong _watchCue;
    private string? _cueText;
    private double _cueStart = -1, _cueEnd = -1;
    private bool _cueChanged;

    // 只有在台词本中查看不能预读的轨道时才订阅。关闭面板后不再采集文字。
    internal void WatchDialogue(bool enabled)
    {
        if (_watchCue != 0 && _handle != 0)
            for (ulong i = 0; i < 3; i++) mpv_unobserve_property(_handle, _watchCue + i);
        _watchCue = 0;
        _cueText = null;
        _cueStart = _cueEnd = -1;
        _cueChanged = false;
        if (!enabled || _handle == 0) return;
        _watchCue = ++_nextCommand;
        _nextCommand += 2;
        mpv_observe_property(_handle, _watchCue, "sub-text", StringFormat);
        mpv_observe_property(_handle, _watchCue + 1, "sub-start", StringFormat);
        mpv_observe_property(_handle, _watchCue + 2, "sub-end", StringFormat);
    }

    private void ReadDialogue(NativeEvent evt)
    {
        if (_watchCue == 0 || evt.Request < _watchCue || evt.Request >= _watchCue + 3 || evt.Data == 0) return;
        var change = Marshal.PtrToStructure<PropertyChange>(evt.Data);
        string? value = change.Format == StringFormat && change.Data != 0 ?
            Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(change.Data)) : null;
        if (evt.Request == _watchCue) _cueText = value;
        else
        {
            double stamp = double.TryParse(value, NumberStyles.Float, Invariant, out double n) && double.IsFinite(n) ? n : -1;
            if (evt.Request == _watchCue + 1) _cueStart = stamp;
            else _cueEnd = stamp;
        }
        _cueChanged = true;
    }

    internal DialogueCue? TakeDialogue(double position)
    {
        if (!_cueChanged) return null;
        _cueChanged = false;
        if (string.IsNullOrWhiteSpace(_cueText) || _cueStart < 0 || _cueEnd <= _cueStart ||
            position < _cueStart - .1 || position > _cueEnd + .1) return null;
        string line = _cueText[..Math.Min(_cueText.Length, DialogueScript.LineLimit)];
        return new DialogueCue(_cueStart, _cueEnd, line.ReplaceLineEndings(" ").Trim());
    }
}
