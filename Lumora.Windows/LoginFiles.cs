using System.IO;
using System.Text.Json;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

namespace Lumora.Windows;

public partial class MainWindow
{
    private string? _savedLogin;
    private MomentBook _libraryMarks = MomentBook.Session();

    private void WritePreferences(LibraryClient client, string? login)
    {
        var settings = new Preferences(_device, login == null ? "" : client.Address.AbsoluteUri, login);
        Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
        var temp = _settingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(settings));
            File.Move(temp, _settingsPath, true);
        }
        finally { File.Delete(temp); }
    }

    private bool SameLogin(string? login)
    {
        using var stream = File.OpenRead(_settingsPath);
        return JsonSerializer.Deserialize<Preferences>(stream) is { } current && current.Login == login;
    }

    private void ResetLoginFiles()
    {
        _savedLogin = null;
        _tracks = new TrackMemory();
        _viewer = _viewer with { KeepTracks = false };
        _later = new LaterList(_settingsPath, null);
        _libraryMarks = MomentBook.Session();
    }

    private string StartLoginFiles(LibraryClient client, string? session)
    {
        // 只有自动恢复的同一份加密登录才复用本机数据，手动登录一律重新开始。
        string message = "";
        ResetLoginFiles();
        try
        {
            LocalBookmarks.Exclusive(_settingsPath, () =>
            {
                if (session != null && !SameLogin(session))
                {
                    message = "另一窗口已更换登录，本次不保存个人记录。";
                    return;
                }
                string? login = session;
                if (session == null)
                {
                    login = Remember.IsChecked == true ? client.ProtectLogin() : null;
                    WritePreferences(client, login);
                    try { MomentBook.ClearPrevious(_settingsPath, login); }
                    catch (Exception ex) when (MomentBook.StorageError(ex))
                    {
                        message = "未能清理上次登录的时间书签，本次书签仅在当前登录有效。";
                    }
                }
                _savedLogin = login;
                if (message.Length == 0) _libraryMarks = MomentBook.Library(_settingsPath, login);
                if (!RestoreTrackMemory(session)) message += "未能读取或清理选轨记录，本次使用默认语言偏好。";
                _later = new LaterList(_settingsPath, login);
                if (!_later.Load(session != null)) message += "未能读取或清理本机的稍后看清单。";
            });
        }
        catch (Exception ex) when (MomentBook.StorageError(ex))
        {
            ResetLoginFiles();
            message = "设备配置未保存，本次不保存个人记录。";
        }
        return message;
    }

    private (bool Cleared, string Message) EndLoginFiles(LibraryClient client)
    {
        string message = "";
        var login = _savedLogin;
        try { _libraryMarks.EndLogin(); }
        catch (Exception ex) when (MomentBook.StorageError(ex)) { message += "未能清理本机时间书签。"; }
        ResetLoginFiles();
        try
        {
            LocalBookmarks.Exclusive(_settingsPath, () =>
            {
                // 旧窗口晚于其他账号退出时，只结束自己的网络会话。
                if (!File.Exists(_settingsPath) || !SameLogin(login)) return;
                WritePreferences(client, null);
                if (!RestoreTrackMemory(null)) message += "未能清理本机选轨记录。";
                if (!_later.Load(false)) message += "未能清理稍后看清单。";
                // 处理其他进程在凭据置空前刚完成的写入。
                try { MomentBook.ClearPrevious(_settingsPath, null); }
                catch (Exception ex) when (MomentBook.StorageError(ex)) { message += "未能清理本机时间书签。"; }
            });
            return (true, message);
        }
        catch (Exception ex) when (MomentBook.StorageError(ex)) { return (false, message); }
    }
}
