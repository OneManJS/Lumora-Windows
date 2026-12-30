using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Lumora.Windows.Server;

namespace Lumora.Windows.Playback;

/// <summary>队列只使用当前会话已经获得的时长和位置，不扫描其他文件。</summary>
internal sealed class QueueFileCard : Grid
{
    private static readonly Brush Tile = Paint(0x23, 0x27, 0x34);
    private static readonly Brush Active = Paint(0x5A, 0x3D, 0x2A);
    private static readonly Brush Error = Paint(0xFF, 0x9C, 0x8C);
    private static readonly Brush Seen = Paint(0x87, 0xCF, 0xB3);
    private readonly Brush _accent, _quiet;
    private readonly Button _play;
    private readonly bool _compact, _current, _failed, _finished;
    private readonly string _label;
    private readonly TextBlock _state, _clock;
    private readonly Border _track;
    private readonly ScaleTransform _progress = new(0, 1);
    private (long Second, long Duration, string State)? _prior;

    internal QueueTitle Title { get; }
    internal string Status => _state.Text;
    internal string Time => _clock.Text;
    internal double Fraction => _progress.ScaleX;

    private static Brush Paint(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    internal QueueFileCard(Button play, int number, string name, string query, string ext, bool current,
        bool compact, bool failed, bool finished)
    {
        _play = play;
        _compact = compact;
        _current = current;
        _finished = finished;
        _failed = failed;
        _label = $"{number}，{name}，{ext}";
        _accent = (Brush)play.FindResource("Accent");
        _quiet = (Brush)play.FindResource("Quiet");
        var color = failed ? Error : current ? _accent : finished ? Seen : _quiet;
        ColumnDefinitions.Add(new() { Width = new GridLength(compact ? 38 : 57) });
        ColumnDefinitions.Add(new());
        var badge = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        badge.Children.Add(new TextBlock
        {
            Text = $"{number:00}", FontFamily = new FontFamily("Segoe UI"), TextAlignment = TextAlignment.Center,
            FontWeight = FontWeights.SemiBold, FontSize = compact ? 12 : 15, Foreground = color
        });
        if (!compact && ext.Length > 0) badge.Children.Add(new TextBlock
        {
            Text = ext, FontFamily = new FontFamily("Segoe UI"), FontSize = 10, Foreground = color,
            TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center
        });
        Children.Add(new Border
        {
            Child = badge, Height = compact ? 22 : 45, Margin = new Thickness(0, 0, compact ? 7 : 11, 0),
            CornerRadius = new CornerRadius(compact ? 5 : 8), Background = current ? Active : Tile
        });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        SetColumn(text, 1);
        Children.Add(text);
        Title = new QueueTitle(name, query, _accent);
        text.Children.Add(Title);
        _state = new TextBlock { Foreground = color, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        _clock = new TextBlock
        {
            Foreground = current ? _accent : _quiet, FontFamily = new FontFamily("Segoe UI"),
            FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0)
        };
        if (!compact)
        {
            var meta = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
            DockPanel.SetDock(_clock, Dock.Right);
            meta.Children.Add(_clock);
            meta.Children.Add(_state);
            text.Children.Add(meta);
        }
        _track = new Border
        {
            Height = compact ? 2 : 3, CornerRadius = new CornerRadius(2), Background = Active,
            Visibility = Visibility.Collapsed, Margin = new Thickness(0, compact ? 1 : 5, 0, 0),
            Child = new Border { Background = finished && !current ? Seen : _accent,
                CornerRadius = new CornerRadius(2), RenderTransform = _progress }
        };
        text.Children.Add(_track);
    }

    internal void Show(double position, double duration, bool next, string? playing = null)
    {
        string state = _failed ? "打开失败" : _current ? playing ?? "正在打开" :
            _finished ? "已看完" : position >= 1 ? "上次看到" : next ? "下一个播放" : "待播放";
        var stamp = ((long)position, (long)duration, state);
        if (_prior == stamp) return;
        _prior = stamp;
        bool known = duration > 0 && double.IsFinite(duration);
        bool seen = !_failed && (_current || position >= 1 || _finished);
        bool done = _finished && !_current;
        var time = !seen ? "" : done ? known ? PlayerView.Clock(duration) : "" :
            PlayerView.Clock(position) + (known ? $" / {PlayerView.Clock(duration)}" : "");
        _state.Text = state;
        _clock.Text = time;
        _progress.ScaleX = known && seen ? done ? 1 : Math.Clamp(position / duration, 0, 1) : 0;
        _track.Visibility = known && seen ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(_play, $"{_label}，{state} {time}".TrimEnd());
        if (_compact) _play.ToolTip = $"{state}  {time}\n{_play.Tag}";
    }
}

internal partial class PlayerView
{
    private QueueFileCard? _currentCard;
    private readonly Dictionary<LocalEntry, QueueFileCard> _fileCards = [];
    private LocalEntry? _nextEntry;
    private bool _willAdvance;
    private bool WillAdvance => AutoPlay.IsChecked == true && !RepeatCurrent && !_failed && !Looping && !StopAfterItem;

    private void RefreshNextCard()
    {
        if (!EpisodePanel.IsVisible || _typingFile) return;
        _willAdvance = WillAdvance;
        int i = NextFileIndex;
        var next = i < FileCount && _willAdvance ? _files[i] : null;
        if (next == _nextEntry) return;
        if (_nextEntry != null && _fileCards.TryGetValue(_nextEntry, out var prior))
            prior.Show(_nextEntry.Position, _nextEntry.Duration, false);
        _nextEntry = next;
        if (next != null && _fileCards.TryGetValue(next, out var card))
            card.Show(next.Position, next.Duration, true);
    }

    private void RefreshPlayingCard(Sample sample, bool buffering)
    {
        if (!EpisodePanel.IsVisible || _typingFile || _stopping) return;
        if (_willAdvance != WillAdvance) RefreshNextCard();
        _currentCard?.Show(sample.Position, sample.Duration, false, sample.Paused ? "已暂停" :
            buffering ? "正在缓冲" : "正在播放");
    }
}
