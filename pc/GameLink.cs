using System.Buffers.Binary;
using System.IO;

namespace Rewind.Pc;

internal abstract class GameLink : IDisposable
{
    private const int InputSize = 6;

    public void MatchContent(bool host, ReadOnlySpan<byte> fingerprint)
    {
        Span<byte> local = stackalloc byte[37];
        "RWL2"u8.CopyTo(local);
        local[4] = host ? (byte)1 : (byte)2;
        fingerprint.CopyTo(local[5..]);
        Span<byte> remote = stackalloc byte[local.Length];
        Exchange(local, remote);
        if (!remote[..4].SequenceEqual(local[..4]) || remote[4] != (host ? 2 : 1))
            throw new InvalidDataException("双方的 Rewind 联机协议或房间角色不匹配。");
        if (!remote[5..].SequenceEqual(local[5..]))
            throw new InvalidDataException("双方的核心、ROM 集或 BIOS 文件不一致。请使用相同文件后重连。");
    }

    public void MatchState(uint frame, ReadOnlySpan<byte> fingerprint)
    {
        Span<byte> remote = stackalloc byte[32];
        Exchange(fingerprint, remote);
        if (!remote.SequenceEqual(fingerprint))
            throw new InvalidDataException($"第 {frame} 帧的模拟状态不一致，联机已结束。");
    }

    public CheatWrite[] ExchangeSharedCheats(bool host, bool cartridge, IReadOnlyList<CheatWrite>? hostWrites)
    {
        var outgoing = SharedCheatProtocol.Encode(cartridge, host ? hostWrites : null);
        var incoming = new byte[SharedCheatProtocol.PacketSize];
        Write(outgoing);
        Read(incoming);
        var received = SharedCheatProtocol.Decode(incoming, cartridge);
        if (host)
        {
            if (received.Length != 0)
                throw new InvalidDataException("加入者不能修改房主选择的联机金手指。");
            return [.. hostWrites ?? []];
        }
        if (received.Length == 0)
            throw new InvalidDataException("房主未发送联机金手指配置。");
        return received;
    }

    public void SendInput(uint frame, ushort buttons)
    {
        Span<byte> packet = stackalloc byte[InputSize];
        BinaryPrimitives.WriteUInt32LittleEndian(packet, frame);
        BinaryPrimitives.WriteUInt16LittleEndian(packet[4..], buttons);
        Write(packet);
    }

    public bool TryReceiveInput(uint frame, out ushort buttons)
    {
        Span<byte> packet = stackalloc byte[InputSize];
        if (!TryRead(packet))
        {
            buttons = 0;
            return false;
        }
        buttons = ReadInput(packet, frame);
        return true;
    }

    public ushort ReceiveInput(uint frame)
    {
        Span<byte> packet = stackalloc byte[InputSize];
        Read(packet);
        return ReadInput(packet, frame);
    }

    private static ushort ReadInput(ReadOnlySpan<byte> packet, uint frame)
    {
        if (BinaryPrimitives.ReadUInt32LittleEndian(packet) != frame)
            throw new InvalidDataException("双方帧序号不一致，联机已结束。");
        return BinaryPrimitives.ReadUInt16LittleEndian(packet[4..]);
    }

    private void Exchange(ReadOnlySpan<byte> local, Span<byte> remote)
    {
        Write(local);
        Read(remote);
    }

    protected abstract bool TryRead(Span<byte> data);
    protected abstract void Read(Span<byte> data);
    protected abstract void Write(ReadOnlySpan<byte> data);
    public abstract void Dispose();

    protected static IOException ConnectionLost(Exception error) =>
        new("联机已断开或对方响应超时。", error);
}
