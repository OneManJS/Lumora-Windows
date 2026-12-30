using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

namespace Lumora.Windows;

internal partial class DetailPane
{
    private readonly List<(Button Choice, Func<bool> Active)> _choices = [];

    // 只展示本次详情已给出的数据。展开不读取媒体文件，也不向其他版本发起播放请求。
    private void ShowSourceChoices()
    {
        ClearSourceChoices();
        if (Item.MediaSources is { Length: > 1 } versions)
        {
            var row = ChoiceLine("版本", "\uE8B2");
            foreach (var source in FirstChoices(versions, SelectedSource, 4))
            {
                string shortName = source.Label;
                if (source.RunTimeTicks is > 0)
                    shortName += "  ·  " + PlayerView.Clock(TimeSpan.FromTicks(source.RunTimeTicks.Value).TotalSeconds);
                AddSourceChoice(row, shortName, source, () => source == SelectedSource, () =>
                {
                    if (source == SelectedSource) return;
                    SelectVersion(source);
                    ToggleSourceInfo(SourceInfo, new RoutedEventArgs());
                    _choices.FirstOrDefault(pair => ReferenceEquals(pair.Choice.Tag, source)).Choice?.Focus();
                });
            }
            if (versions.Length > 4) AddMore(row, "全部版本", () => ChooseVersion(Versions, new RoutedEventArgs()));
        }
        ShowTrackChoices(true);
        ShowTrackChoices(false);
        RefreshSourceChoices();
    }

    private void ClearSourceChoices()
    {
        _choices.Clear();
        SourceChoices.Children.Clear();
    }

    private static IEnumerable<T> FirstChoices<T>(T[] choices, T? selected, int limit) where T : class
    {
        if (selected != null && choices.Length > limit && !choices.Take(limit).Contains(selected))
            return choices.Take(limit - 1).Append(selected);
        return choices.Take(limit);
    }

    private WrapPanel ChoiceLine(string label, string icon)
    {
        var line = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Width = 78,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 7, 0, 0) };
        header.Children.Add(new TextBlock { Text = icon, Style = (Style)FindResource("Glyph"),
            Foreground = (Brush)FindResource("Quiet"), Margin = new Thickness(0, 0, 9, 0) });
        header.Children.Add(new TextBlock { Text = label, Foreground = (Brush)FindResource("Quiet"),
            FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        line.Children.Add(header);
        var row = new WrapPanel();
        line.Children.Add(row);
        SourceChoices.Children.Add(line);
        return row;
    }

    private void ShowTrackChoices(bool audio)
    {
        var tracks = SelectableTracks(audio).ToArray();
        if (tracks.Length == 0) return;
        var row = ChoiceLine(audio ? "音轨" : "字幕", audio ? "\uE767" : "\uE7F0");
        MediaTrack? Selected() => audio ? SelectedAudio : SelectedSubtitle;
        AddSourceChoice(row, "自动", audio ? "audio-auto" : "subtitle-auto",
            () => Selected() == null && (audio || !SubtitlesOff), () => SelectTrack(audio, null));
        if (!audio) AddSourceChoice(row, "关闭", "subtitle-off", () => SubtitlesOff, () => SelectTrack(false, null, true));
        foreach (var track in FirstChoices(tracks, Selected(), 4))
        {
            string title = TrackCaption(track, audio);
            if (tracks.Take(5).Any(other => !ReferenceEquals(other, track) && TrackCaption(other, audio) == title))
                title += $"  ·  {track.Index}";
            var button = AddSourceChoice(row, title, track, () => Selected() == track, () => SelectTrack(audio, track));
            button.ToolTip = TrackName(track);
        }
        if (tracks.Length > 4)
            AddMore(row, audio ? "全部音轨" : "全部字幕", () => ChooseTrack(audio ? Audio : Subtitles, new RoutedEventArgs()));
    }

    private IEnumerable<MediaTrack> SelectableTracks(bool audio) => _tracks.Where(t => t.Index >= 0 &&
        (audio ? t.Type == "Audio" && !t.IsExternal : t.Type == "Subtitle"));

    private static string TrackCaption(MediaTrack track, bool audio)
    {
        var language = LanguagePreference.Normalize(track.Language, track.Title ?? track.DisplayTitle);
        var name = language != null ? LanguagePreference.Label(language) : track.DisplayTitle?.Trim();
        if (string.IsNullOrWhiteSpace(name)) name = $"{(audio ? "音轨" : "字幕")} {track.Index}";
        var codec = audio ? SignalLabels.Audio(track.Codec, track.AudioHint) : track.Codec?.ToLowerInvariant() switch
        {
            "subrip" => "SRT", "hdmv_pgs_subtitle" => "PGS", "dvd_subtitle" => "VobSub",
            "webvtt" => "WebVTT", "mov_text" => "TX3G", _ => track.Codec?.ToUpperInvariant()
        };
        var parts = new List<string> { name };
        void Detail(string? text)
        {
            if (!string.IsNullOrWhiteSpace(text) && !name.Contains(text, StringComparison.OrdinalIgnoreCase)) parts.Add(text);
        }
        if (track.IsCommentary) Detail("解说");
        if (track.IsForced) Detail("强制");
        Detail(codec);
        if (audio && track.Channels > 2) Detail($"{track.Channels} 声道");
        if (track.IsExternal) Detail("外挂");
        return string.Join("  ·  ", parts);
    }

    private void AddMore(Panel row, string label, Action open)
    {
        var button = AddSourceChoice(row, label + "  ›", label, () => false, open);
        button.ToolTip = label;
    }

    private Button AddSourceChoice(Panel row, string title, object tag, Func<bool> active, Action action)
    {
        var source = SelectedSource;
        var button = new Button
        {
            Padding = new Thickness(13, 7, 13, 7), Margin = new Thickness(0, 0, 7, 5),
            FontSize = 13, Tag = tag, ToolTip = title,
            Content = new TextBlock { Text = title, MaxWidth = 224, TextTrimming = TextTrimming.CharacterEllipsis }
        };
        AutomationProperties.SetName(button, title);
        button.Click += (_, _) =>
        {
            if (button.IsVisible && !_requests.IsCancellationRequested && ReferenceEquals(source, SelectedSource) &&
                _choices.Any(pair => pair.Choice == button)) action();
        };
        row.Children.Add(button);
        _choices.Add((button, active));
        return button;
    }

    private void RefreshSourceChoices()
    {
        if (_choices.Count == 0) return;
        foreach (var (choice, active) in _choices)
        {
            bool selected = active();
            choice.Foreground = (Brush)FindResource(selected ? "Accent" : "Ink");
            choice.Background = (Brush)FindResource(selected ? "Selected" : "Raised");
            choice.BorderBrush = selected ? (Brush)FindResource("DrawerOutline") : Brushes.Transparent;
            choice.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            AutomationProperties.SetItemStatus(choice, selected ? "已选中" : "");
        }
    }
}
