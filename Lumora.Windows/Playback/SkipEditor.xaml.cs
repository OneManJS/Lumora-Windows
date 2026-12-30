using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Lumora.Windows.Server;

namespace Lumora.Windows.Playback;

internal sealed record SkipLengths(double Intro, double Credits, bool Automatic)
{
    internal bool Fits(double duration) => double.IsFinite(duration) && duration > 1 &&
        double.IsFinite(Intro) && double.IsFinite(Credits) &&
        (Intro == 0 || Intro >= 1) && (Credits == 0 || Credits >= 2) &&
        Intro + Credits < duration - 1 && Intro + Credits <= duration * .5;

    internal Segment[] Combine(Segment[] original, double duration)
    {
        if (!Fits(duration)) return original;
        var items = original.ToList();
        if (Intro > 0) Fill(new Segment(0, Intro, true) { Personal = true });
        if (Credits > 0) Fill(new Segment(duration - Credits, duration, false) { Personal = true });
        return items.OrderBy(s => s.From).ToArray();

        void Fill(Segment part)
        {
            // 已识别到的同类标记优先。手动范围也不能覆盖另一类有效标记。
            if (original.Any(s => s.Destination(duration) != null &&
                (s.Intro == part.Intro || s.From < part.To && part.From < s.To))) return;
            items.Add(part);
        }
    }
}

internal partial class SkipEditor : UserControl
{
    private readonly string _hint;
    private readonly string? _groupName;
    internal SkipEditor(SkipLengths? values, bool group, string? groupName, string hint)
    {
        InitializeComponent();
        _hint = hint;
        Note.Text = _hint;
        Intro.Text = Display(values?.Intro ?? 0);
        Credits.Text = Display(values?.Credits ?? 0);
        Remove.IsEnabled = values != null;
        Automatic.IsChecked = values?.Automatic == true;
        GroupRow.Visibility = groupName == null ? Visibility.Collapsed : Visibility.Visible;
        _groupName = groupName;
        GroupName.Text = "沿用到" + groupName;
        GroupRow.ToolTip = GroupName.Text;
        AutomationProperties.SetName(Group, GroupName.Text);
        Group.Checked += (_, _) => Apply.Content = "应用到" + groupName;
        Group.Unchecked += (_, _) => Apply.Content = "应用到本片";
        Group.IsChecked = group;
        foreach (var box in new[] { Intro, Credits })
        {
            box.ToolTip = FormatTip.Text;
            box.GotKeyboardFocus += (_, _) => box.SelectAll();
            box.TextChanged += (_, _) => { Note.Foreground = (Brush)FindResource("Quiet"); Note.Text = _hint; };
            box.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                if (!e.IsRepeat && Apply.IsEnabled) Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
        }
    }

    internal static string Display(double seconds) =>
        seconds <= 0 ? "0" : PlayerView.PreciseClock(seconds).TrimEnd('0').TrimEnd('.');

    internal void AdaptHeight(double height)
    {
        bool compact = height is > 0 and < 310;
        bool pair = compact && GroupRow.Visibility == Visibility.Visible;
        FormatTip.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        Flags.Columns = pair ? 2 : 1;
        Intro.Height = Credits.Height = compact ? 32 : 35;
        Note.Margin = new Thickness(0, compact ? 3 : 8, 0, 0);
        GroupRow.Margin = pair ? new Thickness(1, 1, 12, 7) : new Thickness(1, 5, 3, 5);
        GroupName.Text = pair ? _groupName : "沿用到" + _groupName;
        AutoRow.Margin = pair ? new Thickness(6, 1, 3, 7) : new Thickness(1, 5, 3, 7);
        AutoText.Text = pair ? "3 秒后跳过" : "自定片段倒计时 3 秒后跳过";
    }

    internal void Warn(string message)
    {
        Note.Foreground = (Brush)FindResource("Gold");
        Note.Text = message;
        Note.BringIntoView();
    }
}

internal partial class PlayerView
{
    private sealed record SkipScope(bool Shared, string Id, string? Version);
    private sealed record SkipRule(SkipScope Scope, SkipLengths Values);
    private SkipRule? _skipRule;
    private Segment[] _sourceSegments = [];
    internal SkipEditor? SkipPanel { get; private set; }
    internal IReadOnlyList<Segment> MarkedSegments => _segments;

    private SkipScope? SkipFor(bool shared)
    {
        if (IsLocal) return new SkipScope(shared, shared ? "queue" : _file!, null);
        if (_target == null) return null;
        if (!shared) return new SkipScope(false, _target.ItemId, _target.SourceId);
        if (PlayingPage is not { View: { Shelf: Shelf.Episodes, Id: { Length: > 0 } show, Season: { Length: > 0 } season } } page ||
            page.IndexOf(_target.Item.Id) < 0 || _target.Item.Type != "Episode" ||
            _target.Item.SeriesId is { Length: > 0 } sid && sid != show ||
            _target.Item.SeasonId is { Length: > 0 } seasonId && seasonId != season) return null;
        return new SkipScope(true, show, season);
    }

    private void RefreshSegments(double duration)
    {
        if (_skipRule is { } rule && rule.Scope != SkipFor(rule.Scope.Shared)) _skipRule = null;
        _segments = _skipRule != null && Room == null && !_openingRoom
            ? _skipRule.Values.Combine(_sourceSegments, duration) : _sourceSegments;
        bool empty = _chapters.Count == 0 && _segments.Length == 0;
        Chapters.Content = empty ? "书签" : "章节";
        Chapters.ToolTip = empty ? "时间书签（Ctrl+Shift+B）" : "选择章节或查看书签";
        if (Chapters.Visibility != Visibility.Visible)
        {
            Chapters.Visibility = Visibility.Visible;
            AdaptPlayer();
        }
    }

    internal void OpenSkipEditor()
    {
        if (Room != null || _openingRoom) { ShowAction("一起看时仅使用媒体库标记"); return; }
        if (!CanEditTime || ControlsLocked) { ShowAction("当前片源暂不能设置片头片尾"); return; }
        ShowOptions(KeysTab);
        if (SkipPanel is not { } form) return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (form != SkipPanel || !form.IsVisible || _stopping || _switching) return;
            OptionScroll.ScrollToVerticalOffset(form.TranslatePoint(new Point(), OptionRows).Y + 3);
        }, DispatcherPriority.Loaded);
    }

    private void CustomSkipOptions()
    {
        if (Room != null || _openingRoom || Engine is not { } engine || !Timeline.IsEnabled) return;
        string? groupName = SkipFor(true) == null ? null : IsLocal ? "本次队列" : "本季";
        string hint = "仅本次播放有效。按 K 跳过，Ctrl+Z 撤销。";
        if (_sourceSegments.Length > 0) hint = "优先使用媒体库已有标记。只补充缺少的片段。";
        if (_skipRule != null && !_skipRule.Values.Fits(Timeline.Maximum))
            hint = "本片较短，已停用上次设置的时长。";
        var form = SkipPanel = new SkipEditor(_skipRule?.Values, _skipRule?.Scope.Shared == true, groupName, hint);
        form.AdaptHeight(OptionScroll.ActualHeight);
        OptionRows.Children.Add(form);
        bool Active() => form == SkipPanel && _selectedTab == KeysTab && form.IsVisible && engine == Engine &&
            CanEditTime && !ControlsLocked && Room == null && !_openingRoom;
        void Fill(bool intro)
        {
            if (!Active()) return;
            if (_seekPending || _seeks.Waiting || engine.Get("seeking") == "yes")
            {
                form.Warn("请等定位完成后再取当前时间。");
                return;
            }
            double time = PlaybackPosition;
            if (intro) form.Intro.Text = SkipEditor.Display(time);
            else form.Credits.Text = SkipEditor.Display(Timeline.Maximum - time);
        }
        form.FromStart.Click += (_, _) => Fill(true);
        form.ToEnd.Click += (_, _) => Fill(false);
        form.Remove.Click += (_, _) =>
        {
            if (!Active()) return;
            ApplySkipRule(null);
        };
        form.Apply.Click += (_, _) =>
        {
            if (!Active() || SkipFor(form.Group.IsChecked == true) is not { } scope) return;
            double duration = Timeline.Maximum;
            if (ParseTime(form.Intro.Text, duration) is not double a ||
                ParseTime(form.Credits.Text, duration) is not double b)
            {
                form.Warn("请输入短于本片的时长，例如 90 或 1:30。");
                return;
            }
            if (a == 0 && b == 0) { ApplySkipRule(null); return; }
            if (a is > 0 and < 1 || b is > 0 and < 2)
            {
                form.Warn("片头至少 1 秒，片尾至少 2 秒。不设置请填 0。");
                return;
            }
            var values = new SkipLengths(a, b, form.Automatic.IsChecked == true);
            if (!values.Fits(duration))
            {
                form.Warn("片头和片尾合计不能超过片长的一半，请缩短时长。");
                return;
            }
            ApplySkipRule(new SkipRule(scope, values));
        };
    }

    private void ApplySkipRule(SkipRule? rule)
    {
        _skipRule = rule;
        _skipTimer.ClearCountdown();
        _active = null;
        Skip.Visibility = Visibility.Collapsed;
        RefreshSegments(Timeline.Maximum);
        AdaptPlayer();
        HideSidePanel(this, new RoutedEventArgs());
        UpdateMarker(PlaybackPosition, Timeline.Maximum, _pauseTarget ?? Engine?.Get("pause") == "yes");
        Focus();
        ShowAction(rule == null ? "已清除自定片头片尾" :
            !_segments.Any(s => s.Personal) ? "本片优先使用媒体库标记" :
            rule.Scope.Shared ? IsLocal ? "已应用到本次队列" : "已应用到本季" : "已应用到本片");
    }
}
