using System.IO;
using System.Net.WebSockets;
using System.Text.Json;
using Lumora.Windows.Server;

namespace Lumora.Windows.Together;

/// <summary>每次连接独立收发，所有调用在窗口线程串行发起，重连不重放旧控制或聊天。</summary>
internal sealed class RoomSocket : IDisposable
{
    private readonly ClientWebSocket _socket = new();
    private readonly SemaphoreSlim _writer = new(1);
    private readonly CancellationTokenSource _end = new();
    private int _sending;
    private string _ping = "";
    private long _sentAt;
    internal int? RoundTrip { get; private set; }

    public async Task RunAsync(LibraryClient client, object first, Action<JsonElement> onEvent,
        CancellationToken stop, int handshakeMs)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop, _end.Token);
        var token = lifetime.Token;
        using var handshake = CancellationTokenSource.CreateLinkedTokenSource(token);
        handshake.CancelAfter(handshakeMs);
        await client.ConnectRoomAsync(_socket, handshake.Token);
        await WriteAsync(RoomProtocol.Command(first), handshake.Token);
        var heartbeat = HeartbeatAsync(token);
        try
        {
            var block = new byte[8192];
            var accepted = false;
            using var data = new MemoryStream();
            while (true)
            {
                var receiveToken = accepted ? token : handshake.Token;
                data.SetLength(0);
                while (true)
                {
                    var part = await _socket.ReceiveAsync(block.AsMemory(), receiveToken);
                    if (_socket.CloseStatus == WebSocketCloseStatus.PolicyViolation)
                        throw new LibraryException("登录已失效，请重新登录拾光。");
                    if (part.MessageType != WebSocketMessageType.Text || data.Length + part.Count > 4 * 1024 * 1024)
                        throw new WebSocketException("一起看连接已断开");
                    data.Write(block, 0, part.Count);
                    if (part.EndOfMessage) break;
                }
                using var doc = JsonDocument.Parse(data.GetBuffer().AsMemory(0, (int)data.Length));
                var frame = doc.RootElement;
                if (frame.ValueKind != JsonValueKind.Object || !frame.TryGetProperty("MessageType", out var type)) continue;
                if (type.ValueEquals("KeepAlive") && frame.TryGetProperty("MessageId", out var id) && id.ValueEquals(_ping))
                {
                    var ms = Environment.TickCount64 - _sentAt;
                    if (ms is >= 0 and < 20000) RoundTrip = (int)ms;
                    _ping = "";
                }
                if (!type.ValueEquals("WatchParty") || !frame.TryGetProperty("Data", out var payload)) continue;
                if (payload.ValueKind != JsonValueKind.Object || data.Length > 64 * 1024) continue;
                onEvent(payload);
                if (!accepted && payload.TryGetProperty("event", out var kind) && kind.ValueEquals("state"))
                {
                    accepted = true;
                    handshake.CancelAfter(Timeout.Infinite);
                }
                token.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            lifetime.Cancel();
            await heartbeat;
        }
    }

    private async Task HeartbeatAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                _sentAt = Environment.TickCount64;
                _ping = _sentAt.ToString(System.Globalization.CultureInfo.InvariantCulture);
                await WriteAsync(JsonSerializer.SerializeToUtf8Bytes(new { MessageType = "Ping", MessageId = _ping }), ct);
                await Task.Delay(10000, ct);
                if (_ping.Length > 0) { Abort(); return; }
            }
        }
        catch (Exception) { if (!ct.IsCancellationRequested) Abort(); }
    }

    private async Task WriteAsync(byte[] frame, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        await _writer.WaitAsync(limit.Token);
        try { await _socket.SendAsync(frame.AsMemory(), WebSocketMessageType.Text, true, limit.Token); }
        finally { _writer.Release(); }
    }

    internal bool Send(object command)
    {
        if (_socket.State != WebSocketState.Open || _sending >= 12 || _end.IsCancellationRequested) return false;
        _ = PostAsync(command);
        return true;
    }

    private async Task PostAsync(object command)
    {
        _sending++;
        try { await WriteAsync(RoomProtocol.Command(command), _end.Token); }
        catch (Exception) { if (!_end.IsCancellationRequested) Abort(); }
        finally { _sending--; }
    }

    internal async Task LeaveAsync(string code)
    {
        if (_socket.State != WebSocketState.Open) return;
        using var limit = new CancellationTokenSource(1500);
        try
        {
            await WriteAsync(RoomProtocol.Command(new { action = "leave", code }), limit.Token);
            await _writer.WaitAsync(limit.Token);
            try { await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", limit.Token); }
            finally { _writer.Release(); }
        }
        catch (Exception) { /* 断线时由服务器回收房间席位。 */ }
    }

    internal void Abort()
    {
        if (_end.IsCancellationRequested) return;
        _end.Cancel();
        _socket.Abort();
    }

    public void Dispose()
    {
        Abort();
        _socket.Dispose();
        _end.Dispose();
    }
}
