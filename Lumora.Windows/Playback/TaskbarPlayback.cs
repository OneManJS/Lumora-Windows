using System.Windows;
using System.Windows.Media;
using System.Windows.Shell;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private TaskbarPlayback? _taskbar;

    /// <summary>随当前播放窗口挂接和移除。所有按钮都复用播放器的控制路径。</summary>
    private sealed class TaskbarPlayback
    {
        private readonly Window _host;
        private readonly PlayerView _player;
        private readonly TaskbarItemInfo? _previous;
        private readonly TaskbarItemInfo _bar = new();
        private readonly ThumbButtonInfo _prev, _back, _toggle, _ahead, _next;
        private long _progressAt;
        private bool? _paused;
        private bool _disposed;

        private static readonly ImageSource Play = Icon("M6,3 L17,10 L6,17 Z");
        private static readonly ImageSource Pause = Icon("M5,3 H9 V17 H5 Z M12,3 H16 V17 H12 Z");
        private static readonly ImageSource Previous = Icon("M3,3 H6 V17 H3 Z M17,3 L7,10 L17,17 Z");
        private static readonly ImageSource Next = Icon("M14,3 H17 V17 H14 Z M3,3 L13,10 L3,17 Z");
        private static readonly ImageSource Rewind = Icon("M10,4 L2,10 L10,16 Z M18,4 L10,10 L18,16 Z");
        private static readonly ImageSource Forward = Icon("M2,4 L10,10 L2,16 Z M10,4 L18,10 L10,16 Z");

        private static ImageSource Icon(string shape)
        {
            // 同一套矢量图标兼顾深浅任务栏，保留统一的透明边距和居中基线。
            var drawing = new DrawingGroup();
            using (var dc = drawing.Open())
            {
                dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 20, 20));
                dc.DrawGeometry(Brushes.White, new Pen(Brushes.Black, .85)
                {
                    LineJoin = PenLineJoin.Round
                }, Geometry.Parse(shape));
            }
            var image = new DrawingImage(drawing);
            image.Freeze();
            return image;
        }

        internal TaskbarPlayback(Window host, PlayerView player)
        {
            _host = host;
            _player = player;
            _previous = host.TaskbarItemInfo;
            int step = player._input.Jump;
            _prev = Button(Previous, "上一项", () => player.RequestEpisode(-1));
            _back = Button(Rewind, $"后退 {step} 秒", () => player.Seek(-step, true));
            _toggle = Button(Pause, "暂停", () => player.PlayPause(player, new RoutedEventArgs()));
            _ahead = Button(Forward, $"前进 {step} 秒", () => player.Seek(step, true));
            _next = Button(Next, "下一项", () => player.RequestEpisode(1));
            host.TaskbarItemInfo = _bar;
            Waiting();
        }

        private bool Available => !_disposed && _host.IsEnabled && _host.TaskbarItemInfo == _bar &&
            _player._ready && !_player._stopping && !_player._switching && !_player.RoomLocked &&
            !_player.ControlsLocked && !_player._dragging && _player.Engine != null && _player.Controls.IsEnabled;

        private ThumbButtonInfo Button(ImageSource image, string label, Action act)
        {
            var button = new ThumbButtonInfo { Description = label, ImageSource = image, IsEnabled = false };
            button.Click += (_, _) =>
            {
                // 壳层消息可能晚于切集、关闭或房间权限变化。
                if (button.IsEnabled && Available) act();
            };
            _bar.ThumbButtonInfos.Add(button);
            return button;
        }

        internal void DisableActions()
        {
            foreach (var button in _bar.ThumbButtonInfos) Enable(button, false);
        }

        internal void Waiting(bool failed = false)
        {
            if (_disposed) return;
            DisableActions();
            _bar.ProgressState = failed ? TaskbarItemProgressState.Error : TaskbarItemProgressState.Indeterminate;
            _bar.ProgressValue = failed ? 1 : 0;
            _progressAt = 0;
        }

        private static void Enable(ThumbButtonInfo button, bool enabled)
        {
            if (button.IsEnabled != enabled) button.IsEnabled = enabled;
        }

        internal void Update(double position, double duration, bool paused, bool buffering)
        {
            if (_disposed || _player._switching) return;
            bool allow = Available;
            bool queue = allow && _player.Queue.Visibility == Visibility.Visible;
            Enable(_prev, queue && _player.PreviousItemButton.IsEnabled);
            Enable(_next, queue && _player.NextItemButton.IsEnabled);
            Enable(_toggle, allow);
            Enable(_back, allow && _player.Timeline.IsEnabled);
            Enable(_ahead, allow && _player.Timeline.IsEnabled);
            if (paused != _paused)
            {
                _paused = paused;
                _toggle.Description = paused ? "继续播放" : "暂停";
                _toggle.ImageSource = paused ? Play : Pause;
            }
            bool progress = double.IsFinite(position) && position >= 0 && double.IsFinite(duration) && duration > 0;
            var state = buffering ? TaskbarItemProgressState.Indeterminate : !progress ? TaskbarItemProgressState.None :
                paused ? TaskbarItemProgressState.Paused : TaskbarItemProgressState.Normal;
            bool changed = _bar.ProgressState != state;
            if (changed) _bar.ProgressState = state;
            // 防止界面的高频刷新引发等量的跨进程任务栏更新。暂停时跳转和状态变化立即反映。
            long now = Environment.TickCount64;
            if (!progress || !changed && !paused && now < _progressAt) return;
            double fraction = Math.Clamp(Math.Round(position / duration, 4), 0, 1);
            if (fraction != _bar.ProgressValue) _bar.ProgressValue = fraction;
            _progressAt = now + 500;
        }

        internal void Detach()
        {
            _disposed = true;
            if (_host.TaskbarItemInfo == _bar) _host.TaskbarItemInfo = _previous;
        }
    }
}
