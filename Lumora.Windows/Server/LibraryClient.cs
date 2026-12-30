using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lumora.Windows.Server;

internal sealed class LibraryException(string message, HttpStatusCode? status = null) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
}

internal sealed partial class LibraryClient : IDisposable
{
    public const int PageSize = 30;
    internal static readonly string ClientVersion = typeof(LibraryClient).Assembly.GetName().Version!.ToString(3);
    public static readonly string Agent = $"Lumora-Windows/{ClientVersion}";
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        // FFprobe 的 bits_per_raw_sample 等技术字段可能直接以十进制字符串返回。
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    private readonly HttpClient _http;
    internal HttpClient Direct { get; }
    // 给一次换链和重新取首字节保留时间，短于播放器访问本机代理的 25 秒超时。
    internal TimeSpan DirectWait { get; init; } = TimeSpan.FromSeconds(8);
    // 直放视频长时间未收到正文时，给一次有鉴权的范围续读预留时间。
    internal TimeSpan StreamWait { get; init; } = TimeSpan.FromSeconds(9);
    internal PosterDiskCache Images { get; }
    internal VideoCache Videos { get; } = new();
    internal PlaybackPositions Positions { get; } = new();
    internal RecentSources Recent { get; } = new();
    public Uri Address => _http.BaseAddress!;
    public Account User { get; private set; } = null!;
    private string UserPath => $"Users/{Id(User.Id)}";

    public static Uri ParseAddress(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) throw new LibraryException("请输入服务器地址。");
        if (!Uri.TryCreate(input.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.Host.Length == 0 ||
            uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "")
            throw new LibraryException("请填写完整的 HTTP 或 HTTPS 服务器地址，可包含部署子路径。");
        return new Uri(uri.AbsoluteUri.TrimEnd('/') + "/");
    }

    public LibraryClient(Uri address, string deviceId, HttpMessageHandler? handler = null, string? imageCacheRoot = null,
        HttpMessageHandler? directHandler = null)
    {
        Images = new PosterDiskCache(this, imageCacheRoot);
        // 网盘、CDN 与拾光凭据完全分离，每一跳都显式检查，不复用 Cookie 或授权头。
        Direct = new HttpClient(directHandler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        }) { Timeout = TimeSpan.FromSeconds(25) };
        Direct.DefaultRequestHeaders.UserAgent.ParseAdd(Agent);
        _http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        })
        {
            BaseAddress = address, Timeout = TimeSpan.FromSeconds(25),
            MaxResponseContentBufferSize = 12 * 1024 * 1024
        };
        var headers = _http.DefaultRequestHeaders;
        headers.UserAgent.ParseAdd(Agent);
        headers.Add("X-Emby-Device-Id", deviceId);
        headers.Add("X-Emby-Device-Name", "Windows PC");
        headers.Add("X-Emby-Client", "Lumora Windows");
        headers.Add("X-Emby-Client-Version", ClientVersion);
    }

    public async Task LoginAsync(string username, string password, CancellationToken ct)
    {
        var login = await ReadAsync<LoginResult>(HttpMethod.Post, "Users/AuthenticateByName", ct,
            new { Username = username.Trim(), Pw = password });
        AcceptLogin(login);
    }

    internal async Task AuthorizeAsync(string code, CancellationToken ct)
    {
        try
        {
            AcceptLogin(await ReadAsync<LoginResult>(HttpMethod.Post, "api/v1/windows/exchange", ct, new { code }));
        }
        catch (LibraryException ex) when (ex.Status is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
        {
            throw new LibraryException("授权已失效或已使用，请在拾光网页重新授权。");
        }
    }

    private void AcceptLogin(LoginResult login)
    {
        if (login.User == null || string.IsNullOrEmpty(login.User.Id) || string.IsNullOrWhiteSpace(login.AccessToken))
            throw new LibraryException("服务器未返回有效的用户或登录凭据。");
        _http.DefaultRequestHeaders.Add("X-Emby-Token", login.AccessToken);
        User = login.User;
        Videos.Clear();
        Images.Bind(User.Id);
    }

    public Task LogoutAsync(CancellationToken ct) => WriteAsync(HttpMethod.Post, "Sessions/Logout", null, ct);

    // 不把账号令牌放入 WebSocket 地址或邀请链接。复用 HTTP 的同源、禁重定向配置。
    internal Task ConnectRoomAsync(ClientWebSocket socket, CancellationToken ct)
    {
        var endpoint = new UriBuilder(new Uri(Address, "socket"))
        {
            Scheme = Address.Scheme == "https" ? "wss" : "ws", Port = Address.Port
        };
        foreach (var name in new[] { "X-Emby-Token", "X-Emby-Device-Id", "X-Emby-Client", "X-Emby-Client-Version" })
            socket.Options.SetRequestHeader(name, _http.DefaultRequestHeaders.GetValues(name).Single());
        return socket.ConnectAsync(endpoint.Uri, _http, ct);
    }

    // Windows 当前用户、部署路径和设备标识共同绑定登录凭据。配置改指其他地址后无法恢复。
    private byte[] Entropy => Encoding.UTF8.GetBytes(Address.AbsoluteUri + "|" +
        _http.DefaultRequestHeaders.GetValues("X-Emby-Device-Id").Single());

    public string ProtectLogin()
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            new LoginResult(User, _http.DefaultRequestHeaders.GetValues("X-Emby-Token").Single()));
        try { return Convert.ToBase64String(ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public async Task RestoreAsync(string data, CancellationToken ct)
    {
        var bytes = ProtectedData.Unprotect(Convert.FromBase64String(data), Entropy, DataProtectionScope.CurrentUser);
        LoginResult? login;
        try { login = JsonSerializer.Deserialize<LoginResult>(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        if (login?.User == null || string.IsNullOrEmpty(login.AccessToken)) throw new LibraryException("请重新登录。");
        _http.DefaultRequestHeaders.Add("X-Emby-Token", login.AccessToken);
        User = await ReadAsync<Account>(HttpMethod.Get, $"Users/{Id(login.User.Id)}", ct);
        if (User.Id != login.User.Id) throw new LibraryException("用户信息有变，请重新登录。");
        Videos.Clear();
        Images.Bind(User.Id);
    }

    public Task<ItemPage> ViewsAsync(CancellationToken ct) =>
        ReadAsync<ItemPage>(HttpMethod.Get, $"{UserPath}/Views?ExcludeOnlineLibraries=true", ct);

    internal async Task<ItemPage> LaterItemsAsync(string[] ids, CancellationToken ct)
    {
        if (!LaterList.Valid(ids)) throw new LibraryException("稍后看条目无效，请重新添加。");
        if (ids.Length == 0) return new ItemPage([], 0);
        // 只读一页。服务端可重排或略去已无权限的条目，不能用返回位置代替身份。
        long since = System.Diagnostics.Stopwatch.GetTimestamp();
        var page = await ReadAsync<ItemPage>(HttpMethod.Get,
            $"{UserPath}/Items?Ids={string.Join(',', ids)}&StartIndex=0&Limit={ids.Length}&EnableTotalRecordCount=false" +
            "&Recursive=true&IncludeItemTypes=Movie,Video,Episode&Fields=ProductionYear,Genres", ct);
        var visible = new Dictionary<string, MediaItem>(StringComparer.Ordinal);
        foreach (var item in page.Items.Take(LaterList.Limit))
            if (LaterList.Supports(item)) visible.TryAdd(item.Id, item);
        var items = ids.Where(visible.ContainsKey).Select(id => Positions.Merge(visible[id], since)).ToArray();
        return new ItemPage(items, items.Length);
    }

    public async Task<ItemPage> BrowseAsync(View view, CancellationToken ct, int limit = PageSize + 1)
    {
        // 多取一项判断下一页，普通列表无需为页码触发全量计数。
        var page = $"StartIndex={view.Offset}&Limit={Math.Clamp(limit, 1, PageSize + 1)}";
        const string fields = "ProductionYear,CommunityRating,DateCreated,Overview,Genres";
        var path = view.Shelf switch
        {
            Shelf.Resume => $"{UserPath}/Items/Resume?{page}&MediaTypes=Video&Recursive=true&Fields={fields}",
            Shelf.Seasons => $"Shows/{Id(view.Id)}/Seasons?UserId={Id(User.Id)}&{page}&Fields=ChildCount",
            Shelf.Episodes => $"Shows/{Id(view.Id)}/Episodes?UserId={Id(User.Id)}&SeasonId={Id(view.Season)}&{page}&Fields=Overview",
            _ => $"{UserPath}/Items?{page}&Recursive=true&IncludeItemTypes={view.ItemTypes}" +
                $"&SortBy={view.Order}&SortOrder={(view.Ascending ? "Ascending" : "Descending")}" +
                $"&Fields={fields}&EnableTotalRecordCount=false" +
                (view.Played.HasValue ? $"&IsPlayed={(view.Played.Value ? "true" : "false")}" : "") +
                (view.Genre != null ? $"&Genres={Uri.EscapeDataString(view.Genre)}" : "") +
                (view.Year.HasValue ? $"&Years={view.Year}" : "") +
                (view.Range != null ? $"&ExtendedVideoTypes={Uri.EscapeDataString(view.Range)}" : "") +
                (view.Shelf switch
                {
                    Shelf.Search => $"&SearchTerm={Uri.EscapeDataString(view.Term!)}",
                    Shelf.Favorites => "&IsFavorite=true",
                    Shelf.Library => $"&ParentId={Id(view.Id)}",
                    Shelf.Person => $"&PersonIds={Id(view.Id)}",
                    _ => ""
                })
        };
        var since = System.Diagnostics.Stopwatch.GetTimestamp();
        var result = await ReadAsync<ItemPage>(HttpMethod.Get, path, ct).ConfigureAwait(false);
        for (int i = 0; i < result.Items.Length; i++)
            result.Items[i] = Positions.Merge(result.Items[i], since);
        return result;
    }

    // 仅在用户主动播放整部剧时查询续播、下一集或开篇，列表加载不逐部查询。
    public async Task<MediaItem> PickEpisodeAsync(MediaItem series, CancellationToken ct)
    {
        if (series.Type != "Series") throw new LibraryException("请选择剧集。");
        if (Positions.PendingEpisode(series.Id) is { } pending) return pending;
        var id = Id(series.Id);
        var user = Id(User.Id);
        bool InSeries(MediaItem item) => item.Type == "Episode" &&
            string.Equals(item.SeriesId, series.Id, StringComparison.OrdinalIgnoreCase);
        const string one = "StartIndex=0&Limit=1&EnableTotalRecordCount=false";
        foreach (var path in new[]
        {
            $"{UserPath}/Items/Resume?ParentId={id}&IncludeItemTypes=Episode&IncludeNextUp=false&{one}",
            $"Shows/NextUp?SeriesId={id}&UserId={user}&{one}"
        })
        {
            try
            {
                var page = await ReadAsync<ItemPage>(HttpMethod.Get, path, ct);
                if (page.Items.FirstOrDefault(InSeries) is { } item) return item;
            }
            catch (LibraryException ex) when (ex.Status is HttpStatusCode.NotFound or HttpStatusCode.NotImplemented)
            {
                // 兼容没有续播分区的服务，正片列表仍按账号权限读取。
            }
        }
        var opening = await ReadAsync<ItemPage>(HttpMethod.Get,
            $"Shows/{id}/Episodes?UserId={user}&StartIndex=0&Limit={PageSize}&EnableTotalRecordCount=false", ct);
        var rows = opening.Items.Where(InSeries).ToArray();
        return rows.FirstOrDefault(i => i.ParentIndexNumber is > 0 && i.UserData?.Played != true) ??
            rows.FirstOrDefault(i => i.ParentIndexNumber is > 0) ?? rows.FirstOrDefault() ??
            throw new LibraryException("未找到可直接播放的单集，请在剧集详情中选集。");
    }

    public Task<OptionPage> FilterOptionsAsync(View view, bool year, int offset, CancellationToken ct)
    {
        var path = $"{(year ? "Years" : "Genres")}?UserId={Id(User.Id)}&Recursive=true" +
            $"&IncludeItemTypes={view.ItemTypes}&StartIndex={Math.Max(0, offset)}&Limit=48";
        if (view.Shelf == Shelf.Library) path += $"&ParentId={Id(view.Id)}";
        return ReadAsync<OptionPage>(HttpMethod.Get, path, ct);
    }

    internal Task<MediaItem> PlaybackDetailsAsync(string itemId, CancellationToken ct, bool fresh = false) =>
        Recent.ReadAsync(this, itemId, ct, fresh);

    public Task<MediaItem> DetailsAsync(string itemId, CancellationToken ct) =>
        ReadAsync<MediaItem>(HttpMethod.Get,
            $"{UserPath}/Items/{Id(itemId)}?Fields=Overview,Genres,CommunityRating,ProductionYear,MediaSources,MediaStreams,Chapters,OriginalTitle,People,Taglines,OfficialRating", ct);

    public Task<ItemPage> SimilarAsync(string itemId, CancellationToken ct) =>
        ReadAsync<ItemPage>(HttpMethod.Get,
            $"Items/{Id(itemId)}/Similar?UserId={Id(User.Id)}&Limit=6&Fields=ProductionYear,CommunityRating", ct);

    public async Task FavoriteAsync(string itemId, bool favorite, CancellationToken ct)
    {
        await WriteAsync(favorite ? HttpMethod.Post : HttpMethod.Delete,
            $"{UserPath}/FavoriteItems/{Id(itemId)}", null, ct).ConfigureAwait(false);
        Recent.Clear();
    }

    public Task SetResumeHiddenAsync(string itemId, bool hidden, CancellationToken ct) =>
        WriteAsync(HttpMethod.Post, $"{UserPath}/Items/{Id(itemId)}/HideFromResume?Hide={(hidden ? "true" : "false")}", null, ct);

    internal async Task<byte[]> ChapterAsync(string itemId, int index, string tag, CancellationToken ct)
    {
        if (index < 0 || tag.Length is 0 or > 256) throw new LibraryException("章节图片标识无效。");
        string prefix = Address.AbsolutePath.EndsWith("/emby/", StringComparison.OrdinalIgnoreCase) ? "" : "emby/";
        var path = $"{prefix}Items/{Id(itemId)}/Images/Chapter/{index}?MaxWidth=320&MaxHeight=180&tag={Uri.EscapeDataString(tag)}";
        using var response = await _http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(1024 * 1024, ct).ConfigureAwait(false);
        return await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    internal async Task<PosterData> PosterAsync(MediaItem item, CancellationToken ct, ArtworkKind format, PosterData? cached)
    {
        string prefix = Address.AbsolutePath.EndsWith("/emby/", StringComparison.OrdinalIgnoreCase) ? "" : "emby/";
        var (kind, tag) = format == ArtworkKind.Backdrop
            ? ("Backdrop/0", item.BackdropImageTags?.FirstOrDefault()) : ("Primary", item.ImageTag);
        int width = PosterData.Width(format);
        var path = $"{prefix}Items/{Id(item.Id)}/Images/{kind}?MaxWidth={width}";
        if (!string.IsNullOrEmpty(tag)) path += $"&tag={Uri.EscapeDataString(tag)}";
        var uri = new Uri(Address, path);
        bool noStore = false;
        for (int hop = 0; hop < 4; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (cached?.ETag is { } validator)
                request.Headers.IfNoneMatch.Add(System.Net.Http.Headers.EntityTagHeaderValue.Parse(validator));
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            noStore |= response.Headers.CacheControl?.NoStore == true || response.Headers.Vary.Contains("*");
            if (response.StatusCode == HttpStatusCode.Found && response.Headers.Location != null)
            {
                uri = new Uri(uri, response.Headers.Location);
                if (!Address.IsBaseOf(uri) || uri.UserInfo != "") break;
                continue;
            }
            if (response.StatusCode == HttpStatusCode.NotModified && cached?.ETag != null)
                return PosterData.From(response, cached.Bytes, noStore, cached);
            response.EnsureSuccessStatusCode();
            if (response.StatusCode != HttpStatusCode.OK) throw new LibraryException("海报内容不完整。");
            return PosterData.From(response, await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false), noStore);
        }
        throw new LibraryException("海报跳转地址无效。");
    }

    public async Task<HttpResponseMessage> StreamAsync(PlaybackTarget target, HttpMethod method,
        string? range, int? subtitle, CancellationToken ct, string? attempt = null, string? refreshOf = null)
    {
        var suffix = subtitle is int index ? $"Subtitles/{index}.vtt" : "stream";
        var path = $"Videos/{Id(target.ItemId)}/{suffix}?MediaSourceId={Id(target.SourceId)}" +
            $"&PlaySessionId={target.SessionId}&UserId={Id(User.Id)}";
        if (attempt != null) path += "&PlaybackAttemptId=" + Id(attempt);
        if (refreshOf != null) path += "&RefreshOf=" + Id(refreshOf);
        using var request = new HttpRequestMessage(method, path);
        request.Headers.AcceptEncoding.ParseAdd("identity");
        if (!string.IsNullOrEmpty(range)) request.Headers.Range = System.Net.Http.Headers.RangeHeaderValue.Parse(range);
        return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
    }

    private sealed record AttemptFailure([property: JsonPropertyName("reason_code")] string? Reason);

    internal async Task<string> CloudHintAsync(string attempt, CancellationToken ct)
    {
        // 只读取本人这次失败的原因码，不对媒体流发探测请求，也不展示网盘返回的地址或异常。
        const string fallback = "拾光暂时无法获取网盘播放地址，请稍后重试。";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(800));
        try
        {
            var info = await ReadAsync<AttemptFailure>(HttpMethod.Get, "Playback/Failure?PlaybackAttemptId=" +
                Id(attempt), timeout.Token);
            return info.Reason switch
            {
                "user_account_required" => "请先在拾光网页绑定或重新登录你的网盘账号，再返回重试。",
                "auth_expired" or "account_invalid" or "no_account" => "网盘账号不可用，请检查登录状态或联系管理员。",
                "file_not_found" => "网盘文件可能已移动或删除，请返回详情选择其他版本。",
                "file_blocked" => "网盘限制了此文件的播放，请选择其他版本。",
                "rate_limited" => "网盘请求过于频繁，请稍后重试。",
                "timeout" => "获取网盘地址超时，请稍后重试。",
                "storage_full" => "网盘空间不足，请清理转存缓存后重试。",
                "guangya_daily_city_limit" => "光鸭云盘今日播放城市数已达上限，请明天再试。",
                "guangya_ip_city_unknown" => "无法确认当前网络所在城市，请检查网络后重试。",
                "unresolved_strm" => "此版本未匹配网盘转发规则，请联系管理员。",
                "instant_upload_failed" or "instant_upload_miss" or "instant_upload_info_missing" =>
                    "网盘转存失败，请重试或返回详情选择其他版本。",
                _ => fallback
            };
        }
        catch (Exception ex) when (ex is LibraryException or HttpRequestException or JsonException or IOException
                                   or OperationCanceledException or ObjectDisposedException)
        {
            ct.ThrowIfCancellationRequested();
            return fallback;
        }
    }

    public async Task WriteAsync(HttpMethod method, string path, object? payload, CancellationToken ct)
    {
        using var response = await SendAsync(method, path, payload, ct).ConfigureAwait(false);
    }

    private async Task<T> ReadAsync<T>(HttpMethod method, string path, CancellationToken ct, object? payload = null)
    {
        using var response = await SendAsync(method, path, payload, ct).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<T>(Json, ct).ConfigureAwait(false)
            ?? throw new LibraryException("服务器返回了空数据。");
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var uri = new Uri(Address, path);
        var response = await SendOnceAsync(uri).ConfigureAwait(false);
        if (SlashRedirect(response, method, uri) is { } canonical)
        {
            response.Dispose();
            response = await SendOnceAsync(canonical).ConfigureAwait(false);
        }
        if (response.IsSuccessStatusCode)
        {
            // 反向代理有时将登录门户作为 HTTP 200 返回，不能把它当成已保存进度。
            var type = response.Content.Headers.ContentType?.MediaType;
            if (!string.Equals(type, "text/html", StringComparison.OrdinalIgnoreCase) ||
                response.Content.Headers.ContentLength == 0) return response;
            using (response)
                throw new LibraryException("服务器返回了网页，请检查反向代理是否放行拾光接口，地址需包含部署子路径。");
        }
        using (response)
        {
            throw new LibraryException(response.StatusCode switch
            {
                HttpStatusCode.Unauthorized when User == null => "登录失败，请检查账号和密码。",
                HttpStatusCode.Unauthorized => "登录已失效，请重新登录。",
                HttpStatusCode.Forbidden => "账号无权访问，请检查服务器权限。",
                HttpStatusCode.TooManyRequests => "请求过于频繁，请稍后再试。",
                HttpStatusCode.NotFound => "找不到资源，请检查服务器地址或媒体是否存在。",
                >= HttpStatusCode.MultipleChoices and < HttpStatusCode.BadRequest => "服务器要求跳转，请直接填写跳转后的服务地址。",
                _ => $"服务器返回错误（{(int)response.StatusCode}）。"
            }, response.StatusCode);
        }

        async Task<HttpResponseMessage> SendOnceAsync(Uri endpoint)
        {
            using var request = new HttpRequestMessage(method, endpoint);
            if (body != null)
            {
                // 仅缓冲小型 JSON 请求，避免旧网关因分块上传而返回 411。视频和图片走独立路径。
                request.Content = JsonContent.Create(body, options: Json);
                await request.Content.LoadIntoBufferAsync(ct).ConfigureAwait(false);
            }
            return await _http.SendAsync(request, ct).ConfigureAwait(false);
        }
    }

    private static Uri? SlashRedirect(HttpResponseMessage response, HttpMethod method, Uri original)
    {
        // 不信任任意 Location。只允许当前接口补一个斜杠，非 GET 还必须明确要求保留方法和请求体。
        bool allowed = response.StatusCode is HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect ||
            method == HttpMethod.Get && response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found;
        if (!allowed || original.AbsolutePath.EndsWith('/') || response.Headers.Location is not { } location ||
            !Uri.TryCreate(original, location, out var target)) return null;
        var expected = original.GetLeftPart(UriPartial.Path) + "/" + original.Query;
        return target.AbsoluteUri == expected ? new Uri(expected) : null;
    }

    private static string Id(string? value) => string.IsNullOrWhiteSpace(value) || value is "." or ".."
        || value.IndexOfAny(['/', '\\']) >= 0
        ? throw new LibraryException("服务器返回的条目标识无效。") : Uri.EscapeDataString(value);

    public static string Error(Exception exception) => exception switch
    {
        LibraryException ex => ex.Message,
        JsonException => "无法解析响应，请确认地址指向拾光服务。",
        OperationCanceledException => "请求超时，请稍后重试。",
        HttpRequestException => "连接失败，请检查网络、服务器地址和证书。",
        IOException => "文件读取失败，请检查路径和访问权限。",
        _ => "操作失败，请稍后重试。"
    };

    public void Dispose()
    {
        Videos.Dispose();
        Direct.Dispose();
        _http.Dispose();
    }
}
