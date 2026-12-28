using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace Rewind.Pc;

internal abstract partial class GameLink
{
    // RWC1 control envelope supported by existing HTTP/WebSocket relays.
    // Subtype 1 at byte 7 distinguishes snapshots from cheat configuration (0).
    private static ReadOnlySpan<byte> SnapshotTag => "RWC1SYN\u0001"u8;
    private const int HeaderSize = 56;
    private const int PayloadSize = SharedCheatProtocol.PacketSize - HeaderSize;
    private const int MaxSnapshot = 64 * 1024 * 1024;

    // Both peers vote, including when the guest rejected a snapshot. A negative
    // vote must be visible on both ends before either side starts the next tick.
    public bool StateMatches(uint frame, byte[]? state)
    {
        Span<byte> local = stackalloc byte[37];
        Span<byte> remote = stackalloc byte[37];
        local.Clear();
        local[0] = state is null ? (byte)0 : (byte)1;
        BinaryPrimitives.WriteUInt32LittleEndian(local[1..], frame);
        if (state is not null)
            SHA256.HashData(state, local[5..]);
        Exchange(local, remote);
        if (remote[0] > 1 || BinaryPrimitives.ReadUInt32LittleEndian(remote[1..]) != frame)
            throw new InvalidDataException("联机状态校验帧序号不匹配。");
        return state is not null && local.SequenceEqual(remote);
    }

    public void SendSnapshot(uint frame, ReadOnlySpan<byte> state)
    {
        ValidateSize(state.Length);
        ReadOnlySpan<byte> payload = state;
        if (state.Length > PayloadSize)
        {
            var compressed = new byte[state.Length - 1];
            if (BrotliEncoder.TryCompress(state, compressed, out int size, quality: 1, window: 20))
                payload = compressed.AsSpan(0, size);
        }

        var packet = new byte[SharedCheatProtocol.PacketSize];
        SnapshotTag.CopyTo(packet);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8), frame);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(12), state.Length);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(16), payload.Length);
        SHA256.HashData(state, packet.AsSpan(24, 32));
        for (int offset = 0; offset < payload.Length; offset += PayloadSize)
        {
            BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(20), offset);
            int count = Math.Min(PayloadSize, payload.Length - offset);
            payload.Slice(offset, count).CopyTo(packet.AsSpan(HeaderSize));
            packet.AsSpan(HeaderSize + count).Clear();
            Write(packet);
        }
    }

    public byte[]? ReceiveSnapshot(uint frame, int expectedSize)
    {
        ValidateSize(expectedSize);
        var packet = new byte[SharedCheatProtocol.PacketSize];
        Read(packet);
        int length = BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(16));
        if (BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(12)) != expectedSize ||
            length <= 0 || length > expectedSize)
            throw new InvalidDataException("房主存档大小与当前核心不匹配。");

        // Allocate only within the size reported by our own core. A shorter
        // payload denotes Brotli. All chunks must refer to the same checkpoint.
        var data = new byte[length];
        var digest = packet.AsSpan(24, 32).ToArray();
        for (int offset = 0; offset < length; offset += PayloadSize)
        {
            if (offset != 0) Read(packet);
            if (!packet.AsSpan(0, 8).SequenceEqual(SnapshotTag) ||
                BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(8)) != frame ||
                BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(12)) != expectedSize ||
                BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(16)) != length ||
                BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(20)) != offset ||
                !packet.AsSpan(24, 32).SequenceEqual(digest))
                throw new InvalidDataException("联机存档分包顺序或内容不匹配。");
            packet.AsSpan(HeaderSize, Math.Min(PayloadSize, length - offset)).CopyTo(data.AsSpan(offset));
        }

        if (length != expectedSize)
        {
            var decoded = new byte[expectedSize];
            if (!BrotliDecoder.TryDecompress(data, decoded, out var written) || written != expectedSize)
                return null;
            data = decoded;
        }
        return SHA256.HashData(data).AsSpan().SequenceEqual(digest) ? data : null;
    }

    private static void ValidateSize(int size)
    {
        if (size is <= 0 or > MaxSnapshot)
            throw new InvalidDataException("当前核心的存档大小超出联机同步范围。");
    }
}
