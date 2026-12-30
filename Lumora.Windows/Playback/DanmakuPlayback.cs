using System.Globalization;
using System.IO;
using System.Windows;
using System.Xml;
using Microsoft.Win32;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private const string DanmakuId = "730";
    private CancellationTokenSource? _commentLoad;
    private DanmakuFile? _comments;
    private DanmakuTimeline? _commentPlan;
    private DanmakuStyle _commentStyle = new();
    private double _commentDelay;
    private bool _commentVisible, _overlayPending, _scrollingComments;
    private int _overlayRevision, _overlayWidth;
    private double _overlayPosition = -1;
    internal string CommentOverlay { get; private set; } = "";
    internal string? CommentError { get; private set; }
    internal bool CommentsVisible => _commentVisible && _commentPlan != null;
    internal int CommentCount => _commentPlan?.Count ?? 0;

    internal bool AddCompanionFile(string path, DragDropKeyStates keys = DragDropKeyStates.None)
    {
        if (!string.Equals(Path.GetExtension(path), ".xml", StringComparison.OrdinalIgnoreCase))
            return AddLocalSubtitle(path, keys.HasFlag(DragDropKeyStates.ShiftKey));
        _ = ImportCommentsAsync(path);
        return true;
    }

    private void PickComments()
    {
        var current = Engine;
        var picker = new OpenFileDialog { Title = "载入本地弹幕", Filter = "XML 弹幕|*.xml" };
        if (picker.ShowDialog(Window.GetWindow(this)) == true && Engine == current)
            _ = ImportCommentsAsync(picker.FileName);
    }

    internal Task ImportCommentsAsync(string path) => PlanCommentsAsync(path, _commentStyle);

    private void ChangeComments(DanmakuStyle style)
    {
        if (_commentLoad != null) return;
        if (_comments == null) _commentStyle = style;
        else _ = PlanCommentsAsync(null, style);
    }

    private async Task PlanCommentsAsync(string? path, DanmakuStyle style)
    {
        if (!_ready || _stopping || _switching || Engine is not { } mpv) return;
        _commentLoad?.Cancel();
        using var job = _commentLoad = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var token = job.Token;
        var existing = _comments;
        CommentError = null;
        bool Current() => !token.IsCancellationRequested && job == _commentLoad && Engine == mpv &&
            !_stopping && !_switching && _ready;
        try
        {
            var (file, plan) = await Task.Run(() =>
            {
                var parsed = path != null ? DanmakuFile.Read(path, token) : existing!;
                return (parsed, new DanmakuTimeline(parsed, style, token));
            }, token);
            if (!Current()) return;
            _comments = file;
            _commentPlan = plan;
            _commentStyle = style;
            if (path != null)
            {
                _commentDelay = 0;
                _commentVisible = true;
                ShowAction($"已载入 {file.Comments.Length} 条弹幕");
            }
            _overlayPosition = -1;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or XmlException or NotSupportedException or InvalidOperationException)
        {
            if (!Current()) return;
            CommentError = ex switch
            {
                InvalidDataException => ex.Message,
                XmlException => "弹幕 XML 格式有误或包含不允许的内容。",
                _ => "无法读取弹幕，请检查文件和访问权限。"
            };
            ShowAction(CommentError);
        }
        finally
        {
            if (job == _commentLoad)
            {
                _commentLoad = null;
                _optionsAt = 0;
                RefreshCommentButton();
            }
        }
    }

    private void ToggleComments()
    {
        if (!_ready || _switching || _stopping) return;
        if (_comments == null) { ShowOptions(DanmakuTab); return; }
        _commentVisible = !_commentVisible;
        RefreshCommentButton();
        if (!_commentVisible) ClearCommentOverlay();
        ShowAction(_commentVisible ? "已显示弹幕" : "已隐藏弹幕");
    }

    private void RemoveComments()
    {
        _commentLoad?.Cancel();
        _commentLoad = null;
        _comments = null;
        _commentPlan = null;
        _commentVisible = false;
        RefreshCommentButton();
        _commentDelay = 0;
        CommentError = null;
        ClearCommentOverlay();
    }

    private void ClearCommentOverlay()
    {
        _scrollingComments = false;
        _overlayPosition = -1;
        if (CommentOverlay.Length == 0 && !_overlayPending) return;
        _overlayRevision++;
        _overlayPending = false;
        CommentOverlay = "";
        Engine?.Command("osd-overlay", DanmakuId, "none", "");
    }

    private void RenderComments(MpvEngine mpv, double position, bool paused)
    {
        if (_commentPlan == null || !_commentVisible) return;
        if (_seekPending || position < 0 || mpv.Get("seeking") == "yes" || IsMini ||
            Video.ActualWidth < 320 || Video.ActualHeight < 180 || Window.GetWindow(this)?.WindowState == WindowState.Minimized)
        {
            ClearCommentOverlay();
            return;
        }
        bool stopped = paused || mpv.Get("paused-for-cache") == "yes";
        if (stopped) _scrollingComments = false;
        if (_overlayPending) return;
        int width = Math.Clamp((int)Math.Round(Video.ActualWidth / Video.ActualHeight * 720), 320, 4096);
        if (position == _overlayPosition && width == _overlayWidth) return;
        string text = _commentPlan.Render(position - _commentDelay, width, out bool moving);
        _scrollingComments = moving && !stopped;
        // 没有弹幕、暂停或只显示固定文字时不逐帧发送命令。叠层积压时丢弃中间位置。
        _overlayPosition = position;
        if (text == CommentOverlay && width == _overlayWidth) return;
        _overlayWidth = width;
        if (text.Length == 0) { ClearCommentOverlay(); return; }
        var revision = ++_overlayRevision;
        _overlayPending = true;
        CommentOverlay = text;
        mpv.CommandWithReply(success =>
        {
            if (Engine != mpv || revision != _overlayRevision) return;
            _overlayPending = false;
            if (success) return;
            _commentVisible = false;
            RefreshCommentButton();
            ClearCommentOverlay();
            CommentError = "当前播放内核无法显示弹幕。";
            Notify(CommentError);
        }, "osd-overlay", DanmakuId, "ass-events", text, width.ToString(CultureInfo.InvariantCulture), "720");
    }
}
