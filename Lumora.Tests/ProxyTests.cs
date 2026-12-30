using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using Lumora.Windows.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

internal static partial class Program
{
    private static async Task CheckProxyAsync()
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelCore().ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var proxy = builder.Build();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        var calls = new ConcurrentQueue<string>();
        var bodies = new ConcurrentQueue<string>();
        string? redirect = null;
        int status = 307;
        bool html = false;
        const string root = "/media/emby";
        const string login = root + "/Users/AuthenticateByName";
        const string views = root + "/Users/viewer/Views";
        const string progress = root + "/Sessions/Playing/Progress";
        proxy.Run(async context =>
        {
            var req = context.Request;
            var res = context.Response;
            var path = req.Path.Value!;
            calls.Enqueue($"{req.Method} {path}{req.QueryString}");
            if (html)
            {
                res.ContentType = "text/html; charset=utf-8";
                await res.WriteAsync("  <!DOCTYPE html><title>请在网页认证</title>", ct);
                return;
            }
            if (req.Method == "POST")
            {
                if (req.ContentLength is not > 0 || req.Headers.TransferEncoding.Count != 0)
                {
                    res.StatusCode = 411;
                    return;
                }
                using var json = await JsonDocument.ParseAsync(req.Body, cancellationToken: ct);
                bodies.Enqueue(json.RootElement.GetRawText());
            }
            if (redirect != null)
            {
                res.StatusCode = status;
                res.Headers.Location = redirect;
                return;
            }
            if (path is login or views or progress)
            {
                res.StatusCode = path == views ? 301 : path == login ? 307 : 308;
                res.Headers.Location = path + "/" + req.QueryString;
                return;
            }
            if (path == login + "/" && req.Method == "POST")
            {
                await res.WriteAsJsonAsync(new LoginResult(new Account("viewer", "观众"), "proxy-test"), ct);
                return;
            }
            if (req.Headers["X-Emby-Token"] != "proxy-test") { res.StatusCode = 401; return; }
            if (path == views + "/" && req.Method == "GET" && req.Query["ExcludeOnlineLibraries"] == "true")
            {
                await res.WriteAsJsonAsync(new ItemPage([], 0), ct);
                return;
            }
            res.StatusCode = path == progress + "/" && req.Method == "POST" ? 204 : 400;
        });
        await proxy.StartAsync(ct);
        var origin = proxy.Urls.Single();
        var address = LibraryClient.ParseAddress(origin + root);
        using var client = new LibraryClient(address, "proxy-check");
        await client.LoginAsync(" 测试 账号 ", "示例 /+ 密码", ct);
        var logged = bodies.ToArray();
        using var data = JsonDocument.Parse(logged[0]);
        Check(logged is [_, _] && logged[0] == logged[1] && client.User.Id == "viewer" &&
            data.RootElement.GetProperty("Username").GetString() == "测试 账号" &&
            data.RootElement.GetProperty("Pw").GetString() == "示例 /+ 密码",
            "反代要求明确请求长度时登录成功，307 仅补末尾斜杠，中文与空格完整保留");
        Check((await client.ViewsAsync(ct)).Items.Length == 0 && calls.Count == 4, "GET 补斜杠保留子路径、查询参数和登录凭据");
        await client.WriteAsync(HttpMethod.Post, "Sessions/Playing/Progress", new { PositionTicks = 55123 }, ct);
        Check(calls.Count == 6 && bodies.Count == 4 && bodies.Last() == bodies.ElementAt(2),
            "进度上报经同路径 308 重定向保留 POST 和原请求体");

        async Task<bool> Refused(Func<Task> action, string message)
        {
            int before = calls.Count;
            try { await action(); }
            catch (LibraryException ex) { return ex.Message.Contains(message) && calls.Count == before + 1; }
            return false;
        }
        foreach (var next in new[] { "/different/", progress + "/?extra=1", origin + progress + "/#fragment",
                 "//localhost:" + address.Port + progress + "/", origin.Replace("http:", "https:") + progress + "/",
                 origin + progress, progress + "//" })
        {
            redirect = next;
            Check(await Refused(() => client.WriteAsync(HttpMethod.Post, "Sessions/Playing/Progress", new { Test = true }, ct),
                "跳转"), $"不跟随非预期的接口重定向 {next}");
        }
        status = 302;
        redirect = login + "/";
        using var other = new LibraryClient(address, "login-check");
        Check(await Refused(() => other.LoginAsync("观众", "示例", ct), "跳转"), "登录 POST 遇到 302 不改方法、不转交密码");
        status = 307;
        redirect = login + "/";
        int count = calls.Count;
        try { await other.LoginAsync("观众", "示例", ct); }
        catch (LibraryException ex) when (ex.Message.Contains("跳转")) { }
        Check(calls.Count == count + 2, "相同接口反复补斜杠时只重发一次");
        html = true;
        Check(await Refused(() => other.LoginAsync("观众", "示例", ct), "网页") &&
            await Refused(() => client.WriteAsync(HttpMethod.Post, "Sessions/Playing/Progress", new { Test = true }, ct), "网页"),
            "反代返回 HTTP 200 网页时给出正确提示，进度未被误判为保存成功");
        await proxy.StopAsync(ct);
    }
}
