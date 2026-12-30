using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Lumora.Windows.Server;

namespace Lumora.Windows;

public partial class MainWindow
{
    private static readonly (string Value, string Title)[] VideoRanges =
    [
        ("DolbyVision", "杜比视界"), ("Hdr10", "HDR10"), ("Hdr10Plus", "HDR10+"), ("HyperLogGamma", "HLG")
    ];
    private Button? _filterGroup;
    private int _filterRevision;
    private (Shelf Type, string? Id, string? Term, SearchKind Kind)? _filterScope;

    private void ToggleFilters(object sender, RoutedEventArgs e)
    {
        if (FilterPanel.IsVisible)
        {
            FilterPanel.Visibility = Visibility.Collapsed;
            _filterRevision++;
        }
        else
        {
            FilterPanel.Visibility = Visibility.Visible;
            LoadChoices(_filterGroup ?? GenreOptions);
        }
        UpdateFilterTitle();
    }

    private void UpdateFilterTitle()
    {
        int count = (_view.Genre == null ? 0 : 1) + (_view.Year == null ? 0 : 1) + (_view.Range == null ? 0 : 1);
        FilterTitle.Text = count == 0 ? "筛选" : $"筛选 · {count}";
        ShowFilters.Foreground = count > 0 || FilterPanel.Visibility == Visibility.Visible ?
            (Brush)FindResource("Accent") : Brushes.White;
        ResetFilters.IsEnabled = _view.Filtered;
    }

    private void UpdateFilters()
    {
        var scope = (_view.Shelf, _view.Id, _view.Term, _view.SearchType);
        if (_filterScope != scope || !_view.CanFilter)
        {
            _filterRevision++;
            _filterScope = scope;
            _filterGroup = null;
            Filters.Children.Clear();
            FilterPanel.Visibility = Visibility.Collapsed;
        }
        RangeOptions.Visibility = _view.ItemTypes == "Series" ? Visibility.Collapsed : Visibility.Visible;
        GenreOptions.Content = _view.Genre ?? "全部题材";
        YearOptions.Content = _view.Year?.ToString() ?? "全部年份";
        RangeOptions.Content = VideoRanges.FirstOrDefault(r => r.Value == _view.Range).Title ?? "动态范围";
        UpdateFilterTitle();
        if (FilterPanel.Visibility == Visibility.Visible && _filterGroup != null)
        {
            if (Filters.Children.OfType<Button>().Any()) HighlightChoices(_filterGroup);
            else LoadChoices(_filterGroup);
        }
    }

    private async void ClearFilters(object sender, RoutedEventArgs e) =>
        await NavigateAsync(_view with { Genre = null, Year = null, Range = null, Played = null, Offset = 0 }, false);

    private void ShowFilterOptions(object sender, RoutedEventArgs e) => LoadChoices((Button)sender);

    private string? Choice(Button group) =>
        group == GenreOptions ? _view.Genre : group == YearOptions ? _view.Year?.ToString() : _view.Range;

    private void HighlightChoices(Button group)
    {
        foreach (var tab in new[] { GenreOptions, YearOptions, RangeOptions })
        {
            tab.Background = tab == group ? (Brush)FindResource("Selected") : Brushes.Transparent;
            tab.Foreground = tab == group || Choice(tab) != null ? (Brush)FindResource("Accent") : Brushes.LightGray;
        }
        var current = Choice(group);
        foreach (var button in Filters.Children.OfType<Button>())
        {
            bool active = Equals(button.Tag, current);
            button.Foreground = (Brush)FindResource(active ? "Accent" : "Quiet");
            button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private async void LoadChoices(Button group, int offset = 0)
    {
        if (_page == null || Client is not { } client) return;
        int revision = ++_filterRevision;
        var ct = _page.Token;
        _filterGroup = group;
        Filters.Children.Clear();
        HighlightChoices(group);
        void Add(string label, string? value, int? jump = null)
        {
            var option = new Button { Tag = jump.HasValue ? jump : value, Padding = new Thickness(12, 6, 12, 6),
                Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 154 },
                Background = Brushes.Transparent, ToolTip = label };
            option.Click += async (_, _) =>
            {
                if (revision != _filterRevision || group != _filterGroup || _page == null) return;
                if (jump.HasValue) { LoadChoices(group, jump.Value); return; }
                if (Choice(group) == value) return;
                var next = group == GenreOptions ? _view with { Genre = value } :
                    group == YearOptions ? _view with { Year = int.TryParse(value, out int y) ? y : null } :
                    _view with { Range = value };
                await NavigateAsync(next with { Offset = 0 }, false);
            };
            Filters.Children.Add(option);
        }
        if (group == RangeOptions)
        {
            Add("全部", null);
            foreach (var pair in VideoRanges) Add(pair.Title, pair.Value);
        }
        else
        {
            var status = new TextBlock { Text = "读取媒体库…", Margin = new Thickness(12, 6, 0, 6),
                Foreground = (Brush)FindResource("Quiet") };
            Filters.Children.Add(status);
            bool years = group == YearOptions;
            try
            {
                var page = await client.FilterOptionsAsync(_view, years, offset, ct);
                if (ct.IsCancellationRequested || revision != _filterRevision) return;
                Filters.Children.Clear();
                Add("全部", null);
                if (offset > 0) Add("‹ 上一页", null, Math.Max(0, offset - 48));
                foreach (var row in page.Items.Take(48))
                {
                    var name = row.Name?.Trim();
                    if (string.IsNullOrWhiteSpace(name) || name.Length > 120 ||
                        name.IndexOfAny([',', '|']) >= 0 || (years && !int.TryParse(name, out _))) continue;
                    Add(name, name);
                }
                if (page.Items.Length > 0 && offset + page.Items.Length < page.TotalRecordCount)
                    Add("下一页 ›", null, offset + page.Items.Length);
                if (page.Items.Length == 0)
                {
                    status.Text = "当前范围未提供分类信息";
                    Filters.Children.Add(status);
                }
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested || revision != _filterRevision) return;
                status.Text = LibraryClient.Error(ex);
                Add("重试", null, offset);
            }
        }
        HighlightChoices(group);
    }
}
