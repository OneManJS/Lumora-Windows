using System.Windows;
using System.Windows.Controls;
using Lumora.Windows.Playback;

namespace Lumora.Windows;

internal sealed partial class SettingsPane
{
    private readonly Guid _freshLocalId = Guid.NewGuid();
    private bool _clearLocal;
    internal readonly CheckBox ContinuousFiles = new(), LocalResume = new(), LocalPreview = new();
    internal readonly Button ClearLocal = new();
    internal readonly Button ClearFileMarks = new(), ClearLibraryMarks = new();
    private bool _discardFileMarks, _discardLibraryMarks;

    private void MomentOptions(StackPanel page, bool signedIn)
    {
        var marks = Group(page);
        void Add(Button button, bool local)
        {
            button.Content = "清空书签";
            button.FontSize = 13;
            button.Padding = new Thickness(14, 8, 14, 8);
            button.Click += (_, _) =>
            {
                ref var selected = ref (local ? ref _discardFileMarks : ref _discardLibraryMarks);
                selected = !selected;
                button.Content = selected ? "撤销清空" : "清空书签";
                MarkEdited();
            };
            Row(marks, local ? "本地文件的时间书签" : "媒体库的时间书签",
                local ? "清空本机保存的书签和循环片段，不影响续播记录和视频原件" :
                "仅清空当前登录在本机的书签和循环片段，不影响服务端进度", button, "\uE8A4");
        }
        Add(ClearFileMarks, true);
        if (signedIn) Add(ClearLibraryMarks, false);
    }

    private Guid LocalPolicy => LocalResume.IsChecked != true ? Guid.Empty :
        _clearLocal || _initial.LocalResumeId == Guid.Empty ? _freshLocalId : _initial.LocalResumeId;

    private void LocalOptions(StackPanel page)
    {
        var local = Group(page);
        ContinuousFiles.Style = LocalResume.Style = LocalPreview.Style = (Style)FindResource("Switch");
        ContinuousFiles.IsChecked = _edit.LocalAutoPlay;
        LocalResume.IsChecked = _edit.LocalResumeId != Guid.Empty;
        LocalPreview.IsChecked = _edit.LocalPreview;
        Row(local, "连续播放本地队列", "选择多个视频或文件夹后，播完自动切换到下一项", ContinuousFiles, "\uE8FD");
        Row(local, "本地悬停预览", "光标停在进度条时读取附近一帧，仅限本机固定磁盘。低性能设备可关闭", LocalPreview, "\uE7C5");
        Row(local, "重启后续播本地文件", "再次打开同一文件时恢复进度。仅当前 Windows 用户可用，关闭并保存会清空记录",
            LocalResume, "\uE81C");
        if (_edit.LocalResumeId == Guid.Empty) return;
        ClearLocal.Content = "清空记录";
        ClearLocal.FontSize = 13;
        ClearLocal.Padding = new Thickness(14, 8, 14, 8);
        ClearLocal.Click += (_, _) =>
        {
            _clearLocal = !_clearLocal;
            ClearLocal.Content = _clearLocal ? "撤销清空" : "清空记录";
            MarkEdited();
            if (_clearLocal) _status.Text = "保存后清空本地续播记录";
        };
        Row(local, "本地续播记录", "最近 128 个文件，按大小和修改时间区分版本，不影响媒体库与原文件", ClearLocal, "\uE74D");
    }
}

public partial class MainWindow
{
    private void ClearMoments(bool local)
    {
        var book = local ? MomentBook.Files(ViewerPath) : _libraryMarks;
        book.Clear();
        if (ActivePlayer?.IsLocal == local) ActivePlayer.ForgetMoments();
    }
}
