using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lumora.Windows;
using Lumora.Windows.Server;

internal static partial class Program
{
    private sealed class ImageServer(byte[] image, string user) : HttpMessageHandler
    {
        internal string Policy = "public, max-age=31536000, immutable";
        internal byte[] Content = image;
        internal int Gets, Bodies;
        internal bool Hold, Forbid;
        internal TimeSpan? Age;
        internal readonly TaskCompletionSource Sending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Complete = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/AuthenticateByName"))
                return new HttpResponseMessage { Content = JsonContent.Create(new { User = new Account(user, "观众"), AccessToken = "ticket" }) };
            Interlocked.Increment(ref Gets);
            if (Hold)
            {
                Sending.TrySetResult();
                await Complete.Task.WaitAsync(ct);
            }
            if (Forbid) return new HttpResponseMessage(HttpStatusCode.Forbidden);
            var etag = new EntityTagHeaderValue("\"revision-A\"");
            var conditional = request.Headers.IfNoneMatch.Contains(etag);
            var response = new HttpResponseMessage(conditional ? HttpStatusCode.NotModified : HttpStatusCode.OK);
            if (!conditional)
            {
                Interlocked.Increment(ref Bodies);
                response.Content = new ByteArrayContent(Content);
            }
            response.Headers.CacheControl = CacheControlHeaderValue.Parse(Policy);
            response.Headers.ETag = etag;
            response.Headers.Age = Age;
            return response;
        }
    }

    private static async Task CheckPersistentImagesAsync()
    {
        using var output = new MemoryStream();
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(8, 10, 96, 96, PixelFormats.Bgr32, null, new byte[320], 32)));
        png.Save(output);
        var image = output.ToArray();
        var item = JsonSerializer.Deserialize<MediaItem>("""{"Id":"poster-id","Type":"Movie","Name":"海报验证"}""")!
            with { ImageTags = new() { ["Primary"] = "甲" }, BackdropImageTags = ["甲"] };
        var workspace = Directory.CreateTempSubdirectory("lumora-image-check-");
        var root = workspace.FullName;
        const string origin = "https://cinema.invalid/lumora/";
        async Task<(LibraryClient Client, ImageServer Remote)> Open(string user = "user-1", string address = origin)
        {
            var remote = new ImageServer(image, user);
            var api = new LibraryClient(new Uri(address), "test-device", remote, root);
            await api.LoginAsync("观众", "test", None);
            return (api, remote);
        }
        static Task<BitmapSource?> Load(LibraryClient api, MediaItem movie, bool backdrop = false) =>
            PosterCard.LoadImageAsync(api, movie, None, backdrop);
        try
        {
            var (cold, setup) = await Open();
            using (cold)
            {
                var posters = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Load(cold, item)));
                Check(posters.All(p => p is { IsFrozen: true, PixelWidth: 360 }) && setup.Gets == 1,
                    "首轮十个并发海报读取共用一次回源");
                Check(await Load(cold, item, true) is { PixelWidth: 1280 } && setup.Gets == 2,
                    "相同标签的竖海报和横幅按类型、规格分别缓存");
                var stills = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
                    ArtworkCache.For(cold).LoadAsync(cold, item, ArtworkKind.Still, None)));
                Check(stills.All(p => p is { IsFrozen: true, PixelWidth: 640 }) && setup.Gets == 3 &&
                    ReferenceEquals(await Load(cold, item), posters[0]), "单集大剧照单独回源一次，不替换原海报");
                var files = workspace.GetFiles("*.art", SearchOption.AllDirectories);
                Check(files.Length == 3 && files.All(file => !file.FullName.Contains("poster-id") &&
                    !file.FullName.Contains("user-1") && File.ReadAllBytes(file.FullName).AsSpan().IndexOf(image.AsSpan()) < 0) &&
                    await cold.Images.SizeAsync() == files.Sum(file => file.Length), "磁盘文件名不含账号与条目标识，原图按当前 Windows 用户加密");
            }

            var (warm, hits) = await Open();
            using (warm)
            {
                Check(await Load(warm, item) is { PixelWidth: 360 } && await Load(warm, item, true) is { PixelWidth: 1280 } &&
                    await ArtworkCache.For(warm).LoadAsync(warm, item, ArtworkKind.Still, None) is { PixelWidth: 640 } &&
                    hits.Gets == 0 && warm.Images.DiskHits == 3, "重建客户端后三种图片各自命中磁盘，回源 0 次");
                var newer = item with { ImageTags = new() { ["Primary"] = "乙" } };
                Check(await Load(warm, newer) != null && hits.Gets == 1, "海报版本变化立即读取新版");
                foreach (var (user, uri) in new[] { ("user-2", origin), ("user-1", origin + "other/"),
                    ("user-1", "https://different.invalid/lumora/") })
                {
                    var (other, network) = await Open(user, uri);
                    using (other)
                    {
                        Check(await Load(other, item) != null && network.Gets == 1 && other.Images.DiskHits == 0,
                            "不同账号、服务器和部署路径无法复用原身份的图片");
                        await other.Images.ClearAsync();
                    }
                }
                Check(await warm.Images.SizeAsync() > 0, "清理其他账号不会删除当前账号的缓存");
                await warm.Images.ClearAsync();
                Check(await warm.Images.SizeAsync() == 0 && await Load(warm, item) != null && hits.Gets == 2,
                    "清理后磁盘与内存均不再命中旧图");
                var file = workspace.GetFiles("*.art", SearchOption.AllDirectories).Single();
                await File.WriteAllBytesAsync(file.FullName, [1, 2, 3]);
            }
            var (fresh, server) = await Open();
            using (fresh)
            {
                Check(await Load(fresh, item) != null && server.Gets == 1 && await fresh.Images.SizeAsync() > image.Length,
                    "受损的磁盘文件自动重新下载并修复");
                await fresh.Images.ClearAsync();
                server.Content = [1, 2, 3];
                Check(await Load(fresh, item) == null && await fresh.Images.SizeAsync() == 0, "网络坏图不会写入缓存");
                server.Content = image;
                server.Policy = "private, no-store";
                int count = server.Gets;
                Check(await Load(fresh, item) != null && await Load(fresh, item) != null && server.Gets == count + 2
                    && await fresh.Images.SizeAsync() == 0, "no-store 海报不在磁盘和内存缓存中复用");
                server.Policy = "private, no-cache";
                int bodies = server.Bodies;
                count = server.Gets;
                Check(await Load(fresh, item) != null && await Load(fresh, item) != null && server.Bodies == bodies + 1
                    && server.Gets == count + 2, "私有图片按 ETag 校验，304 免传重复图片数据");
                server.Forbid = true;
                Check(await Load(fresh, item) == null, "重新校验被拒绝时不显示过期图片");
                server.Forbid = false;
                await fresh.Images.ClearAsync();
                server.Policy = "private, max-age=5";
                server.Age = TimeSpan.FromSeconds(10);
                count = server.Gets;
                Check(await Load(fresh, item) != null && await Load(fresh, item) != null && server.Gets == count + 2,
                    "上游 Age 超过有效期必须重新校验");
                await fresh.Images.ClearAsync();
                server.Age = null;
                server.Policy = "private, max-age=900";
                server.Hold = true;
                var loading = Load(fresh, item);
                await server.Sending.Task.WaitAsync(TimeSpan.FromSeconds(3));
                await fresh.Images.ClearAsync();
                server.Complete.SetResult();
                Check(await loading != null && await fresh.Images.SizeAsync() == 0 &&
                    ArtworkCache.For(fresh).Find(new ArtworkCache.Key(item.Id, "甲")) == null,
                    "清理完成后，之前的慢请求不会重新填充缓存");
                fresh.Images.Enabled = false;
                Check(await Load(fresh, item) != null && await fresh.Images.SizeAsync() == 0,
                    "关闭图片磁盘缓存后仍可正常显示");
                await CheckImageLimitAsync(fresh, root, image);
            }
        }
        finally { workspace.Delete(true); }
    }

    private static Task CheckImageLimitAsync(LibraryClient api, string root, byte[] bytes) => Task.Run(async () =>
    {
        var disk = new PosterDiskCache(api, Path.Combine(root, "quota"), 2048);
        disk.Bind("quota");
        var data = new PosterData(bytes, DateTimeOffset.UtcNow.AddDays(1), null);
        for (int n = 0; n < 24; n++)
            disk.Write(new ArtworkCache.Key(n.ToString(), "tag"), data, disk.Generation, None);
        Check(await disk.SizeAsync() is > 0 and <= 2048 &&
            disk.Read(new ArtworkCache.Key("23", "tag"), disk.Generation)?.Bytes.SequenceEqual(bytes) == true,
            "图片容量达到上限后清理冷图并保留新图");
    });
}
