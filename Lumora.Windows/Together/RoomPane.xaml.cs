using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QRCoder;

namespace Lumora.Windows.Together;

internal partial class RoomPane : UserControl
{
    internal event Action? CreateRequested;
    internal event Action? LeaveRequested;
    internal event Action? AlignRequested;
    internal event Action? WaitRequested;
    private RoomSession? _session;
    private string _rendered = "";
    private long _hintUntil;
    private string _wait = "";
    private bool? _showMembers;
    private long _confirmUntil;

    public RoomPane()
    {
        InitializeComponent();
        foreach (var glyph in new[] { "👏", "😂", "❤", "😮" })
        {
            var button = new Button { Content = glyph, FontSize = 16, FontFamily = new FontFamily("Segoe UI Emoji"),
                Padding = new Thickness(7, 4, 7, 4), Background = Brushes.Transparent, ToolTip = $"发送 {glyph}" };
            button.Click += (_, _) => Submit(glyph, false);
            Reactions.Children.Add(button);
        }
        SizeChanged += (_, _) =>
        {
            MemberScroll.MaxHeight = ActualHeight < 455 ? 42 : ActualHeight < 545 ? 82 : 123;
            QrFrame.Width = QrFrame.Height = Math.Clamp(ActualHeight - 363, 164, 202);
            ArrangeMembers();
        };
    }

    private void ChangeMembers(object sender, RoutedEventArgs e)
    {
        _showMembers = MemberScroll.Visibility != Visibility.Visible;
        ArrangeMembers();
    }

    private void ArrangeMembers()
    {
        // 小窗先给聊天留出空间。手动展开或收起后，调整窗口大小时沿用本次选择。
        bool show = _showMembers ?? ActualHeight >= 420;
        MemberScroll.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        MemberArrow.Text = show ? "\uE70E" : "\uE70D";
        ToggleMembers.ToolTip = show ? "收起成员列表" : "展开成员列表";
    }

    internal void Bind(RoomSession? session, string? reason = null)
    {
        _session = session;
        _showMembers = null;
        ArrangeMembers();
        _rendered = _wait = "";
        _confirmUntil = 0;
        WaitAll.Content = "等齐开播";
        Hint.Text = "";
        Invitation.Visibility = Hint.Visibility = Latest.Visibility = Visibility.Collapsed;
        Qr.Source = null;
        Code.Text = InviteCode.Text = CopyStatus.Text = "";
        Members.Children.Clear();
        Log.Children.Clear();
        Draft.Clear();
        EmptyLog.Visibility = Visibility.Visible;
        Lobby.Visibility = session == null ? Visibility.Visible : Visibility.Collapsed;
        Inside.Visibility = session == null ? Visibility.Collapsed : Visibility.Visible;
        CreateStatus.Text = reason ?? "";
        Create.IsEnabled = true;
        if (session == null) return;
        RefreshRoom();
        foreach (var entry in session.Messages) Append(entry);
    }

    internal void ShowHint(string text)
    {
        _hintUntil = Environment.TickCount64 + 4800;
        Hint.Text = text;
        Hint.Visibility = Visibility.Visible;
    }

    internal void UpdateClock(string countdown)
    {
        if (_session is not { State: { } state } session) return;
        if (Environment.TickCount64 > _hintUntil) Hint.Visibility = Visibility.Collapsed;
        if (_confirmUntil > 0 && Environment.TickCount64 > _confirmUntil)
        {
            _confirmUntil = 0;
            Leave.Content = "解散";
        }
        Role.Text = session.Reconnecting ? "连接中断，正在重连…" : session.Hosting ? "我是房主" :
            state.Owner == null ? "等待房主重连" : state.Timeline.Playing ? "正在跟随房主" : "房主已暂停";
        Latency.Text = session.Reconnecting ? "" : session.Ping is int ping ? $"服务器 · {ping} ms" : "服务器同步";
        if (_wait != countdown) { _wait = countdown; WaitAll.Content = _wait.Length > 0 ? _wait : "等齐开播"; }
    }

    internal void RefreshRoom()
    {
        if (_session is not { State: { } state } session) return;
        Code.Text = InviteCode.Text = state.Code.Insert(5, " ");
        Count.Text = $"在线  {state.Members.Length} / 8";
        System.Windows.Automation.AutomationProperties.SetName(ToggleMembers, $"成员列表，{Count.Text}");
        if (_confirmUntil == 0) Leave.Content = session.Hosting ? "解散" : "退出";
        Align.Visibility = session.Hosting ? Visibility.Collapsed : Visibility.Visible;
        WaitAll.Visibility = session.Hosting ? Visibility.Visible : Visibility.Collapsed;
        Signal.Fill = session.Active ? (Brush)FindResource("Accent") : Brushes.LightPink;
        Reactions.IsEnabled = Send.IsEnabled = Align.IsEnabled = Invite.IsEnabled = session.Active;
        WaitAll.IsEnabled = session.Active && state.Feedback && state.Members.Length > 1;
        WaitAll.ToolTip = !state.Feedback ? "此服务器未提供成员就绪状态" :
            state.Members.Length < 2 ? "邀请朋友加入后可等齐开播" : "最多等待 60 秒，再次点击可取消";
        UpdateClock(_wait);
        string signature = string.Join('|', state.Members.Select(m =>
            $"{m.Id}/{m.Host}/{session.Statuses.GetValueOrDefault(m.Id)}")) + session.Active;
        if (signature == _rendered) return;
        Members.Children.Clear();
        foreach (var member in state.Members.OrderByDescending(m => m.Host)) AddMember(member, state, session);
        _rendered = signature;
    }

    private void AddMember(RoomMember member, RoomState state, RoomSession session)
    {
        var row = new DockPanel { Height = 41 };
        var avatar = new Border { CornerRadius = new CornerRadius(15), Width = 30, Height = 30, Margin = new Thickness(1, 0, 10, 0),
            Background = (Brush)FindResource(member.Host ? "ActionFill" : "Line"),
            Child = new TextBlock { Text = string.IsNullOrEmpty(member.Name) ? "友" :
                System.Globalization.StringInfo.GetNextTextElement(member.Name).ToUpperInvariant(),
                FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource(member.Host ? "OnAccent" : "Ink"),
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center } };
        row.Children.Add(avatar);
        if (session.Hosting && !member.Host)
        {
            var remove = new Button { Style = (Style)FindResource("IconButton"), FontSize = 13,
                Content = "\uE712", ToolTip = "管理成员", IsEnabled = session.Active, Margin = new Thickness(3, 0, 0, 0) };
            remove.Click += (_, _) =>
            {
                var menu = new ContextMenu { PlacementTarget = remove };
                var item = new MenuItem { Header = $"移出 {member.Name}，本场禁止再加入" };
                item.Click += (_, _) => session.Remove(member.Id);
                menu.Items.Add(item);
                menu.IsOpen = true;
            };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
        }
        string role = member.Host ? "房主" : session.Statuses.GetValueOrDefault(member.Id) switch
        {
            "playing" => "播放中", "ready" => "已就绪", "blocked" => "待播放", "waiting" => "缓冲中",
            "aligning" => "同步中", _ => session.Hosting ? "等待反馈" : "来宾"
        };
        var badge = new Border
        {
            Background = member.Host ? (Brush)FindResource("Selected") : Brushes.Transparent,
            CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 3, 6, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = role, FontSize = 12,
                Foreground = member.Host ? (Brush)FindResource("Accent") : role is "播放中" or "已就绪"
                    ? Brushes.LightGreen : (Brush)FindResource("Quiet") }
        };
        DockPanel.SetDock(badge, Dock.Right);
        row.Children.Add(badge);
        row.Children.Add(new TextBlock { Text = member.Name + (member.Id == state.Me ? "（我）" : ""),
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = member.Name });
        Members.Children.Add(row);
    }

    internal void Append(RoomMessage message)
    {
        EmptyLog.Visibility = Visibility.Collapsed;
        bool own = message.Sender.Id == _session?.State?.Me;
        var block = new StackPanel { Margin = new Thickness(0, 4, 0, 8), MaxWidth = 248,
            HorizontalAlignment = own ? HorizontalAlignment.Right : HorizontalAlignment.Left };
        var name = new TextBlock { Text = (own ? "我" : message.Sender.Name) + (message.Sender.Host ? " · 房主" : ""),
            TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12, Foreground = (Brush)FindResource(own ? "Accent" : "Quiet"),
            Margin = new Thickness(3, 0, 3, 5), HorizontalAlignment = own ? HorizontalAlignment.Right : HorizontalAlignment.Left };
        block.Children.Add(name);
        block.Children.Add(new Border { Background = (Brush)FindResource(own ? "MessageFill" : "Raised"),
            CornerRadius = own ? new CornerRadius(13, 3, 13, 13) : new CornerRadius(3, 13, 13, 13),
            Padding = new Thickness(12, 8, 12, 8),
            Child = new TextBlock { Text = message.Text, LineHeight = 21, TextWrapping = TextWrapping.Wrap } });
        bool atEnd = own || LogScroll.ScrollableHeight - LogScroll.VerticalOffset < 32;
        if (Log.Children.Count >= 80) Log.Children.RemoveAt(0);
        Log.Children.Add(block);
        if (atEnd) LogScroll.ScrollToEnd();
        else Latest.Visibility = Visibility.Visible;
    }

    private void ShowLatest(object sender, RoutedEventArgs e) => LogScroll.ScrollToEnd();

    private void ScrollChat(object sender, ScrollChangedEventArgs e)
    {
        if (LogScroll.ScrollableHeight - LogScroll.VerticalOffset < 32) Latest.Visibility = Visibility.Collapsed;
    }

    private void Submit(string text, bool clear)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (_session?.Chat(text) != true) { ShowHint("请稍候再发送。"); return; }
        if (clear) Draft.Clear();
        Draft.Focus();
    }

    private void SendChat(object sender, RoutedEventArgs e) => Submit(Draft.Text, true);
    private void DraftKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Submit(Draft.Text, true);
    }

    private void EditDraft(object sender, TextChangedEventArgs e) =>
        Placeholder.Visibility = Draft.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void CreateRoom(object sender, RoutedEventArgs e) => CreateRequested?.Invoke();
    private void SyncNow(object sender, RoutedEventArgs e) => AlignRequested?.Invoke();
    private void ToggleWaiting(object sender, RoutedEventArgs e) => WaitRequested?.Invoke();

    private void LeaveRoom(object sender, RoutedEventArgs e)
    {
        if (_session?.Hosting == true && _confirmUntil < Environment.TickCount64)
        {
            _confirmUntil = Environment.TickCount64 + 4200;
            Leave.Content = "确认解散";
            return;
        }
        LeaveRequested?.Invoke();
    }

    private void Copy(object sender, RoutedEventArgs e)
    {
        if (_session?.State == null) return;
        try
        {
            Clipboard.SetText(sender == CopyCode ? _session.State.Code : _session.Invitation);
            CopyStatus.Text = sender == CopyCode ? "房间码已复制" : "邀请链接已复制";
        }
        catch (ExternalException) { CopyStatus.Text = "剪贴板正忙，请稍后重试。"; }
    }

    private void ToggleInvitation(object sender, RoutedEventArgs e)
    {
        if (Invitation.Visibility == Visibility.Visible)
        {
            Invitation.Visibility = Visibility.Collapsed;
            Inside.Visibility = Visibility.Visible;
            Invite.Focus();
            return;
        }
        if (_session?.State == null) return;
        var url = _session.Invitation;
        Inside.Visibility = Visibility.Collapsed;
        Invitation.Visibility = Visibility.Visible;
        Invitation.ScrollToTop();
        Return.Focus();
        CopyStatus.Text = "";
        ShareHint.Text = new Uri(url).IsLoopback ? "本机地址只适用于这台电脑。其他设备可在同一拾光服务器上输入房间码。" :
            "仅分享给信任的人。对方需要能访问同一服务器并有影片观看权限。";
        try
        {
            using var qr = QRCoder.QRCodeGenerator.GenerateQrCode(url, QRCodeGenerator.ECCLevel.M);
            using var png = new PngByteQRCode(qr);
            using var bytes = new MemoryStream(png.GetGraphic(8));
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = bytes;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            Qr.Source = image;
            QrFrame.Visibility = Visibility.Visible;
        }
        catch (Exception)
        {
            QrFrame.Visibility = Visibility.Collapsed;
            CopyStatus.Text = "二维码无法生成，请改用房间码。";
        }
    }
}
