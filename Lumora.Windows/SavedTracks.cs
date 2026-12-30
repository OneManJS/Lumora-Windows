using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Lumora.Windows.Playback;

namespace Lumora.Windows;

public partial class MainWindow
{
    private string TrackPath => Path.ChangeExtension(_settingsPath, ".tracks");

    private bool RestoreTrackMemory(string? restoredLogin)
    {
        _tracks = new TrackMemory();
        _viewer = _viewer with { KeepTracks = false };
        try
        {
            if (restoredLogin == null || !_viewer.RememberTracks)
            {
                File.Delete(TrackPath);
                return true;
            }
            if (!File.Exists(TrackPath)) return true;
            using var stream = File.OpenRead(TrackPath);
            if (stream.Length is <= 0 or > 256 * 1024) return false;
            var data = new byte[stream.Length];
            stream.ReadExactly(data);
            _tracks = TrackMemory.Unprotect(data, _viewer, restoredLogin);
            _viewer = _viewer with { KeepTracks = true };
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            // 独立降级，记录损坏时不影响登录与播放。
            return false;
        }
    }

    private void SaveTrackMemory(ViewerSettings options, TrackMemory memory, bool closing = false)
    {
        if (_savedLogin == null || !options.KeepTracks && !_viewer.KeepTracks) return;
        var file = TrackPath;
        try
        {
            // 另一个窗口可能已经退出、切换账号或关闭了跨启动记忆。
            if (closing && (!memory.Changed || !File.Exists(file))) return;
            if (JsonSerializer.Deserialize<Preferences>(File.ReadAllText(_settingsPath))?.Login != _savedLogin)
                throw new IOException();
            if (!options.KeepTracks)
            {
                File.Delete(file);
                return;
            }
            var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, memory.Protect(options, _savedLogin));
                File.Move(temp, file, true);
                memory.Changed = false;
            }
            finally { File.Delete(temp); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            if (!closing) throw new IOException("未能保存选轨偏好，请检查当前登录和本机目录权限。", ex);
        }
    }
}
