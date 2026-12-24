using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;

namespace Rewind.Pc;

internal sealed class RelayLink : GameLink
{
    private static readonly TimeSpan TransferTimeout = TimeSpan.FromSeconds(10);
    private const int MaxMessage = SharedCheatProtocol.PacketSize;

    private readonly ClientWebSocket socket;
    private readonly CancellationTokenSource lifetime;
    private readonly Channel<byte[]> incoming = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(32)
    {
        SingleWriter = true,
        SingleReader = true,
    });
    private readonly byte[] sendBuffer = new byte[MaxMessage];
    private readonly Task receiveTask;

    private RelayLink(ClientWebSocket socket, CancellationToken token)
    {
        this.socket = socket;
        lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        receiveTask = ReceiveLoop();
    }

    public static RelayLink Open(RelayRoom room, Action<string> showCode, CancellationToken token)
    {
        var path = room.Host
            ? $"v1/netplay/host?gameId={Uri.EscapeDataString(room.GameId)}&gameTitle={Uri.EscapeDataString(room.GameTitle)}"
            : $"v1/netplay/rooms/{room.Code}";
        if (room.Host && room.CheatSummary.Length > 0)
            path += $"&cheatSummary={Uri.EscapeDataString(room.CheatSummary)}";
        var http = new Uri(room.Account.Server, path);
        var endpoint = new UriBuilder(http) { Scheme = http.Scheme == "https" ? "wss" : "ws", Port = http.Port }.Uri;
        var socket = new ClientWebSocket();
        socket.Options.CollectHttpResponseDetails = true;
        socket.Options.SetRequestHeader("Authorization", "Bearer " + room.Account.Session);
        try
        {
            using (var timeout = Timeout(token, TimeSpan.FromSeconds(12)))
                socket.ConnectAsync(endpoint, timeout.Token).GetAwaiter().GetResult();

            using var wait = Timeout(token, TimeSpan.FromMinutes(5.25));
            if (room.Host)
            {
                var announcement = ReadControl(socket, wait.Token);
                if (!announcement.StartsWith("room:", StringComparison.Ordinal) ||
                    !RoomCode.IsValid(announcement[5..]))
                    throw new InvalidDataException("中继服务器返回了无效的房间码。");
                showCode(announcement[5..]);
            }
            if (ReadControl(socket, wait.Token) != "ready")
                throw new InvalidDataException("中继服务器没有确认双方已进入房间。");
            return new RelayLink(socket, token);
        }
        catch (WebSocketException error)
        {
            var status = socket.HttpStatusCode;
            socket.Dispose();
            if (status == HttpStatusCode.Unauthorized)
                throw new CloudAuthException("账号会话已失效，请重新登录。");
            var message = status switch
            {
                HttpStatusCode.BadRequest => "房间信息无效，请刷新游戏库后重试。",
                HttpStatusCode.NotFound when room.Host => "此后端未提供联机大厅，请更新 Rewind 后端。",
                HttpStatusCode.NotFound => "房间不存在或已关闭，请刷新联机大厅。",
                HttpStatusCode.Conflict => "房间已满，或该账号已在一个房间中。",
                 HttpStatusCode.ServiceUnavailable => "中继服务器已满，请稍后重试。",
                _ => "无法连接中继。请检查服务器地址和 WebSocket 代理配置。",
            };
            throw new IOException(message, error);
        }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        {
            socket.Dispose();
            throw new IOException("连接中继或等待对方加入超时。", error);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static string ReadControl(ClientWebSocket socket, CancellationToken token)
    {
        var (kind, payload) = Receive(socket, token).GetAwaiter().GetResult();
        if (kind != WebSocketMessageType.Text)
            throw new InvalidDataException("中继服务器返回了无效的房间状态。");
        return Encoding.UTF8.GetString(payload);
    }

    private async Task ReceiveLoop()
    {
        Exception? failure = null;
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                var (kind, data) = await Receive(socket, lifetime.Token).ConfigureAwait(false);
                if (kind != WebSocketMessageType.Binary)
                    throw new InvalidDataException("中继服务器返回了无效的联机数据。");
                await incoming.Writer.WriteAsync(data, lifetime.Token).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is WebSocketException or IOException or InvalidDataException or OperationCanceledException ||
            error is ObjectDisposedException && lifetime.IsCancellationRequested)
        {
            failure = error;
        }
        finally
        {
            incoming.Writer.TryComplete(failure);
        }
    }

    private static async Task<(WebSocketMessageType Kind, byte[] Payload)> Receive(ClientWebSocket socket, CancellationToken token)
    {
        var buffer = new byte[MaxMessage];
        var count = 0;
        while (count < buffer.Length)
        {
            var part = await socket.ReceiveAsync(buffer.AsMemory(count), token).ConfigureAwait(false);
            if (part.MessageType == WebSocketMessageType.Close)
                throw new IOException(socket.CloseStatusDescription == "room expired"
                    ? "房间等待超时，请重新创建。" : "中继房间已关闭。");
            count += part.Count;
            if (part.EndOfMessage)
                return (part.MessageType, buffer[..count]);
        }
        throw new InvalidDataException("中继服务器返回的联机消息过长。");
    }

    protected override bool TryRead(Span<byte> data)
    {
        if (incoming.Reader.TryRead(out var packet))
        {
            CopyPacket(packet, data);
            return true;
        }
        if (!incoming.Reader.Completion.IsCompleted)
            return false;
        Read(data);
        return true;
    }

    protected override void Read(Span<byte> data)
    {
        using var timeout = Timeout(lifetime.Token, TransferTimeout);
        var offset = 0;
        while (offset < data.Length)
        {
            byte[] packet;
            try
            {
                packet = incoming.Reader.ReadAsync(timeout.Token).AsTask().GetAwaiter().GetResult();
            }
            catch (ChannelClosedException error)
            {
                throw ConnectionLost(error);
            }
            catch (OperationCanceledException error) when (!lifetime.IsCancellationRequested)
            {
                throw ConnectionLost(error);
            }
            if (packet.Length > data.Length - offset)
                throw new InvalidDataException("中继消息与当前联机协议不匹配。");
            packet.CopyTo(data[offset..]);
            offset += packet.Length;
            if (offset < data.Length && data.Length <= 37)
                throw new InvalidDataException("中继消息与当前联机协议不匹配。");
        }
    }

    private static void CopyPacket(byte[] source, Span<byte> destination)
    {
        if (source.Length != destination.Length)
            throw new InvalidDataException("中继消息与当前联机协议不匹配。");
        source.CopyTo(destination);
    }

    protected override void Write(ReadOnlySpan<byte> data)
    {
        data.CopyTo(sendBuffer);
        if (data.Length == SharedCheatProtocol.PacketSize)
        {
            // Keep every relayed frame within the legacy 6/32/37-byte
            // envelope so shared cheats also work with older servers.
            // 25 * 32 + 864 * 37 = 32768.
            for (var offset = 0; offset < sendBuffer.Length;)
            {
                var size = offset < 25 * 32 ? 32 : 37;
                SendPacket(offset, size);
                offset += size;
            }
            return;
        }
        SendPacket(0, data.Length);
    }

    private void SendPacket(int offset, int length)
    {
        using var timeout = Timeout(lifetime.Token, TransferTimeout);
        try
        {
            socket.SendAsync(sendBuffer.AsMemory(offset, length), WebSocketMessageType.Binary,
                endOfMessage: true, timeout.Token).AsTask().GetAwaiter().GetResult();
        }
        catch (WebSocketException error)
        {
            throw ConnectionLost(error);
        }
        catch (OperationCanceledException error) when (!lifetime.IsCancellationRequested)
        {
            throw ConnectionLost(error);
        }
    }

    private static CancellationTokenSource Timeout(CancellationToken token, TimeSpan duration)
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(duration);
        return deadline;
    }

    public override void Dispose()
    {
        lifetime.Cancel();
        socket.Abort();
        receiveTask.GetAwaiter().GetResult();
        socket.Dispose();
        lifetime.Dispose();
    }
}

internal static class RoomCode
{
    public static bool IsValid(string code) => code.Length == 16 &&
        code.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');
}
