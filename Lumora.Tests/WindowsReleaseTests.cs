using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using Lumora.Windows;
using Lumora.Windows.Server;

internal static partial class Program
{
    private sealed class ClientResponse(Func<HttpRequestMessage,HttpResponseMessage> run) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(run(request));
    }

    private static async Task WindowsLiveAsync(string address)
    {
        var server = LibraryClient.ParseAddress(address);
        if (!server.IsLoopback) throw new InvalidOperationException("联调仅允许隔离测试服务。");
        using var web = new HttpClient { BaseAddress = server };
        using var login = await web.PostAsJsonAsync("api/v1/Users/AuthenticateByName",
            new { Username = "admin", Pw = Environment.GetEnvironmentVariable("LUMORA_TEST_PASSWORD") });
        login.EnsureSuccessStatusCode();
        using var user = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        web.DefaultRequestHeaders.Add("X-Emby-Token", user.RootElement.GetProperty("AccessToken").GetString());
        using var publish = await web.PutAsJsonAsync("api/admin/windows/release",
            new { version = "0.10.0", download_url = "https://example.org/client.exe", notes = "本地回归" });
        publish.EnsureSuccessStatusCode();
        using var auth = await web.PostAsJsonAsync("api/v1/windows/authorize", new { });
        auth.EnsureSuccessStatusCode();
        using var data = JsonDocument.Parse(await auth.Content.ReadAsStringAsync());
        var code = data.RootElement.GetProperty("code").GetString()!;
        var link = $"lumora://login?server={Uri.EscapeDataString(address)}&code={code}";
        var parsed = DesktopIdentity.Current.Activation(link);
        using var client = new LibraryClient(parsed.Address, "windows-live");
        await client.AuthorizeAsync(parsed.Code, None);
        Check(client.User.Name == "admin" && (await client.ReleaseAsync(None)).IsNewer(LibraryClient.ClientVersion),
            "本机 FastAPI 网页授权、桌面兑换与升级版本互通");
        using var replay = await web.PostAsJsonAsync("api/v1/windows/exchange", new { code });
        Check(replay.StatusCode == HttpStatusCode.BadRequest, "真实服务拒绝重复兑换");
        await client.ViewsAsync(None);
        using var revoke = await web.DeleteAsync("api/v1/auth/client-links/lumora_windows");
        revoke.EnsureSuccessStatusCode();
        try { await client.ViewsAsync(None); throw new InvalidOperationException("撤销后仍能访问媒体库"); }
        catch (LibraryException ex) when (ex.Status == HttpStatusCode.Unauthorized)
        { Check(true, "网页撤销后真实观影会话失效"); }
    }

    private static async Task ReleaseCheck(string mode)
    {
        var pinned = new DesktopIdentity("试映", "https://example.org/a/");
        var code = new string('b', 43);
        var link = $"lumora://login?server=https%3A%2F%2Fexample.org%2Fa&code={code}";
        Check(pinned.Activation(link) == (pinned.Endpoint("https://other.example"), code), "预设地址含子路径，授权只能进入同一站点");
        foreach (var invalid in new[] { link + "&code=" + code, link + "#test", link.Replace("example.org", "other.org"),
            link.Replace("login", "other"), link.Replace("%2Fa", "%2FA"), link[..^1] })
        {
            try { pinned.Activation(invalid); throw new InvalidOperationException("不应接受其他站点或畸形链接"); }
            catch (LibraryException) { }
        }
        Check(true, "拒绝重复授权码、不同站点、不同路径和参数不完整的唤起");
        var id = DesktopIdentity.Current;
        var window = new MainWindow(Path.Combine(_output, Guid.NewGuid().ToString("N"), "login.json"));
        Check(window.Title == id.Name && window.Welcome.BrandText.Text == id.Label &&
            (window.Welcome.AddressRow.Visibility == Visibility.Collapsed) == id.Pinned &&
            (window.Welcome.AddressTitle.Visibility == Visibility.Collapsed) == id.Pinned &&
            window.ServerBox.Text == "", "登录界面名称、地址标签和输入框符合构建配置");
        if (mode == "pinned") Check(id.Pinned && id.Label == "星河影院", "定制名称和地址已嵌入");
        if (mode == "unused") Check(!id.Pinned, "默认包保留手工输入");
        window.Close();

        var bytes = "测试包"u8.ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        var release = new WindowsRelease("0.10.0", "https://cdn.example.org/app.exe", hash, "测试");
        Check(release.IsNewer("0.9.9") && !release.IsNewer("0.10.0") && !release.IsNewer("1.0.0"), "按数值比较版本，不重复提示或降级");
        var server = new ClientResponse(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/a/api/v1/windows/exchange")
            {
                Check(req.Method == HttpMethod.Post && req.RequestUri.Query == "" &&
                    req.Content!.ReadAsStringAsync().Result == JsonSerializer.Serialize(new { code }), "授权码只进入 POST 正文");
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"User":{"Id":"user","Name":"观众"},"AccessToken":"test-session"}""", Encoding.UTF8, "application/json")
                };
            }
            Check(req.RequestUri.AbsolutePath == "/a/api/v1/windows/release" &&
                req.Headers.GetValues("X-Emby-Token").Single() == "test-session", "更新检查保留部署子路径");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(release)) };
        });
        using var client = new LibraryClient(pinned.Endpoint(null), "test", server);
        await client.AuthorizeAsync(code, None);
        Check(client.User.Name == "观众" && await client.ReleaseAsync(None) == release, "网页授权后可拉取发布信息");
        var file = Path.Combine(_output, Guid.NewGuid().ToString("N") + ".exe");
        ClientResponse Download(bool downgrade = false) => new(req =>
        {
            if (req.Headers.Contains("X-Emby-Token")) throw new InvalidOperationException("下载泄露媒体库令牌");
            if (req.RequestUri!.Host == "cdn.example.org")
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
                redirect.Headers.Location = new Uri((downgrade ? "http" : "https") + "://files.example.org/installer");
                return redirect;
            }
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        });
        try
        {
            await (release with { Sha256 = new string('0', 64) }).DownloadAsync(file, null, None, Download());
            throw new InvalidOperationException("错误摘要仍保存了安装包");
        }
        catch (LibraryException) { Check(!File.Exists(file), "摘要错误不落地"); }
        try
        {
            await release.DownloadAsync(file, null, None, Download(true));
            throw new InvalidOperationException("不应允许降级 HTTP");
        }
        catch (LibraryException) { Check(!File.Exists(file), "拒绝降级跳转"); }
        await release.DownloadAsync(file, null, None, Download());
        Check(File.ReadAllBytes(file).SequenceEqual(bytes) && File.ReadAllText(file + ":Zone.Identifier").Contains("ZoneId=3"),
            "跨站下载隔离令牌，校验后保留互联网来源标记");
        File.Delete(file);
    }
}
