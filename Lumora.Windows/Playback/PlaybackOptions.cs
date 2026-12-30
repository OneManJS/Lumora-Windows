using System.Windows;
using System.Windows.Controls;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private readonly List<(double Time, string Name)> _chapters = [];
    private Segment[] _segments = [];

    private void LoadChapters(MpvEngine engine)
    {
        _chapters.Clear();
        _previews.Clear();
        var list = _target?.Chapters ?? [];
        _sourceSegments = Segment.FromChapters(list);
        foreach (var (chapter, index) in list.Select((c, i) => (c, i)).Where(p => p.c.StartPositionTicks >= 0 &&
                     p.c.MarkerType is null or "" or "Chapter" or "None").OrderBy(p => p.c.StartPositionTicks).Take(500))
        {
            double seconds = TimeSpan.FromTicks(chapter.StartPositionTicks).TotalSeconds;
            if (_chapters.Count > 0 && seconds == _chapters[^1].Time) continue;
            _chapters.Add((seconds, chapter.Name ?? ""));
            if (chapter.ImageTag is { Length: > 0 and <= 256 } tag)
                _previews[seconds] = new PreviewSource(chapter.ChapterIndex ?? index, tag, seconds);
        }
        if (_chapters.Count == 0) _chapters.AddRange(engine.Chapters().Take(500));
        RefreshSegments(engine.Number("duration"));
    }

    private void ChooseChapter(object sender, RoutedEventArgs e)
    {
        if (_chapters.Count == 0 && _segments.Length == 0)
        {
            if (MarksPane != null) HideSidePanel(sender, e);
            else ShowMoments();
            return;
        }
        var menu = new ContextMenu();
        AddChoice(menu, "时间书签…　Ctrl+Shift+B", MarksPane != null, ShowMoments);
        AddChoice(menu, "添加书签　Ctrl+B", false, () => AddMoment("", false));
        if (Room == null && !_openingRoom) AddChoice(menu, "自定片头片尾…　Shift+K", _skipRule != null, OpenSkipEditor);
        menu.Items.Add(new Separator());
        int actions = menu.Items.Count;
        foreach (var segment in _segments.Where(s => s.Destination(Timeline.Maximum) != null))
            AddChoice(menu, $"{segment.Range}    {(segment.Personal ? "自定" : "")}{segment.Name}",
                segment == _active, () => Seek(segment.From));
        if (menu.Items.Count > actions && _chapters.Count > 0) menu.Items.Add(new Separator());
        int active = _chapters.FindLastIndex(c => c.Time <= Timeline.Value);
        for (int i = 0; i < _chapters.Count; i++)
        {
            var (time, name) = _chapters[i];
            var label = string.IsNullOrWhiteSpace(name) ? $"第 {i + 1} 章" : name;
            AddChoice(menu, $"{Clock(time)}    {label}", active == i, () => Seek(time));
        }
        if (menu.Items.Count > 0) ShowMenu(sender, menu);
    }

    private void PlaybackOptions(object sender, RoutedEventArgs e)
    {
        if (OptionsPanel.IsVisible) HideSidePanel(sender, e);
        else ShowOptions(PictureTab);
    }
}
