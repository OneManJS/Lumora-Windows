using System.IO;
using System.Windows;
using System.Windows.Controls;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task CheckVersionReturnAsync(string address, string local)
    {
        // 两个物理文件共用续播点，只有最初打开的条目有收藏。必须经历完整的播放器退出和进度复核。
        var main = new MainWindow(Path.Combine(Path.GetDirectoryName(local)!, "换源返回", "windows.json"));
        Show(main);
        main.NameBox.Text = "admin";
        main.Password.Password = Environment.GetEnvironmentVariable("LUMORA_TEST_PASSWORD")!;
        main.ServerBox.Text = address;
        Click(main.LoginButton);
        await Until(() => main.Cards.Children.Count > 0, "换源验收未能登录");
        var client = main.Client!;
        await client.FavoriteAsync("film0", true, None);
        Click(main.Links.Children.OfType<Button>().Single(b => b.Tag is View { Shelf: Shelf.Favorites }));
        await Until(() => main.Cards.Children.Count == 1 &&
            main.Cards.Children.OfType<PosterCard>().FirstOrDefault()?.Item.Id == "film0",
            "收藏列表未找到原始版本");
        var card = main.Cards.Children.OfType<PosterCard>().Single();
        Click(card);
        await Until(() => main.SubPage.Content is DetailPane { HasDetails: true }, "无法从收藏列表打开详情");
        var detail = (DetailPane)main.SubPage.Content;
        var owner = detail.Item;
        var alt = owner.MediaSources!.Single(s => s.ItemId == "film4");
        Check(owner.UserData?.IsFavorite == true && (await client.DetailsAsync("film4", None)).UserData?.IsFavorite != true,
            "多版本共用进度，原条目已收藏，备用条目未收藏");
        var player = main.CreatePlayer(client, owner, detail);
        player.Silent = true;
        var playing = main.PresentAsync(player);
        await Ready(player);
        Click(player.PlayButton);
        await Until(() => player.LastSample?.Paused == true, "原始版本没有暂停");
        var entry = player.VersionMenu().Items.OfType<MenuItem>().Single(e => ReferenceEquals(e.Tag, alt));
        entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Until(() => player.Target?.ItemId == "film4" && player.LastSample?.Paused == true, "未能暂停切换到备用版本");
        player.Seek(43);
        await Until(() => player.LastSample is { Position: > 42.8 and < 43.2, Paused: true }, "备用版本未记录 43 秒");
        Click(player.ReturnButton);
        var instant = await client.PlaybackDetailsAsync(owner.Id, None);
        await playing.WaitAsync(TimeSpan.FromSeconds(12));
        var saved = await client.DetailsAsync(owner.Id, None);
        var reused = await client.PlaybackDetailsAsync(owner.Id, None);
        Console.WriteLine($"换源返回 · 服务端原条目收藏 {saved.UserData?.IsFavorite}，详情收藏 {detail.Item.UserData?.IsFavorite}，" +
            $"立即重播 {instant.ResumeTicks}，复用片源 {reused.ResumeTicks}，服务端进度 {saved.ResumeTicks}");
        Check(saved.UserData is { IsFavorite: true, PlaybackPositionTicks: > 428_000_000 and < 432_000_000 } &&
            detail.SelectedSource == alt && detail.Item.UserData == saved.UserData && detail.StartPosition is > 42.8 and < 43.2,
            "切换版本返回后显示所播版本和共享进度，原条目的收藏状态保持一致");
        Check(instant.ResumeTicks is > 428_000_000 and < 432_000_000 && reused.ResumeTicks == instant.ResumeTicks,
            "关闭备用版本后立即重播或复用旧片源描述，均从最新的共享进度继续");
        await client.FavoriteAsync(owner.Id, false, None);
        main.Close();
    }
}
