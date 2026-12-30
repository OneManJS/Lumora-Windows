using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Web;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task CheckSeasonAsync()
    {
        var mock = new SeasonHandler();
        using var client = new LibraryClient(new Uri("https://example.invalid/"), "queue", mock);
        await client.LoginAsync("viewer", "example", None);
        // 集号从 51 开始，有意让集号与分页位置不同。
        var episode = mock.Episodes[29];
        var page = await SeasonPage.LocateAsync(client, episode, None);
        Check(page?.View.Offset == 0 && page.IndexOf(episode.Id) == 29 && mock.Pages <= 4,
            "缺集时按 ID 找到首尾页中的目标集");
        var (next, following) = await page!.MoveAsync(client, episode.Id, 1, None);
        Check(next.View.Offset == 30 && following.Id == mock.Episodes[30].Id && next.HasMore, "顺序跨至下一页");
        var (previous, back) = await next.MoveAsync(client, following.Id, -1, None);
        Check(previous.View.Offset == 0 && back.Id == episode.Id, "反向跨至上一页");
        var absent = episode with { Id = "gone" };
        var unmatched = await SeasonPage.LocateAsync(client, absent, None);
        Check(unmatched != null && !unmatched.CanMove(absent.Id, 1) && !unmatched.CanMove(absent.Id, -1),
            "同集号但条目 ID 已变时不猜测上下集");
        var last = mock.Episodes[^1];
        var end = await SeasonPage.LocateAsync(client, last, None);
        Check(end?.View.Offset == 60 && !end.HasMore && !end.CanMove(last.Id, 1), "长季末集不越界");
        int requests = mock.Pages;
        var (start, premiere) = await end!.MoveAsync(client, last.Id, 1, None, repeat: true);
        Check(start.View.Offset == 0 && start.HasMore && premiere.Id == mock.Episodes[0].Id &&
              mock.Pages == requests + 1, "长季跨页循环只查询第一页，回到该季真实首集而非猜测集号");
        var only = new SeasonPage(start.View, [premiere], false);
        Check(!only.CanMove(premiere.Id, 1, true) && !end.CanMove("已下架", 1, true),
            "单集或身份已不存在时不启用列表循环");
    }

    private sealed class SeasonHandler : HttpMessageHandler
    {
        public int Pages;
        public MediaItem[] Episodes { get; } = Enumerable.Range(51, 67).Select(i =>
            JsonSerializer.Deserialize<MediaItem>("""{"Type":"Episode","SeasonId":"s","SeriesId":"show"}""")!
            with { Id = $"e{i}", Name = $"单集 {i}", IndexNumber = i }).ToArray();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/AuthenticateByName"))
                return Task.FromResult(new HttpResponseMessage
                {
                    Content = JsonContent.Create(new LoginResult(new Account("id", "viewer"), "example"))
                });
            var query = HttpUtility.ParseQueryString(uri.Query);
            int offset = int.Parse(query["StartIndex"]!);
            int count = int.Parse(query["Limit"]!);
            if (uri.AbsolutePath != "/Shows/show/Episodes" || count != LibraryClient.PageSize + 1 ||
                offset < 0 || query["SeasonId"] != "s") throw new Exception("请求超出单季分页范围");
            Pages++;
            return Task.FromResult(new HttpResponseMessage
            {
                Content = JsonContent.Create(new ItemPage(Episodes.Skip(offset).Take(count).ToArray(), Episodes.Length))
            });
        }
    }
}
