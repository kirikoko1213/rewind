using System.IO;
using System.Net;
using System.Net.Sockets;

namespace Rewind.Pc;

internal abstract record GameRoom(bool Host)
{
    public string PlayerLabel => Host ? "1P" : "2P";
}

internal sealed record LanRoom(bool Host, IPAddress Address, int Port) : GameRoom(Host)
{
    public string Endpoint => $"{Address}:{Port}";
}

internal sealed class LanLink : GameLink
{
    private readonly TcpClient client;
    private readonly Socket socket;
    private readonly NetworkStream stream;
    private readonly CancellationTokenRegistration cancellation;

    private LanLink(TcpClient client, CancellationToken token)
    {
        this.client = client;
        socket = client.Client;
        client.NoDelay = true;
        client.ReceiveTimeout = client.SendTimeout = 10000;
        stream = client.GetStream();
        cancellation = token.Register(static value => ((TcpClient)value!).Dispose(), client);
    }

    public static LanLink Open(LanRoom room, CancellationToken token)
    {
        TcpClient client;
        if (room.Host)
        {
            var listener = new TcpListener(room.Address, room.Port);
            listener.Start(1);
            try
            {
                client = listener.AcceptTcpClientAsync(token).AsTask().GetAwaiter().GetResult();
            }
            finally
            {
                listener.Stop();
            }
        }
        else
        {
            client = new TcpClient(AddressFamily.InterNetwork);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                client.ConnectAsync(room.Address, room.Port, timeout.Token).AsTask().GetAwaiter().GetResult();
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        try
        {
            return new LanLink(client, token);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    protected override bool TryRead(Span<byte> data)
    {
        try
        {
            if (socket.Available < data.Length && !(socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0))
                return false;
        }
        catch (SocketException error)
        {
            throw ConnectionLost(error);
        }
        Read(data);
        return true;
    }

    protected override void Write(ReadOnlySpan<byte> data)
    {
        try
        {
            stream.Write(data);
        }
        catch (IOException error)
        {
            throw ConnectionLost(error);
        }
    }

    protected override void Read(Span<byte> data)
    {
        try
        {
            stream.ReadExactly(data);
        }
        catch (IOException error)
        {
            throw ConnectionLost(error);
        }
    }

    public override void Dispose()
    {
        cancellation.Dispose();
        client.Dispose();
    }
}
