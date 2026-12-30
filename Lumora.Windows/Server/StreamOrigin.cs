using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace Lumora.Windows.Server;

/// <summary>一次播放器请求一次解析。签名地址仅用于本次 HTTP 读取，绝不参与缓存键或进入播放信息。</summary>
internal sealed class StreamOrigin(LibraryClient client, PlaybackTarget target, MediaRelay relay)
{
    private string? _attempt;
    private bool _retried;
    internal bool FromCloud { get; private set; }
    internal string? Hint { get; private set; }
    internal bool CanResume => !_retried && _attempt != null;
    internal bool CanRefresh => FromCloud && CanResume;
    internal TimeSpan ReadLimit => FromCloud ? client.DirectWait : client.StreamWait;

    internal async Task<HttpResponseMessage> ResumeAsync(string range, CancellationToken ct)
    {
        if (!CanResume) throw new InvalidOperationException("本次视频读取已尝试恢复");
        ct.ThrowIfCancellationRequested();
        if (FromCloud) return await OpenAsync(range, ct, refresh: true);
        _retried = true;
        relay.Resuming();
        // 原地址由媒体服务器直放。重新鉴权并限制响应首部等待，拒绝把中途跳转的地址视为原文件。
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
        wait.CancelAfter(client.StreamWait);
        _attempt = Guid.NewGuid().ToString("N");
        return await client.StreamAsync(target, HttpMethod.Get, range, null, wait.Token, _attempt);
    }

    internal async Task<HttpResponseMessage> OpenAsync(string range, CancellationToken ct,
        bool refresh = false, bool head = false)
    {
        var method = head ? HttpMethod.Head : HttpMethod.Get;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var previous = refresh ? _attempt : null;
            if (refresh)
            {
                _retried = true;
                relay.Refreshing();
            }
            _attempt = Guid.NewGuid().ToString("N");
            FromCloud = false;
            var server = await client.StreamAsync(target, method, range, null, ct, _attempt, previous);
            if (!head && server.StatusCode == HttpStatusCode.BadGateway &&
                server.Headers.TryGetValues("X-Lumora-Playback-Error", out var reasons) && reasons.Contains("cloud_drive"))
            {
                server.Dispose();
                Hint = await client.CloudHintAsync(_attempt, ct);
                return new HttpResponseMessage(HttpStatusCode.BadGateway);
            }
            if (!Redirect(server.StatusCode)) return server;
            var link = server.Headers.Location;
            server.Dispose();
            FromCloud = true;
            relay.Redirecting();
            if (!Allowed(link)) return new HttpResponseMessage(HttpStatusCode.BadGateway);
            try
            {
                using var opening = CancellationTokenSource.CreateLinkedTokenSource(ct);
                opening.CancelAfter(client.DirectWait);
                var result = await FollowAsync(link!, method, range, opening.Token);
                if (!CanRefresh || (int)result.StatusCode is not (401 or 403 or 404 or 410))
                    return result;
                result.Dispose();
            }
            catch (HttpRequestException) when (CanRefresh && !ct.IsCancellationRequested) { }
            catch (OperationCanceledException) when (CanRefresh && !ct.IsCancellationRequested) { }
            // 刷新仅指向上次确实拿到的直链。服务器鉴权失败、限流或用户取消不进入这里。
            refresh = true;
        }
    }

    private static bool Redirect(HttpStatusCode code) => (int)code is 301 or 302 or 303 or 307 or 308;
    private static bool Allowed(Uri? url) =>
        url is { IsAbsoluteUri: true, Scheme: "http" or "https", UserInfo: "", Host.Length: > 0 };

    private async Task<HttpResponseMessage> FollowAsync(Uri link, HttpMethod method, string range, CancellationToken ct)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < 5 && Allowed(link) && visited.Add(link.AbsoluteUri); i++)
        {
            // 与拾光取链时使用相同 UA。每一跳只携带需要的范围，无 Cookie、Referer 或拾光请求头。
            using var request = new HttpRequestMessage(method, link);
            request.Headers.AcceptEncoding.ParseAdd("identity");
            if (range.Length > 0) request.Headers.Range = RangeHeaderValue.Parse(range);
            var cloud = await client.Direct.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!Redirect(cloud.StatusCode))
            {
                // 相对分片地址须由内核以真实清单地址为基准解析，清单不参与原画分段暂存。
                if (cloud.IsSuccessStatusCode && (link.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) ||
                    cloud.Content.Headers.ContentType?.MediaType?.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) == true))
                {
                    cloud.Dispose();
                    return new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = link } };
                }
                return cloud;
            }
            var next = cloud.Headers.Location;
            cloud.Dispose();
            if (next == null || !Uri.TryCreate(link, next, out var resolved)) break;
            link = resolved;
        }
        return new HttpResponseMessage(HttpStatusCode.BadGateway);
    }
}
