using System.Windows;
using Lumora.Windows;
using Lumora.Windows.Server;

internal static partial class Program
{
    private static async Task CheckLaterLayoutAsync(MainWindow main, PosterCard movie, PosterCard episode)
    {
        await Until(() => movie.Revealed && episode.Revealed && episode.Image.Source != null, "稍后看剧照未就绪");
        var whole = movie.Item with { RunTimeTicks = TimeSpan.FromSeconds(5000).Ticks, UserData = new WatchState(0, false, true) };
        var part = episode.Item with { RunTimeTicks = TimeSpan.FromSeconds(85).Ticks,
            UserData = new WatchState(TimeSpan.FromSeconds(12.5).Ticks, false, false) };
        Check(MainWindow.LaterDuration([whole, part]) == "共 2 项   ·   剩余 1:24:33" &&
            MainWindow.LaterDuration([part, part]) == "共 2 项   ·   剩余 02:25",
            "清单合计按原速扣除有效断点，已看无断点按整片播放，先求和再向上取整");
        Check(MainWindow.LaterDuration([whole, part with { RunTimeTicks = null }]).Contains("1 项时长未知") &&
            MainWindow.LaterDuration([part with { RunTimeTicks = 1 }]).EndsWith("00:01") &&
            MainWindow.LaterDuration([]) == "共 0 项", "未知时长、越界断点与空清单不显示错误合计");
        Check(episode.LaterMetadata!.Text.Contains("第 1 季") && episode.LaterMetadata.Text.Contains("第 1 集") &&
            episode.LaterTime!.Text.Contains("00:12") && episode.LaterTime.Text.Contains("01:13") &&
            main.LaterCount.Text.Contains("05:28"), $"单集显示季集、断点、剩余时长并计入清单合计，" +
            $"{episode.LaterMetadata?.Text} · {episode.LaterTime?.Text} · {main.LaterCount.Text}");

        foreach (var width in new[] { main.MinWidth, 880, 945, 1010, 1130, 1366, 1720 })
        {
            main.Width = width;
            await Task.Delay(145);
            bool Fits(PosterCard card)
            {
                var play = card.QuickPlay!;
                var menu = card.QuickMenu!;
                var time = card.LaterTime!;
                var tools = card.ListTools!;
                double x = time.TranslatePoint(new Point(time.ActualWidth, 0), card).X;
                var art = (FrameworkElement)card.Image.Parent;
                var p = play.TranslatePoint(new Point(), card);
                var t = tools.TranslatePoint(new Point(), card);
                var end = menu.TranslatePoint(new Point(menu.ActualWidth, menu.ActualHeight), card);
                return time.ActualWidth > 145 && x < p.X && x < t.X &&
                    (p.X + play.ActualWidth < t.X || p.Y + play.ActualHeight < t.Y) &&
                    end.X < card.ActualWidth && end.Y < card.ActualHeight &&
                    (card.Item.Type == "Episode" ? Math.Abs(art.ActualWidth / art.ActualHeight - 16d / 9) < .02 :
                        art.ActualWidth / art.ActualHeight is > .63 and < .72);
            }
            Check(Fits(movie) && Fits(episode) && main.LaterHint.IsVisible && main.LaterCount.ActualWidth > 160,
                $"稍后看保留横向剧照与竖版电影海报，时长、播放、排序和菜单互不遮挡，窗口 {width} 像素");
        }
    }
}
