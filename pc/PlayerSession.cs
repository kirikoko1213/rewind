using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;

namespace Rewind.Pc;

internal sealed class PlayerSession(string path, bool enableAudio, GameRoom? room = null, GameLink? preopenedLink = null, string? title = null, IReadOnlyList<CheatWrite>? cheats = null) : IDisposable
{
    internal enum StateCommand { Capture, Restore }

    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentQueue<StateCommand> stateCommands = new();
    private volatile FramePipeline? pipeline;
    private volatile bool ready;
    public FramePipeline? Pipeline => ready ? pipeline : null;
    public bool UseD3d { get; init; }
    public Task Shutdown { get; private set; } = Task.CompletedTask;
    public RawKeyboard? Keys { get; set; }
    private int player1;
    private int player2;
    private Task? execution;
    private volatile string status = "正在打开游戏…";

    public string Status => status;
    public bool IsOnline => room is not null;
    public Task Start() => execution = Task.Factory.StartNew(
        Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    public void SetInput(ushort first, ushort second)
    {
        Volatile.Write(ref player1, first);
        Volatile.Write(ref player2, second);
    }

    public void Request(StateCommand command)
    {
        if (!IsOnline)
            stateCommands.Enqueue(command);
    }

    private void Run()
    {
        if (room is not null)
            status = "正在准备联机游戏文件…";
        using var ownedLink = preopenedLink;
        // Lobby cancellation ends when the socket is handed to the player.
        // Bind it to this session until just before its owner disposes it.
        using var cancelRelay = ownedLink is RelayLink socket ? stop.Token.Register(socket.Abort) : default;
        using var game = room is null ? null : LanGame.Prepare(path, stop.Token);
        var link = room is null ? null : ownedLink ?? Connect(room, game!);
        using var connectedLink = ReferenceEquals(link, ownedLink) ? null : link;
        if (room is not null && ownedLink is not null)
        {
            status = "正在等待对方校验游戏文件…";
            ownedLink.MatchContent(room.Host, game!.Fingerprint);
        }
        var cartridge = string.Equals(Path.GetExtension(path), ".nes", StringComparison.OrdinalIgnoreCase);
        CheatWrite[]? sharedCheats = null;
        if (link is not null && room is RelayRoom { CheatSummary.Length: > 0 } relay)
        {
            status = "正在同步联机金手指…";
            sharedCheats = link.ExchangeSharedCheats(room.Host, cartridge, relay.SharedCheats);
        }
        stop.Token.ThrowIfCancellationRequested();
        status = "正在载入模拟器核心…";
        EmulatorCore.SetNetplay(link is not null);
        using var core = EmulatorCore.Load(game?.ContentPath ?? path, game?.CoreDataDirectory);
        IReadOnlyList<CheatWrite>? activeCheats = room is null ? cheats : sharedCheats;
        var fcCheats = cartridge ? activeCheats : null;
        if (fcCheats is { Count: > 0 })
        {
            var packed = new int[fcCheats.Count];
            for (var index = 0; index < fcCheats.Count; index++)
            {
                var write = fcCheats[index];
                if (!write.IsFc)
                    throw new InvalidDataException("该金手指不适用于 FC 游戏。");
                packed[index] = (write.Address << 8) | write.Value;
            }
            if (!core.SetFcCheats(packed))
                throw new InvalidDataException("金手指包含无效的 FC 内存地址。");
        }
        var arcadeCheats = cartridge ? null : activeCheats;
        var video = core.Info;
        var frames = new FramePipeline(video, UseD3d, IsOnline);
        pipeline = frames;
        using var interrupt = stop.Token.Register(frames.Stop);
        var samples = new short[video.AudioCapacity];
        status = "正在初始化音频…";
        using var audio = enableAudio ? new SdlAudio((int)Math.Round(video.SampleRate)) : null;
        var displayTitle = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(path) : title;
        var playing = audio?.Available == true ? displayTitle : $"{displayTitle} · 音频设备不可用";
        if (room is not null)
            playing = $"{playing} · 联机 {room.PlayerLabel}";
        if (activeCheats is { Count: > 0 })
            playing = room is null
                ? $"{playing} · 金手指 {activeCheats.Count} 项"
                : $"{playing} · 娱乐模式 · 金手指 {activeCheats.Count} 项";
        long noticeUntil = 0;
        RollbackSession? rollback = null;
        if (link is not null && room is not null)
        {
            status = "正在校验双方的初始模拟状态…";
            rollback = new RollbackSession(core, link, room.Host,
                (frame, first, second, sound, present) => Step(core, frame, first, second, sound, present, arcadeCheats), audio,
                (frame, restored) =>
                {
                    if (!restored)
                    {
                        status = $"第 {frame} 帧 · 正在同步游戏状态…";
                        return;
                    }
                    frames.RestartClock();
                    status = $"{playing} · 游戏状态已同步";
                    noticeUntil = Environment.TickCount64 + 2000;
                });
        }
        if (noticeUntil == 0) status = playing;

        ready = true;
        uint singleFrame = 0;
        byte[]? quickState = null;
        while (frames.WaitForFrame())
        {
            if (stateCommands.TryDequeue(out var command))
            {
                if (command == StateCommand.Capture)
                {
                    var state = core.CaptureState();
                    if (state is not null)
                        quickState = state;
                    status = state is null ? $"{playing} · 核心无法生成即时档" : $"{playing} · 已保存临时即时档";
                }
                else if (quickState is null)
                {
                    status = $"{playing} · 还没有临时即时档";
                }
                else if (core.RestoreState(quickState))
                {
                    audio?.Clear();
                    status = $"{playing} · 已恢复临时即时档";
                }
                else
                {
                    status = $"{playing} · 无法恢复即时档";
                }
            }

            // Sample once per new simulation tick. Rollback reuses its recorded input.
            uint keys = Keys?.Sample() ?? 0;
            var first = (ushort)(Volatile.Read(ref player1) | (ushort)keys);
            if (rollback is not null)
            {
                rollback.Advance(first);
                if (noticeUntil != 0 && Environment.TickCount64 >= noticeUntil)
                {
                    status = playing;
                    noticeUntil = 0;
                }
            }
            else
            {
                var second = (ushort)(Volatile.Read(ref player2) | (ushort)(keys >> 16));
                var count = Step(core, singleFrame++, first, second, samples, present: true, arcadeCheats);
                audio?.Submit(samples, count);
            }
        }
    }

    // Neo Geo BIOS 自检结束前不写工作 RAM；按模拟帧号判断，回滚重放时也会得到相同结果。
    private const uint ArcadeCheatWarmupFrames = 720;

    private int Step(EmulatorCore core, uint frameIndex, ushort first, ushort second, short[] samples, bool present,
        IReadOnlyList<CheatWrite>? arcadeCheats)
    {
        if (arcadeCheats is { Count: > 0 } && frameIndex >= ArcadeCheatWarmupFrames)
            ApplyCheats(core, arcadeCheats);
        return pipeline!.Step(first, second, samples, present);
    }

    private static void ApplyCheats(EmulatorCore core, IReadOnlyList<CheatWrite>? writes)
    {
        if (writes is not { Count: > 0 })
            return;
        Span<byte> value = stackalloc byte[1];
        foreach (var write in writes)
        {
            value[0] = write.Value;
            if (!core.WriteArcadeMemory(write.Address, value))
                return;
        }
    }

    private GameLink Connect(GameRoom room, LanGame game)
    {
        if (room is not LanRoom lan)
            throw new InvalidOperationException("联机房间尚未连接。");
        GameLink link = ConnectLan(lan);
        try
        {
            link.MatchContent(room.Host, game.Fingerprint);
            return link;
        }
        catch
        {
            link.Dispose();
            throw;
        }
    }

    private LanLink ConnectLan(LanRoom room)
    {
        status = room.Host ? $"等待 2P 加入 · {room.Endpoint}" : $"正在连接 · {room.Endpoint}";
        try
        {
            return LanLink.Open(room, stop.Token);
        }
        catch (SocketException error)
        {
            var action = room.Host ? "无法创建房间，请检查本机地址和端口是否被占用。" :
                "无法连接房主，请检查局域网地址、端口以及房主的防火墙设置。";
            throw new IOException(action, error);
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            throw new IOException("连接房主超时，请检查局域网地址、端口以及房主的防火墙设置。");
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        if (execution is null)
            preopenedLink?.Dispose();
        try
        {
            execution?.GetAwaiter().GetResult();
        }
        catch when (execution is { IsFaulted: true } or { IsCanceled: true })
        {
            // The window observes and displays the worker failure separately.
        }
        finally
        {
            // DXGI may send window messages while closing. Keep the UI message pump free.
            if (pipeline is { } frames)
            {
                frames.Stop();
                if (frames.Started) Shutdown = Task.Run(frames.Dispose);
                else frames.Dispose();
            }
            Keys?.Dispose();
            stop.Dispose();
        }
    }
}
