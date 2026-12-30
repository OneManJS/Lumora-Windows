using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Lumora.Windows.Server;

namespace Lumora.Windows;

internal sealed record CatalogPreference(CatalogOrder? Key = null, bool Ascending = false, bool? List = null);

// 只存枚举和开关。无搜索词、媒体库标识、服务器地址或账号，不重写登录和播放配置。
internal sealed record BrowsePreferences(SearchKind Search = SearchKind.General, bool List = false,
    CatalogPreference? Movies = null, CatalogPreference? Series = null, CatalogPreference? Libraries = null,
    CatalogPreference? Favorites = null, CatalogPreference? Results = null, bool? DiscoverList = null)
{
    internal static BrowsePreferences Read(string path)
    {
        try
        {
            if (new FileInfo(path) is { Exists: true, Length: <= 8192 } &&
                JsonSerializer.Deserialize<BrowsePreferences>(File.ReadAllText(path)) is { } saved)
                return Enum.IsDefined(saved.Search) ? saved : saved with { Search = SearchKind.General };
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return new();
    }

    internal void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    private CatalogPreference? For(Shelf shelf) => shelf switch
    {
        Shelf.Movies => Movies, Shelf.Series => Series, Shelf.Library => Libraries,
        Shelf.Favorites => Favorites, Shelf.Search => Results, _ => null
    };

    internal View Apply(View view)
    {
        var sort = For(view.Shelf);
        return sort?.Key is { } key && Enum.IsDefined(key)
            ? view with { Order = key, Ascending = sort.Ascending } : view;
    }

    // 老配置的共享布局只作为各频道的初始值。预设榜单可切换布局，但始终保留各自的排序。
    internal bool IsList(View view) => view.CanFilter &&
        ((view.Shelf == Shelf.AllRecent ? DiscoverList : For(view.Shelf)?.List) ?? List);

    internal BrowsePreferences Remember(View view, bool? list = null)
    {
        if (view.Shelf == Shelf.AllRecent) return list == null ? this : this with { DiscoverList = list };
        var prior = For(view.Shelf) ?? new CatalogPreference();
        var choice = list.HasValue ? prior with { List = list } : prior with { Key = view.Order, Ascending = view.Ascending };
        return view.Shelf switch
        {
            Shelf.Movies => this with { Movies = choice }, Shelf.Series => this with { Series = choice },
            Shelf.Library => this with { Libraries = choice }, Shelf.Favorites => this with { Favorites = choice },
            Shelf.Search => this with { Results = choice }, _ => this
        };
    }
}

public partial class MainWindow
{
    private BrowsePreferences _browse = new();
    private string BrowsePath => Path.ChangeExtension(_settingsPath, ".browse.json");
    private ContextMenu? _scopeMenu;
    internal SearchKind CurrentScope => _browse.Search;

    private void ReadBrowserSettings()
    {
        _browse = BrowsePreferences.Read(BrowsePath);
        ShowScope();
    }

    private void StoreBrowserSettings(BrowsePreferences next)
    {
        if (_browse == next) return;
        _browse = next;
        try { next.Write(BrowsePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowNotice("本次已切换，未能保存浏览偏好。");
        }
    }

    private static string LabelFor(SearchKind kind) => kind switch
    {
        SearchKind.Movie => "电影", SearchKind.Series => "剧集", SearchKind.Episode => "单集",
        SearchKind.Video => "视频", _ => "综合"
    };

    private View SearchView(string term)
    {
        var title = CurrentScope == SearchKind.General ? "搜索" : LabelFor(CurrentScope);
        return _browse.Apply(new View(Shelf.Search, $"{title}「{term}」", Term: term, SearchType: CurrentScope));
    }

    private void ShowScope()
    {
        ScopeLabel.Text = LabelFor(CurrentScope);
        var label = CurrentScope == SearchKind.General ? "电影、剧集和视频" : ScopeLabel.Text;
        ScopeButton.ToolTip = $"搜索范围　{label}（Alt + ↓）";
        System.Windows.Automation.AutomationProperties.SetName(ScopeButton, $"搜索范围，当前为{label}");
        InputTip.Text = CurrentScope == SearchKind.General ? "输入片名" :
            CurrentScope == SearchKind.Episode ? "输入单集名" : $"搜索{ScopeLabel.Text}";
    }

    private void ChooseScope(object sender, RoutedEventArgs e)
    {
        if (Client == null) return;
        if (_scopeMenu != null) _scopeMenu.IsOpen = false;
        _scopeMenu = ScopeMenu();
        _scopeMenu.IsOpen = true;
    }

    internal ContextMenu ScopeMenu()
    {
        var client = Client;
        var page = _page;
        var menu = new ContextMenu { PlacementTarget = ScopeButton, Placement = PlacementMode.Bottom };
        foreach (var kind in Enum.GetValues<SearchKind>())
        {
            var choice = new MenuItem
            {
                Header = kind == SearchKind.General ? "综合　电影、剧集和视频" : LabelFor(kind),
                Tag = kind, IsChecked = kind == CurrentScope
            };
            choice.Click += async (_, _) =>
            {
                if (Client == null || Client != client || page != _page || _quitting) return;
                await SetSearchKindAsync(kind);
            };
            menu.Items.Add(choice);
        }
        menu.Closed += (_, _) => { if (_scopeMenu == menu) _scopeMenu = null; };
        return menu;
    }

    internal async Task SetSearchKindAsync(SearchKind kind)
    {
        if (!Enum.IsDefined(kind) || Client == null || _page == null || _quitting) return;
        SearchBox.Focus();
        if (kind == CurrentScope) return;
        CloseHints();
        StoreBrowserSettings(_browse with { Search = kind });
        ShowScope();
        var term = SearchBox.Text.Trim();
        if (term.Length != 0 && SubPage.Content == null && _view.Shelf == Shelf.Search && term == _view.Term)
            await NavigateAsync(SearchView(term));
        else if (term.Length >= 2) RequestHints();
    }
}
