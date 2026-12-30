using System.Net.WebSockets;
using System.Text.Json;
using Lumora.Windows.Server;

namespace Lumora.Windows.Together;

/// <summary>只在本次观影期间持有房主恢复凭据、成员与最近的消息，离开后清空。</summary>
internal sealed class RoomSession : IAsyncDisposable
{
    private readonly LibraryClient _client;
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _initial = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<RoomMessage> _messages = [];
    private readonly Dictionary<string, string> _feedback = [];
    private RoomSocket? _connection;
    private Task _loop = Task.CompletedTask;
    private Task? _closing;
    private string? _resume;
    private long _lastChat = -1000;
    private long _lastFeedback = -1000;
    private long _lastSent = -1000;
    private long _received;
    private long _seq;
    private long _lost;
    private bool _leaving;
    private string? _reported;
    public RoomState? State { get; private set; }
    public IReadOnlyList<RoomMessage> Messages => _messages;
    public IReadOnlyDictionary<string, string> Statuses => _feedback;
    public string Invitation => State is { } state ? RoomLink.Invite(_client.Address, state.Code) : "";
    public bool Hosting => _resume != null && State?.Hosting == true;
    public bool Reconnecting => _lost != 0;
    public bool Active => State != null && !Reconnecting && !_leaving;
    public string? EndReason { get; private set; }
    public int? Ping => _connection?.RoundTrip;
    public event Action? Changed;
    public event Action<RoomMessage>? Chatted;
    public event Action<string>? Notice;
    public event Action<string>? Closed;
    internal long Sequence => _seq;
    internal string? Reported => _reported;

    private RoomSession(LibraryClient client) => _client = client;

    public static Task<RoomSession> CreateAsync(LibraryClient client, RoomTimeline timeline, CancellationToken ct)
    {
        if (!timeline.Valid) throw new LibraryException("当前影片信息不完整，暂时无法创建房间。");
        return OpenAsync(client, new { action = "create", timeline = timeline with { Playing = false } }, ct);
    }

    public static Task<RoomSession> JoinAsync(LibraryClient client, string input, CancellationToken ct) =>
        OpenAsync(client, new { action = "join", code = RoomLink.Parse(client.Address, input) }, ct);

    private static async Task<RoomSession> OpenAsync(LibraryClient client, object first, CancellationToken ct)
    {
        var room = new RoomSession(client);
        room._loop = room.RunAsync(first);
        try
        {
            await room._initial.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
            if (room.State == null) throw new LibraryException(room.EndReason ?? "房间已结束。");
            return room;
        }
        catch (Exception ex)
        {
            await room.DisposeAsync();
            if (ex is TimeoutException) throw new LibraryException("房间连接超时，请确认服务器已支持一起看。");
            throw;
        }
    }

    private async Task RunAsync(object first)
    {
        var ct = _stop.Token;
        var attempt = 0;
        while (!ct.IsCancellationRequested && !_leaving)
        {
            using var socket = new RoomSocket();
            _connection = socket;
            try
            {
                var command = State == null ? first : new { action = "join", code = State.Code, resume = _resume };
                var remaining = Reconnecting ? 42000 - (Environment.TickCount64 - _lost) : 12000;
                if (remaining <= 0) { End("重连超时，已退出一起看。"); return; }
                await socket.RunAsync(_client, command, Receive, ct, (int)Math.Min(12000, remaining));
            }
            catch (LibraryException ex) { End(ex.Message); return; }
            catch (Exception ex)
            {
                if (_leaving || ct.IsCancellationRequested) return;
                if (ex is not (WebSocketException or OperationCanceledException or System.IO.IOException or
                    System.Net.Http.HttpRequestException or TimeoutException))
                {
                    End("无法处理房间信息，已退出一起看。");
                    return;
                }
                if (State == null)
                {
                    End(ex is WebSocketException ? "无法连接一起看，请检查拾光地址和 WebSocket 支持。" :
                        "无法加入房间，请检查网络或服务器版本。");
                    return;
                }
            }
            finally { _connection = null; }
            if (_leaving || State == null) return;
            if (!Reconnecting)
            {
                _lost = Environment.TickCount64;
                _feedback.Clear();
                _reported = null;
                attempt = 0;
                Changed?.Invoke();
            }
            if (Environment.TickCount64 - _lost > 37000)
            {
                End("重连超时，已退出一起看。");
                return;
            }
            try { await Task.Delay(600 << Math.Min(3, attempt++), ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    private void Receive(JsonElement packet)
    {
        if (_leaving || !packet.TryGetProperty("event", out var kind)) return;
        if (State != null && packet.TryGetProperty("code", out var code) && !code.ValueEquals(State.Code)) return;
        switch (kind.GetString())
        {
            case "state":
                var state = packet.Deserialize<RoomState>(RoomProtocol.Json);
                if (state?.Valid != true) throw new LibraryException("服务器返回了无效房间状态。");
                var resume = packet.TryGetProperty("resume", out var token) ? token.GetString() : null;
                if (state.Hosting != !string.IsNullOrWhiteSpace(resume) || (Hosting && !state.Hosting))
                    throw new LibraryException("房主身份校验未通过，请重新进入房间。");
                bool reset = Reconnecting || State?.Me != state.Me || State?.Owner?.Id != state.Owner?.Id;
                var isNewer = reset || state.Seq >= _seq;
                if (isNewer)
                {
                    if (reset || state.Seq != _seq) _reported = null;
                    _seq = state.Seq;
                    _received = Environment.TickCount64;
                }
                else if (State != null) state = state with { Timeline = State.Timeline, Seq = _seq };
                if (reset || State?.Timeline.Item != state.Timeline.Item) _feedback.Clear();
                foreach (var id in _feedback.Keys.Where(id => !state.Members.Any(m => m.Id == id)).ToArray())
                    _feedback.Remove(id);
                _lost = 0;
                State = state;
                _resume = resume;
                _initial.TrySetResult();
                Changed?.Invoke();
                break;
            case "feedback" when Hosting && State != null && Active:
                var sender = packet.GetProperty("sender").GetString();
                string? status = packet.GetProperty("status").GetString();
                if (sender == null || !State.Members.Any(m => m.Id == sender && !m.Host) ||
                    packet.GetProperty("seq").GetInt64() != _seq ||
                    status is not ("playing" or "ready" or "waiting" or "blocked" or "aligning")) break;
                if (_feedback.GetValueOrDefault(sender) == status) break;
                _feedback[sender] = status;
                Changed?.Invoke();
                break;
            case "chat" when Active:
                var chat = packet.Deserialize<RoomMessage>(RoomProtocol.Json);
                if (chat?.Text is not { Length: > 0 and <= 400 } || chat.Sender == null) break;
                if (_messages.Count >= 80) _messages.RemoveAt(0);
                _messages.Add(chat);
                Chatted?.Invoke(chat);
                break;
            case "error":
            case "closed":
                var message = packet.GetProperty("message").GetString() ?? "房间不可用。";
                if (!Active || kind.ValueEquals("closed")) throw new LibraryException(message);
                Notice?.Invoke(message);
                break;
        }
    }

    public double Position(long now) => State?.Timeline.Project(now - _received + Math.Clamp((Ping ?? 0) * .5, 0, 300)) ?? 0;

    public bool Sync(RoomTimeline timeline, bool force = false)
    {
        long now = Environment.TickCount64;
        if (!Active || !Hosting || State == null || !timeline.Valid || (!force && now - _lastSent < 200)) return false;
        var current = State.Timeline;
        if (!force && current.Item == timeline.Item && current.Playing == timeline.Playing && current.Rate == timeline.Rate
            && Math.Abs(timeline.Position - current.Project(now - _received)) < (timeline.Playing ? .24 : .055)
            && (!timeline.Playing || now - _lastSent < 5000)) return false;
        if (_connection?.Send(new { action = "sync", code = State.Code, timeline, seq = _seq + 1 }) != true) return false;
        // 网页只在状态变化或新的暂停位置重报就绪。切片、暂停、重新开播时必须丢弃旧反馈。
        bool reset = !timeline.Playing || current.Item != timeline.Item || current.Playing != timeline.Playing;
        if (reset) _feedback.Clear();
        _lastSent = _received = now;
        State = State with { Timeline = timeline, Seq = ++_seq };
        if (reset) Changed?.Invoke();
        return true;
    }

    public void Report(string status)
    {
        long now = Environment.TickCount64;
        if (Hosting || State is not { Feedback: true, Owner: not null } || !Active ||
            now - _lastFeedback < 350 || (status == _reported && now - _lastFeedback < 12000)) return;
        if (_connection?.Send(new { action = "feedback", code = State.Code, seq = _seq, status }) != true) return;
        _lastFeedback = now;
        _reported = status;
    }

    public bool Chat(string text)
    {
        text = text.Trim();
        if (!Active || text.Length is 0 or > 200 || Environment.TickCount64 - _lastChat < 650) return false;
        if (_connection?.Send(new { action = "chat", code = State!.Code, text }) != true) return false;
        _lastChat = Environment.TickCount64;
        return true;
    }

    public bool Remove(string id) => Hosting && Active && State!.Members.Any(m => m.Id == id && !m.Host) &&
        _connection?.Send(new { action = "remove", code = State.Code, member = id }) == true;

    internal void Disconnect() => _connection?.Abort();

    private void End(string reason)
    {
        if (_leaving) return;
        EndReason = reason;
        Clear();
        _initial.TrySetException(new LibraryException(reason));
        Closed?.Invoke(reason);
    }

    private void Clear()
    {
        State = null;
        _resume = null;
        _lost = 0;
        _messages.Clear();
        _feedback.Clear();
    }

    public ValueTask DisposeAsync() => new(_closing ??= LeaveAsync());

    private async Task LeaveAsync()
    {
        _leaving = true;
        if (State != null && _connection is { } socket && !Reconnecting)
            await socket.LeaveAsync(State.Code);
        _stop.Cancel();
        try { await _loop; }
        finally { Clear(); _stop.Dispose(); }
    }
}
