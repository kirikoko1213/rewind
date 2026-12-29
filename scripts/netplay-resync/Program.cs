using System.IO;
using System.Net;
using Rewind.Pc;

var host = args[0] == "host";
var path = args[1];
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
var token = timeout.Token;
GameLink Open()
{
    if (args[2] != "relay")
        return LanLink.Open(new LanRoom(host, IPAddress.Loopback, int.Parse(args[2])), token);
    if (!OnlineAccount.BaseUri.IsLoopback || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("REWIND_DATA_DIR")))
        throw new InvalidOperationException("Use an isolated local test server and data directory.");
    var account = OnlineAccount.SignIn("test_" + Guid.NewGuid().ToString("N")[..12],
        Guid.NewGuid().ToString("N"), true, token).GetAwaiter().GetResult();
    var room = new RelayRoom(host, account, host ? null : args[3], new string('a', 64), "Test");
    return RelayLink.Open(room, code => Console.WriteLine("CODE=" + code), token);
}

using var game = LanGame.Prepare(path, token);
using var link = Open();
link.MatchContent(host, game.Fingerprint);

// Exercise both compressed multi-packet snapshots and incompressible data.
foreach (int randomBytes in new[] { 80000, 200000 })
{
    byte[] payload = new byte[200000];
    new Random(101).NextBytes(payload.AsSpan(0, randomBytes));
    if (host) link.SendSnapshot(0, payload);
    else if (!payload.AsSpan().SequenceEqual(link.ReceiveSnapshot(0, payload.Length)))
        throw new InvalidDataException("Snapshot round trip failed");
}

EmulatorCore.SetNetplay(true);
using var core = EmulatorCore.Load(game.ContentPath, game.CoreDataDirectory);
using var pipeline = new FramePipeline(core.Info, false, true);
void Diverge()
{
    if (core.IsArcade)
    {
        var ram = core.CaptureSyncState()!;
        if (!core.WriteArcadeMemory(0, [(byte)(ram[0] ^ 1)])) throw new Exception("No test RAM");
    }
    else pipeline.Step(1, 0, new short[core.Info.AudioCapacity], false);
}

if (!host) Diverge();
var recovered = new List<uint>();
var rollback = new RollbackSession(core, link, host, (frame, p1, p2, audio, show) =>
{
    var count = pipeline.Step(p1, p2, audio, show);
    if (!host && frame is 299 or 1799) Diverge();
    return count;
}, null, (frame, done) =>
{
    if (done) recovered.Add(frame);
});

for (int frame = 0; frame < 2400; frame++)
    rollback.Advance((ushort)(frame % 31 < 3 ? 8 : 0));
Console.WriteLine($"{args[0]} recovered at {string.Join(",", recovered)}");
if (!recovered.SequenceEqual(new uint[] { 0, 300, 1800 }))
    throw new Exception("Unexpected recovery sequence");
Console.WriteLine("PASS 2400");

// Force the first verification to fail, then force every verification to fail.
foreach (int failures in new[] { 1, 3 })
{
    using var peer = new RejectingGuest(failures);
    try
    {
        _ = new RollbackSession(core, peer, true, (_, _, _, _, _) => 0, null);
        if (failures == 3 || peer.Attempts != 2) throw new Exception("Incorrect retry count");
    }
    catch (InvalidDataException) when (failures == 3 && peer.Attempts == 3) { }
}
using (var corrupt = new CorruptPacket())
{
    corrupt.SendSnapshot(300, new byte[8192]);
    if (corrupt.ReceiveSnapshot(300, 8192) != null)
        throw new Exception("Accepted a corrupted payload");
    try
    {
        corrupt.ReceiveSnapshot(600, 8192);
        throw new Exception("Accepted a stale snapshot");
    }
    catch (InvalidDataException) { }
}
Console.WriteLine("PASS retries, failure limit, corrupt and stale snapshots");

abstract class TestLink : GameLink
{
    protected override bool TryRead(Span<byte> data) => throw new NotSupportedException();
    public override void Dispose() { }
}

sealed class RejectingGuest(int failures) : TestLink
{
    public int Attempts { get; private set; } = -1;
    private byte[] vote = [];
    protected override void Write(ReadOnlySpan<byte> data)
    {
        if (data.Length == 37) vote = data.ToArray();
    }
    protected override void Read(Span<byte> data)
    {
        vote.CopyTo(data);
        if (++Attempts == 0) data[5] ^= 1;
        else if (Attempts <= failures) data[0] = 0;
    }
}

sealed class CorruptPacket : TestLink
{
    private byte[] packet = [];
    protected override void Write(ReadOnlySpan<byte> data) => packet = data.ToArray();
    protected override void Read(Span<byte> data)
    {
        packet.CopyTo(data);
        data[100] ^= 1;
    }
}
