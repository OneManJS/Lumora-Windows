using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Lumora.Windows.Server;

internal sealed partial class LibraryClient
{
    internal Task<WindowsRelease> ReleaseAsync(CancellationToken ct) =>
        ReadAsync<WindowsRelease>(HttpMethod.Get, "api/v1/windows/release", ct);
}

internal sealed record WindowsRelease(string Version,
    [property: JsonPropertyName("download_url")] string DownloadUrl, string? Sha256, string? Notes)
{
    private const int Maximum = 512 * 1024 * 1024;
    public bool VerifiedDownload => !string.IsNullOrEmpty(Sha256);

    internal static Uri SecureUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            uri.UserInfo != "" || uri.Fragment != "" || string.IsNullOrEmpty(uri.Host) ||
            url.Length > 2048 || url.Any(char.IsControl) || url.Contains('\\'))
            throw new LibraryException("下载地址无效，请联系管理员。");
        return uri;
    }

    public bool IsNewer(string current)
    {
        if (string.IsNullOrEmpty(Version)) return false;
        if (!System.Version.TryParse(Version, out var next) || next.Build < 0 || next.Revision >= 0 ||
            next.ToString() != Version || Math.Max(Math.Max(next.Major, next.Minor), next.Build) > 65535 ||
            (VerifiedDownload && !Regex.IsMatch(Sha256!, @"\A[a-fA-F0-9]{64}\z")))
            throw new LibraryException("服务器发布的版本号或校验信息无效。");
        SecureUrl(DownloadUrl);
        return next > System.Version.Parse(current);
    }

    internal async Task DownloadAsync(string destination, IProgress<int>? progress, CancellationToken ct,
        HttpMessageHandler? handler = null)
    {
        if (!VerifiedDownload) throw new LibraryException("缺少安装包校验值。");
        // 独立连接下载，逐跳验证 HTTPS，不附带媒体库令牌、Cookie 或来源地址。
        using var http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            UseCookies = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(12)
        });
        http.DefaultRequestHeaders.UserAgent.ParseAdd(LibraryClient.Agent);
        var uri = SecureUrl(DownloadUrl);
        for (int i = 0; i <= 5; i++)
        {
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
            {
                uri = SecureUrl(new Uri(uri, location).AbsoluteUri);
                continue;
            }
            response.EnsureSuccessStatusCode();
            long? size = response.Content.Headers.ContentLength;
            if (size is > Maximum or 0) throw new LibraryException("安装包大小异常。");
            var part = destination + "." + Guid.NewGuid().ToString("N") + ".partial";
            try
            {
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using (var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                {
                    var buffer = new byte[81920];
                    int count, total = 0, last = -1;
                    while ((count = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
                    {
                        total += count;
                        if (total > Maximum) throw new LibraryException("安装包超过下载限制。");
                        digest.AppendData(buffer, 0, count);
                        await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                        int ratio = size > 0 ? (int)(100L * total / size.Value) : -1;
                        if (ratio != last) progress?.Report(last = ratio);
                    }
                    if (total == 0 || !Convert.ToHexString(digest.GetHashAndReset()).Equals(Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new LibraryException("文件未通过 SHA-256 校验，已取消保存。请联系管理员核对安装包。");
                }
                ct.ThrowIfCancellationRequested();
                // 保留 Windows 对互联网来源文件的安全提示，从不静默运行下载内容。
                await File.WriteAllTextAsync(part + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n", ct).ConfigureAwait(false);
                File.Move(part, destination, overwrite: false);
                return;
            }
            finally { File.Delete(part); }
        }
        throw new LibraryException("下载地址跳转过多。");
    }
}
