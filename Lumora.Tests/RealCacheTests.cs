using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Windows;
using System.Windows.Controls;
using Lumora.Windows;
using Lumora.Windows.Playback;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task CheckRealCacheAsync(MainWindow main, LibraryClient client)
    {
        client.Videos.Clear();
        var movie = await client.DetailsAsync("film0", None);
        var target = new PlaybackTarget(movie, movie.MediaSources!.First());
        using var player = new HttpClient();
        async Task<byte[]> ReadAsync(MediaRelay relay)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, relay.Video);
            request.Headers.Range = new RangeHeaderValue(0, 524287);
            using var response = await player.SendAsync(request);
            if (response.StatusCode != HttpStatusCode.PartialContent) throw new Exception("本地直放范围响应不正确");
            return await response.Content.ReadAsByteArrayAsync();
        }
        await using (var first = new MediaRelay(client, target))
        {
            await first.StartAsync(None);
            var initial = await ReadAsync(first);
            await Observe(() => client.Videos.Size > 0, "本地原画未暂存");
            await using var again = new MediaRelay(client, new PlaybackTarget(movie, target.Version));
            await again.StartAsync(None);
            var replay = await ReadAsync(again);
            Check(replay.Length > 0 && initial.SequenceEqual(replay) && again.ReusedBytes == initial.Length,
                $"真实拾光跨会话重播复用 {again.ReusedBytes} 字节，内容逐字节一致");
        }
        Click(main.OpenSettings);
        var options = (SettingsPane)main.SubPage.Content;
        Click(options.Cache);
        await Observe(() => options.Purge.IsEnabled && options.Space.Text.Contains("视频"), "没有显示缓存占用");
        Check(client.Images.Enabled && await client.Images.SizeAsync() > 0 && client.Videos.Size > 0, "真实图片与视频均已缓存");
        Capture(main, "settings-cache");
        Click(options.Purge);
        await Observe(() => options.Purge.IsEnabled, "清理操作没有结束");
        Check(client.Videos.Size == 0 && await client.Images.SizeAsync() == 0, "一键清理图像和视频缓存");
        static void Select(Button picker, int index)
        {
            Click(picker);
            var option = (MenuItem)picker.ContextMenu.Items[index];
            option.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            picker.ContextMenu.IsOpen = false;
        }
        Select(options.StartupChoice, 2);
        Select(options.VideoChoice, 0);
        options.DiskImages.IsChecked = false;
        Click(options.Save);
        var updated = main.CreatePlayer(client, movie, null);
        Check(!client.Images.Enabled && client.Videos.CapacityMiB == 0 && updated.Prebuffer == PrebufferMode.Stable,
            "缓存和 3 秒预读偏好生效");
        await Close(updated);
    }
}
