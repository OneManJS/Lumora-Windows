using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Lumora.Windows;
using Lumora.Windows.Playback;

internal static partial class Program
{
    private sealed class InputMonitor : IDisposable
    {
        private readonly DispatcherTimer _timer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(12) };
        private readonly Stopwatch _watch = Stopwatch.StartNew();
        private readonly List<long> _gaps = [];
        private long _previous;
        private int _start;
        private readonly Dictionary<DispatcherOperation, long> _dispatch = [];
        private readonly DispatcherHooks _hooks = Dispatcher.CurrentDispatcher.Hooks;
        private readonly List<string> _slow = [];
        private TimeSpan _gc;
        private readonly Timer _probe;
        private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
        private long _normal, _input;
        private int _sent, _posted;

        private void Probe(object? state)
        {
            long sent = _watch.ElapsedMilliseconds;
            if (Interlocked.Exchange(ref _sent, 1) == 0)
                _ = _dispatcher.InvokeAsync(() =>
                {
                    _normal = Math.Max(_normal, _watch.ElapsedMilliseconds - sent);
                    Volatile.Write(ref _sent, 0);
                }, DispatcherPriority.Normal);
            if (Interlocked.Exchange(ref _posted, 1) == 0)
                _ = _dispatcher.InvokeAsync(() =>
                {
                    _input = Math.Max(_input, _watch.ElapsedMilliseconds - sent);
                    Volatile.Write(ref _posted, 0);
                }, DispatcherPriority.Input);
        }

        private void Started(object? sender, DispatcherHookEventArgs e) =>
            _dispatch[e.Operation] = _watch.ElapsedMilliseconds;

        private void Completed(object? sender, DispatcherHookEventArgs e)
        {
            if (!_dispatch.Remove(e.Operation, out var start)) return;
            var elapsed = _watch.ElapsedMilliseconds - start;
            if (elapsed >= 28) _slow.Add($"{e.Operation.Priority} {elapsed}ms");
        }

        internal InputMonitor()
        {
            _probe = new Timer(Probe, null, 0, 13);
            _hooks.OperationStarted += Started;
            _hooks.OperationCompleted += Completed;
            _timer.Tick += (_, _) => Sample();
            _timer.Start();
        }

        private void Sample()
        {
            long now = _watch.ElapsedMilliseconds;
            _gaps.Add(now - _previous);
            _previous = now;
        }

        public void Begin()
        {
            Sample();
            _start = _gaps.Count;
            _slow.Clear();
            _gc = GC.GetTotalPauseDuration();
            _normal = _input = 0;
        }

        public long End(string label)
        {
            Sample();
            var samples = _gaps.Skip(_start).Order().ToArray();
            var cost = samples.Sum();
            Console.WriteLine($"计时 · {label}  {cost} ms，输入采样最大间隔 {samples[^1]} ms，独立投递等待（普通/输入）{_normal}/{_input} ms");
            var pause = (GC.GetTotalPauseDuration() - _gc).TotalMilliseconds;
            if (_slow.Count > 0 || samples[^1] > 75)
                Console.WriteLine($"诊断 · 慢操作 {(_slow.Count == 0 ? "无" : string.Join("，", _slow.Take(5)))}，GC 暂停 {pause:0.#} ms");
            Begin();
            return cost;
        }

        public void Dispose()
        {
            _probe.Dispose();
            _timer.Stop();
            _hooks.OperationStarted -= Started;
            _hooks.OperationCompleted -= Completed;
        }
    }

    private static async Task Observe(Func<bool> completed, string name)
    {
        long start = Environment.TickCount64;
        while (!completed())
        {
            await Task.Delay(9);
            if (Environment.TickCount64 - start > 15000) throw new TimeoutException(name);
        }
        await Dispatcher.Yield(DispatcherPriority.Background);
    }

    private static async Task ExperienceAsync(string address, string local)
    {
        var cadence = new SeekCadence();
        int count = Enumerable.Range(0, 31).Count(i => cadence.Accept(i * 32, true));
        if (cadence.Take(970, released: true)) count++;
        Check(count == 5 && !cadence.Take(1500), "连续 31 次方向输入只需 5 次精确定位，松开后不重复提交");
        Check(cadence.Accept(1600, true) && !cadence.Accept(1640, true) && !cadence.Take(1740) &&
            cadence.Take(1750) && !cadence.Waiting, "快进首击立即响应，失去焦点未收到松键也能落到最后位置");
        Check(cadence.Accept(1900, true) && !cadence.Accept(1920, true) &&
            cadence.Accept(1925, false) && !cadence.Take(2200), "进度条跳转覆盖之前积压的方向键输入");
        var main = new MainWindow(Path.Combine(Path.GetDirectoryName(local)!, "experience.json"));
        Show(main);
        main.ServerBox.Text = address;
        main.NameBox.Text = "admin";
        main.Password.Password = Environment.GetEnvironmentVariable("LUMORA_TEST_PASSWORD")!;
        Click(main.LoginButton);
        await Until(() => main.Cards.Children.OfType<PosterCard>().Count(c => c.Image.Source != null) >= 6, "登录失败");
        EventManager.RegisterClassHandler(typeof(PlayerView), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) => ((PlayerView)sender).Silent = true));
        PlayerView? Player() => main.ActivePlayer;
        using var watch = new InputMonitor();
        foreach (var id in new[] { "film0", "film4", "film7" })
        {
            var card = main.Cards.Children.OfType<PosterCard>().Single(c => c.Item.Id == id);
            watch.Begin();
            Click(card);
            await Observe(() => main.SubPage.Content is DetailPane, "打开详情失败");
            var detailCost = watch.End($"{id} 点海报到详情可见");
            Check(detailCost < 400, "详情先于 450 毫秒的网络等待呈现");
            var detail = (DetailPane)main.SubPage.Content;
            await Observe(() => detail.Item.MediaSources?.Length > 0, "片源缺失");
            watch.End("详情可见到片源就绪");
            // 将点击调度到下一次消息循环，保持多版本的观测点一致。
            _ = main.Dispatcher.InvokeAsync(() =>
            {
                var action = Stopwatch.StartNew();
                Click(detail.Play);
                var elapsed = action.ElapsedMilliseconds;
                if (Player() is not { } opening) return;
                opening.Loaded += (_, _) => Console.WriteLine(
                    $"计时 · 播放点击处理 {elapsed} ms，加入窗口至 Loaded {action.ElapsedMilliseconds - elapsed} ms");
            });
            await Observe(() => Player() is not null, "播放器打开失败");
            var playback = Player()!;
            watch.End("点击到播放器可见");
            await Observe(() => playback.Timeline.IsEnabled && playback.Timeline.Value > 0, "等待画面超时");
            watch.End("播放器出现到首个有效进度");
            Click(playback.PlayButton);
            await Observe(() => playback.PlayButton.Content?.ToString() == "\uE768", "暂停失败");
            watch.End("暂停图标生效");
            await Observe(() => playback.Engine?.Get("pause") == "yes", "内核暂停失败");
            watch.End("到内核确认暂停");
            ClickTimeline(playback, 36);
            await Observe(() => playback.Engine?.Get("seeking") == "no" &&
                Math.Abs(playback.Engine.Number("time-pos") - 36) < .15, "无法定位到 36 秒");
            watch.End("暂停时单击轨道定位反馈");
            var width = playback.Timeline.ActualWidth;
            Check(playback.TimeAt(-1) == 0 && playback.TimeAt(width + 10) == playback.Timeline.Maximum &&
                Math.Abs(playback.TimeAt(width / 2) - playback.Timeline.Maximum / 2) < .001, "进度条两端和中央位置映射");
            void Stroke(Key key, RoutedEvent phase) => playback.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(playback), Environment.TickCount, key) { RoutedEvent = phase });
            foreach (var key in new[] { Key.Right, Key.Right, Key.Right, Key.Left, Key.Left })
                Stroke(key, Keyboard.PreviewKeyDownEvent);
            Check(Math.Abs(playback.Timeline.Value - 46) < .18, "方向键连续快进和回退即时显示累计目标");
            Stroke(Key.Left, Keyboard.PreviewKeyUpEvent);
            await Observe(() => playback.LastSample is { Paused: true, Position: > 45.8 and < 46.2 },
                "松键后没有停在最终位置");
            ClickTimeline(playback, 36);
            await Observe(() => playback.LastSample is { Paused: true, Position: > 35.8 and < 36.2 } &&
                playback.Engine?.Get("seeking") == "no", "网络影片单击回退到 36 秒失败");
            Click(playback.AheadTen);
            Click(playback.AheadTen);
            await Observe(() => playback.LastSample is { Position: > 55.8 and < 56.2 } && playback.Engine!.Get("seeking") == "no" &&
                Math.Abs(playback.Engine.Number("time-pos") - 56) < .18, "连续两次前进未累计");
            Check(playback.IsKeyboardFocusWithin || !main.IsActive, "嵌入播放器获得快捷键焦点");
            watch.Begin();
            Click(playback.ReturnButton);
            await Observe(() => !playback.IsVisible && (main.SubPage.Content is DetailPane || main.Cards.Children.Count > 0),
                "未回到选片现场");
            var returnCost = watch.End("返回可操作页面");
            Check(returnCost < 650 && main.SubPage.Content == detail && !playback.Finished.IsCompleted &&
                detail.StartPosition > 55 && playback.Video.IsVisible == false, "慢网进度保存期间返回原详情和本地续播点");
            if (main.SubPage.Content is DetailPane) Click(main.Back);
            await Observe(() => main.Cards.Children.Count > 0 && main.SubPage.Content == null, "未返回列表");
            Check(main.Cards.Children.Contains(card), "保留原卡片");
            await playback.Finished.WaitAsync(TimeSpan.FromSeconds(12));
            var saved = await main.Client!.DetailsAsync(card.Item.Id, None);
            Check(Math.Abs(TimeSpan.FromTicks(saved.ResumeTicks).TotalSeconds - 56) < .5,
                "后台保存完成后从服务器读取实际定位进度");
        }
        var next = main.Cards.Children.OfType<PosterCard>().First();
        Click(next);
        var early = (DetailPane)main.SubPage.Content;
        Click(early.Play);
        await Observe(() => main.ActivePlayer?.IsVisible == true, "读取片源期间首次点击无响应");
        var first = main.ActivePlayer!;
        Check(!early.HasDetails && first.Loading.IsVisible, "片源尚未返回时单击播放立即显示准备画面");
        await Ready(first);
        Check(early.HasDetails && first.CurrentId == next.Item.Id, "直接复用详情请求进入播放");
        Click(first.MiniButton);
        await Observe(() => first.IsMini && first.MiniDock.IsVisible, "小窗未显示");
        Check(main.Catalog.IsHitTestVisible && first.MiniTitle.Text.Length > 0, "小窗开放选片列表");
        Click(first.MiniRestore);
        Check(!main.Catalog.IsHitTestVisible && !first.IsMini, "还原后屏蔽下层操作");
        await Close(first);
        Click(main.Back);
        Click(next);
        Click(main.Back);
        await Task.Delay(600);
        Check(main.SubPage.Content == null && main.ActivePlayer == null, "慢请求被返回取消，不能迟到覆盖页面");
        Click(main.OpenSettings);
        var options = (SettingsPane)main.SubPage.Content!;
        Check(options.DirectMovie.IsChecked == false, "首次使用默认允许先查看电影详情");
        options.DirectMovie.IsChecked = true;
        Click(options.Save);
        var direct = main.Cards.Children.OfType<PosterCard>().First(card => card.Item.Type == "Movie");
        Click(direct);
        await Observe(() => main.ActivePlayer != null, "单击海报未触发直接播放");
        var immediate = main.ActivePlayer!;
        await Ready(immediate);
        Check(immediate.CurrentId == direct.Item.Id && main.SubPage.Content == null &&
            ViewerSettings.Read(Path.Combine(Path.GetDirectoryName(local)!, "viewer.json")).DirectMovie,
            "单击电影直接播放偏好即时生效并保存");
        await Close(immediate);
        direct.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(direct),
            Environment.TickCount, Key.I) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Check(main.SubPage.Content is DetailPane pane && pane.Item.Id == direct.Item.Id,
            "直接播放模式仍可用 I 进入版本、声轨与字幕选择");
        Click(main.Back);
        Click(main.OpenSettings);
        options = (SettingsPane)main.SubPage.Content!;
        options.DirectMovie.IsChecked = false;
        Click(options.Save);
        await CheckPageMemoryAsync(main);
        await ReplayChecksAsync(main);
        await CheckSeriesChoicesAsync(main);
        await MiniPlayerAsync(main);
        main.Close();
    }
}
