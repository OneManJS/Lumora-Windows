using System.Net.Http;
using System.Threading.Channels;

namespace Lumora.Windows.Server;

internal sealed record Sample(double Position, double Duration, bool Paused, double Rate,
    int Volume, bool Muted, int? Audio, int? Subtitle, int SubtitleOffset = 0,
    string SleepTimerMode = "None", DateTimeOffset? SleepTimerEndTime = null)
{
    internal bool ShouldSend(Sample? previous, Sample? sent, long elapsed)
    {
        if (previous == null || sent == null || elapsed >= 5000 || Paused != sent.Paused || Rate != sent.Rate ||
            Math.Abs(Position - previous.Position) > 2 || Audio != sent.Audio || Subtitle != sent.Subtitle ||
            SleepTimerMode != sent.SleepTimerMode || SleepTimerEndTime != sent.SleepTimerEndTime) return true;
        // 连续拖动音量或逐帧时合并上报。始终和上次提交的样本比，避免最后一次细调丢失。
        return elapsed >= 350 && (Volume != sent.Volume || Muted != sent.Muted ||
            SubtitleOffset != sent.SubtitleOffset || Paused && Math.Abs(Position - sent.Position) > .001);
    }
}

/// <summary>首次出帧才上报。网络慢时仅保留最新采样，停止事件排在最后，重试沿用原序号。</summary>
internal sealed class PlaybackReporter(LibraryClient client, PlaybackTarget target, Task? previous = null)
{
    private readonly Channel<Sample> _progress = Channel.CreateBounded<Sample>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private Task? _consumer;
    private Sample? _last;
    private bool _stopped;
    private bool _completed;
    private bool _failed;
    private int _sequence;
    public bool Healthy { get; private set; } = true;

    public void Record(Sample sample, bool send)
    {
        if (_stopped || !double.IsFinite(sample.Position) || sample.Position < 0) return;
        _last = sample;
        if (_consumer == null) _consumer = ConsumeAsync(sample);
        else if (send) _progress.Writer.TryWrite(sample);
    }

    public Task StopAsync(bool completed, bool failed = false)
    {
        if (!_stopped)
        {
            _stopped = true;
            _completed = completed && !failed;
            _failed = failed;
            _progress.Writer.TryComplete();
        }
        return _consumer ?? previous ?? Task.CompletedTask;
    }

    private async Task ConsumeAsync(Sample first)
    {
        // 先出画面，再排队上报。上集停止落库前，当前集只保留首次和最新采样。
        if (previous != null) await previous;
        await SendAsync("", first);
        await foreach (var sample in _progress.Reader.ReadAllAsync())
            if (!_stopped) await SendAsync("/Progress", sample);
        await SendAsync("/Stopped", _last!, _completed);
    }

    private async Task SendAsync(string suffix, Sample sample, bool ended = false)
    {
        var payload = new
        {
            ItemId = target.ItemId,
            MediaSourceId = target.SourceId,
            PlaySessionId = target.SessionId,
            EventSequence = ++_sequence,
            PositionTicks = Ticks(sample.Position),
            RunTimeTicks = Ticks(sample.Duration),
            IsPaused = sample.Paused,
            PlaybackRate = sample.Rate,
            VolumeLevel = sample.Volume,
            IsMuted = sample.Muted,
            AudioStreamIndex = sample.Audio,
            SubtitleStreamIndex = sample.Subtitle,
            sample.SubtitleOffset,
            sample.SleepTimerMode,
            sample.SleepTimerEndTime,
            PlayMethod = "DirectPlay",
            PlayedToCompletion = ended,
            Failed = suffix == "/Stopped" && _failed
        };
        for (int i = 0; i < (suffix == "/Stopped" ? 2 : 1); i++)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await client.WriteAsync(HttpMethod.Post, "Sessions/Playing" + suffix, payload, timeout.Token);
                Healthy = true;
                return;
            }
            catch (Exception ex) when (ex is HttpRequestException or LibraryException or OperationCanceledException)
            {
                Healthy = false;
                if (ex is LibraryException { Status: < System.Net.HttpStatusCode.InternalServerError }) return;
            }
        }
    }

    private static long Ticks(double value) => double.IsFinite(value) && value is > 0 and < 1e10
        ? (long)Math.Round(value * TimeSpan.TicksPerSecond) : 0;
}
