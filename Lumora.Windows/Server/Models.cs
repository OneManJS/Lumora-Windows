namespace Lumora.Windows.Server;

internal sealed record Account(string Id, string Name);
internal sealed record LoginResult(Account User, string AccessToken);
internal sealed record ItemPage(MediaItem[] Items, int? TotalRecordCount);
internal sealed record CatalogOption(string Id, string Name);
internal sealed record OptionPage(CatalogOption[] Items, int TotalRecordCount);
internal sealed record WatchState(long PlaybackPositionTicks, bool IsFavorite, bool Played, int PlayCount = 0);
internal sealed record MediaTrack(int Index, string Type, bool IsExternal, string? DisplayTitle, string? Codec,
    int? Width = null, int? Height = null, int? BitDepth = null, string? VideoRange = null,
    string? ExtendedVideoType = null, int? DvProfile = null, int? DvLevel = null, int? DvBlSignalCompatibilityId = null,
    string? ColorTransfer = null, string? ColorPrimaries = null, string? Profile = null,
    int? Channels = null, string? Language = null, string? ChannelLayout = null, string? Title = null, string? PixelFormat = null,
    bool IsDefault = false, bool IsForced = false, bool IsCommentary = false)
{
    public string AudioHint => string.Join(" ", Title, DisplayTitle, Profile);
}
internal sealed record Chapter(long StartPositionTicks, string? Name, string? MarkerType,
    int? ChapterIndex = null, string? ImageTag = null);
internal sealed record Credit(string? Name, string? Type, string? Role, string? Id = null);
internal sealed record Source(string? Id, string? ItemId, string? Name, string? Container,
    MediaTrack[]? MediaStreams, Chapter[]? Chapters = null, long? Bitrate = null, string? Type = null,
    long? RunTimeTicks = null)
{
    public string Label => string.IsNullOrWhiteSpace(Name) ? Container?.ToUpperInvariant() ?? "原画" : Name;
    internal (string Item, string Source) Identity(string owner)
    {
        var item = string.IsNullOrWhiteSpace(ItemId) ? owner : ItemId;
        return (item, string.IsNullOrWhiteSpace(Id) ? $"mediasource_{item}" : Id);
    }
    internal double ResumeAt(double seconds) => double.IsFinite(seconds) && seconds > 0 &&
        (RunTimeTicks is not > 0 || seconds < TimeSpan.FromTicks(RunTimeTicks.Value).TotalSeconds - 1) ? seconds : 0;
}

internal sealed record MediaItem(string Id, string Name, string Type, string? SeriesName,
    int? ParentIndexNumber, int? IndexNumber, int? ProductionYear, string? Overview,
    long? RunTimeTicks, WatchState? UserData, Source[]? MediaSources, MediaTrack[]? MediaStreams,
    Dictionary<string, string>? ImageTags, string? SeriesId, string[]? BackdropImageTags,
    double? CommunityRating, string[]? Genres, Chapter[]? Chapters, string? SeasonId = null,
    string? OriginalTitle = null, string? OfficialRating = null, Credit[]? People = null, string[]? Taglines = null)
{
    public string? ImageTag => ImageTags?.GetValueOrDefault("Primary");
    // 服务器可按画质、目录或网盘对版本排序，排在最前的未必是继续观看对应的物理条目。
    public Source? DefaultSource
    {
        get
        {
            if (MediaSources is not { Length: > 0 } sources) return null;
            static bool IsDefault(Source s) => string.Equals(s.Type, "Default", StringComparison.OrdinalIgnoreCase);
            return sources.FirstOrDefault(s => s.ItemId == Id && IsDefault(s)) ?? sources.FirstOrDefault(IsDefault)
                ?? sources.FirstOrDefault(s => s.ItemId == Id) ?? sources[0];
        }
    }
    public string Caption => Type switch
    {
        "Episode" => $"{SeriesName}  S{ParentIndexNumber:00} E{IndexNumber:00}",
        "Series" => "剧集",
        "Season" => "季",
        "Movie" => "电影",
        _ => "视频"
    } + (ProductionYear is > 0 ? $"  ·  {ProductionYear}" : "");
    public long ResumeTicks =>
        UserData is { PlaybackPositionTicks: > 0 } state &&
        (RunTimeTicks is not > 0 || state.PlaybackPositionTicks < RunTimeTicks)
        ? state.PlaybackPositionTicks : 0;
    public double Progress => RunTimeTicks is > 0 ? Math.Min(1, (double)ResumeTicks / RunTimeTicks.Value) : 0;
    private string? Duration
    {
        get
        {
            if (Type is "Series" or "Season" || RunTimeTicks is not > 0) return null;
            var time = TimeSpan.FromTicks(RunTimeTicks.Value);
            if (time.TotalMinutes < 1) return $"{Math.Max(1, Math.Round(time.TotalSeconds))} 秒";
            if (time.TotalMinutes < 10 && time.Seconds > 0) return $"{time.Minutes} 分 {time.Seconds} 秒";
            return $"{Math.Round(time.TotalMinutes)} 分钟";
        }
    }
    public string Metadata => string.Join("   ·   ", new[]
    {
        Caption, Genres?.Length > 0 ? string.Join(" / ", Genres.Take(3)) : null,
        Duration, OfficialRating
    }.Where(value => !string.IsNullOrWhiteSpace(value)));
}

internal enum Shelf { Recent, Movies, Series, Resume, Favorites, Search, Library, Seasons, Episodes, AllRecent, Person, Later }
internal enum CatalogOrder { DateCreated, SortName, ProductionYear, CommunityRating }
internal enum SearchKind { General, Movie, Series, Episode, Video }
internal sealed record View(Shelf Shelf, string Title, string? Id = null, string? Season = null,
    string? Term = null, int Offset = 0, CatalogOrder Order = CatalogOrder.DateCreated,
    bool Ascending = false, bool? Played = null, string? Genre = null, int? Year = null, string? Range = null,
    SearchKind SearchType = SearchKind.General)
{
    public bool CanFilter => Shelf is Shelf.Movies or Shelf.Series or Shelf.Library or Shelf.Search or Shelf.Favorites or Shelf.AllRecent;
    public bool Filtered => Played != null || Genre != null || Year != null || Range != null;
    public string ItemTypes => Shelf switch
    {
        Shelf.Movies => "Movie", Shelf.Series => "Series",
        Shelf.Search when SearchType is SearchKind.Movie or SearchKind.Series or SearchKind.Episode or SearchKind.Video =>
            SearchType.ToString(),
        Shelf.Favorites => "Movie,Series,Video,Episode", _ => "Movie,Series,Video"
    };
}

internal sealed record PlaybackTarget(MediaItem Item, Source? Version)
{
    public string ItemId => string.IsNullOrWhiteSpace(Version?.ItemId) ? Item.Id : Version.ItemId;
    public string SourceId => string.IsNullOrWhiteSpace(Version?.Id) ? $"mediasource_{ItemId}" : Version.Id;
    public string SessionId { get; } = Guid.NewGuid().ToString("N");
    public MediaTrack[] Streams => Version?.MediaStreams ?? (ItemId == Item.Id ? Item.MediaStreams ?? [] : []);
    public Chapter[] Chapters => Version?.Chapters is { Length: > 0 } list
        ? list : ItemId == Item.Id ? Item.Chapters ?? [] : [];
    public IEnumerable<MediaTrack> ExternalSubtitles =>
        Streams.Where(t =>
            t.Type == "Subtitle" && t.IsExternal && t.Index >= 0);
}
