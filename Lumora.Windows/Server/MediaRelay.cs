using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Lumora.Windows.Server;

internal enum StreamStage { Starting, WaitingForServer, Reading, Redirecting }

/// <summary>每次播放只开放一个随机路径。令牌仅由客户端发给指定服务器，不进入播放器或网盘跳转。</summary>
internal sealed class MediaRelay(LibraryClient client, PlaybackTarget target) : IAsyncDisposable
{
    private readonly string _prefix = "/" + Guid.NewGuid().ToString("N");
    private readonly HashSet<int> _subtitles = target.ExternalSubtitles.Select(t => t.Index).ToHashSet();
    private WebApplication? _host;
    private int _videoError;
    private volatile StreamStage _stage;
    internal StreamStage Stage => _stage;
    internal int VideoError => Volatile.Read(ref _videoError);
    private long _reused;
    internal long ReusedBytes => Interlocked.Read(ref _reused);
    private long _received;
    internal long ReceivedBytes => Interlocked.Read(ref _received);
    internal bool ExternalPlaylist { get; private set; }
    internal bool Cacheable { get; private set; }
    private int _refreshes;
    private int _resumes;
    internal int Refreshes => Volatile.Read(ref _refreshes);
    internal int Resumes => Volatile.Read(ref _resumes);
    internal bool MediaChanged { get; private set; }
    internal bool CloudFailure { get; private set; }
    internal string? CloudHint { get; private set; }
    internal void Redirecting() => _stage = StreamStage.Redirecting;
    internal void Refreshing() => Interlocked.Increment(ref _refreshes);
    internal void Resuming() => Interlocked.Increment(ref _resumes);
    private string Root => _host!.Urls.Single() + _prefix;
    public string Video => Root + "/video";
    public string Subtitle(int index) => Root + $"/{index}.vtt";
    internal SubtitleBuffer Captions { get; } = new();

    public async Task StartAsync(CancellationToken ct)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelCore().ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0);
            options.Limits.MaxConcurrentConnections = 12;
            options.Limits.MaxRequestBodySize = 0;
            options.AddServerHeader = false;
        });
        _host = builder.Build();
        _host.Run(ForwardAsync);
        await _host.StartAsync(ct);
    }

    private async Task ForwardAsync(HttpContext context)
    {
        var request = context.Request;
        var response = context.Response;
        var path = request.Path.Value ?? "";
        var ct = context.RequestAborted;
        if (request.Host.Host != "127.0.0.1" || request.Method is not ("GET" or "HEAD") ||
            !path.StartsWith(_prefix + "/", StringComparison.Ordinal))
        {
            response.StatusCode = 404;
            return;
        }
        var file = path[(_prefix.Length + 1)..];
        int? subtitle = null;
        if (file != "video")
        {
            if (!file.EndsWith(".vtt", StringComparison.Ordinal) || !int.TryParse(file[..^4], out var index)
                || !_subtitles.Contains(index))
            {
                response.StatusCode = 404;
                return;
            }
            subtitle = index;
        }

        var range = request.Headers.Range.ToString();
        if (range.Length != 0 && (!RangeHeaderValue.TryParse(range, out var parsed) ||
            parsed.Ranges.Count != 1 || parsed.Unit != "bytes"))
        {
            response.StatusCode = 416;
            return;
        }
        // 只用主视频请求的状态解释失败。切换音轨、外挂字幕或用户拖动取消的请求不能覆盖它。
        bool video = subtitle == null && request.Method == "GET";
        var origin = new StreamOrigin(client, target, this);
        try
        {
            if (video && _stage == StreamStage.Starting) _stage = StreamStage.WaitingForServer;
            using var transfer = video ? new VideoTransfer(client.Videos.Current, target, range,
                bytes => Interlocked.Add(ref _received, bytes)) : null;
            using var upstream = transfer != null ? await transfer.OpenAsync(origin, ct) :
                subtitle == null ? await origin.OpenAsync(range, ct, head: true) :
                await client.StreamAsync(target, new HttpMethod(request.Method), range, subtitle, ct);
            response.Headers.CacheControl = "no-store";
            response.StatusCode = (int)upstream.StatusCode;
            if (video && !ct.IsCancellationRequested)
            {
                CloudHint = origin.Hint;
                Volatile.Write(ref _videoError, (int)upstream.StatusCode >= 400 ? (int)upstream.StatusCode : 0);
                CloudFailure = origin.FromCloud && (int)upstream.StatusCode >= 400;
                MediaChanged = false;
                ExternalPlaylist = upstream.StatusCode is HttpStatusCode.Found or HttpStatusCode.TemporaryRedirect;
                _stage = origin.FromCloud ? StreamStage.Redirecting : StreamStage.Reading;
            }
            if (upstream.StatusCode is HttpStatusCode.Found or HttpStatusCode.TemporaryRedirect)
            {
                // 仅清单和外部字幕可能需要原始地址。禁止 file 等本机协议。
                var location = upstream.Headers.Location;
                if (location is { IsAbsoluteUri: true, Scheme: "https" or "http", UserInfo: "" })
                    response.Headers.Location = location.AbsoluteUri;
                else
                {
                    response.StatusCode = 502;
                    if (video && !ct.IsCancellationRequested) Volatile.Write(ref _videoError, 502);
                }
                return;
            }
            var headers = upstream.Content.Headers;
            if (headers.ContentRange != null) response.Headers.ContentRange = headers.ContentRange.ToString();
            if (!upstream.IsSuccessStatusCode) return;
            if (headers.ContentEncoding.Any(e => !e.Equals("identity", StringComparison.OrdinalIgnoreCase)))
                throw new HttpRequestException("上游未按请求返回原始媒体字节", null, HttpStatusCode.BadGateway);
            response.ContentType = headers.ContentType?.ToString() ?? "application/octet-stream";
            response.ContentLength = headers.ContentLength;
            if (upstream.Headers.AcceptRanges.Contains("bytes") || upstream.StatusCode == HttpStatusCode.PartialContent)
                response.Headers.AcceptRanges = "bytes";
            if (transfer != null)
                await transfer.CopyAsync(origin, upstream, response, n => Interlocked.Add(ref _reused, n),
                    enabled => Cacheable = enabled, ct);
            else if (request.Method == "GET" && subtitle is int track)
                await Captions.ForwardAsync(track, upstream, response.Body, ct);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException
                                   or LibraryException or ObjectDisposedException)
        {
            int status = ex switch
            {
                HttpRequestException { StatusCode: { } code } => (int)code,
                OperationCanceledException or IOException { InnerException: OperationCanceledException } => 504,
                _ => -1
            };
            if (video && !ct.IsCancellationRequested)
            {
                CloudHint = origin.Hint;
                CloudFailure = origin.FromCloud;
                MediaChanged = ex is MediaChangedException;
                Volatile.Write(ref _videoError, status);
            }
            if (response.HasStarted) context.Abort();
            else
            {
                response.Clear();
                response.Headers.CacheControl = "no-store";
                response.ContentLength = 0;
                response.StatusCode = status >= 400 ? status : 502;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_host == null) return;
        await _host.StopAsync(TimeSpan.FromSeconds(1));
        await _host.DisposeAsync();
        Captions.Clear();
        _host = null;
    }
}
