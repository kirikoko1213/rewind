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
    public FramePipeline? Pipeline => pipeline;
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
        using var game = room is null ? null : LanGame.Prepare(path, stop.Token);
        var link = room is null ? null : ownedLink ?? Connect(room, game!);
        using var connectedLink = ReferenceEquals(link, ownedLink) ? null : link;
        if (room is not null && ownedLink is not null)
            ownedLink.MatchContent(room.Host, game!.Fingerprint);
        var cartridge = string.Equals(Path.GetExtension(path), ".nes", StringComparison.OrdinalIgnoreCase);
        CheatWrite[]? sharedCheats = null;
        if (link is not null && room is RelayRoom { CheatSummary.Length: > 0 } relay)
            sharedCheats = link.ExchangeSharedCheats(room.Host, cartridge, relay.SharedCheats);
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

        uint singleFrame = 0;
        byte[]? quickState = null;
        uint savedFrame = 0;
        var history = rollback is null ? new RewindHistory(core) : null;
        Shortcut previous = 0;
        bool skipRewindTick = false;
        while (frames.WaitForFrame())
        {
            // Keep local commands out of both the emulated controller and netplay.
            uint keys = Keys?.Sample() ?? 0;
            var input = (ushort)(Volatile.Read(ref player1) | (ushort)keys);
            var first = (ushort)(input & ~(ushort)Shortcut.All);
            if (rollback is not null)
            {
                rollback.Advance(first);
                if (noticeUntil != 0 && Environment.TickCount64 >= noticeUntil)
                {
                    status = playing;
                    noticeUntil = 0;
                }
                continue;
            }

            var held = (Shortcut)input & Shortcut.All;
            var pressed = held & ~previous;
            const Shortcut speed = Shortcut.FastForward | Shortcut.Rewind;
            if ((held & speed) != (previous & speed))
            {
                audio?.Clear();
                frames.RestartClock();
                skipRewindTick = false;
                status = playing;
            }
            previous = held;
            if ((pressed & Shortcut.Save) != 0) Request(StateCommand.Capture);
            if ((pressed & Shortcut.Load) != 0) Request(StateCommand.Restore);
            if (stateCommands.TryDequeue(out var command))
            {
                if (command == StateCommand.Capture)
                {
                    var state = core.CaptureState();
                    if (state is not null)
                    {
                        quickState = state;
                        savedFrame = singleFrame;
                    }
                    status = state is null ? $"{playing} · 核心无法生成即时档" : $"{playing} · 已保存临时即时档";
                }
                else if (quickState is null)
                {
                    status = $"{playing} · 还没有临时即时档";
                }
                else if (core.RestoreState(quickState))
                {
                    audio?.Clear();
                    singleFrame = savedFrame;
                    history!.Clear();
                    frames.RestartClock();
                    status = $"{playing} · 已恢复临时即时档";
                }
                else
                {
                    status = $"{playing} · 无法恢复即时档";
                }
            }

            if ((held & Shortcut.Rewind) != 0)
            {
                if (skipRewindTick)
                {
                    skipRewindTick = false;
                    continue;
                }
                if (history!.TryRestore(out var snapshot))
                {
                    // State is captured before the frame. Replay its original input to redraw it.
                    singleFrame = snapshot.Frame;
                    Step(core, singleFrame++, snapshot.First, snapshot.Second, samples, true, arcadeCheats);
                    skipRewindTick = true;
                    status = $"{playing} · 倒带中";
                }
                else
                    status = history.Available ? $"{playing} · 已到倒带起点" : $"{playing} · 当前核心无法倒带";
                continue;
            }

            var second = (ushort)(Volatile.Read(ref player2) | (ushort)(keys >> 16));
            bool fast = (held & Shortcut.FastForward) != 0;
            if (fast && (pressed & Shortcut.FastForward) != 0) status = $"{playing} · 快进 ×3";
            for (int remaining = fast ? 3 : 1; remaining > 0; remaining--)
            {
                if (singleFrame % 4 == 0) history!.Record(singleFrame, first, second);
                var count = Step(core, singleFrame++, first, second, samples, remaining == 1, arcadeCheats);
                if (!fast) audio?.Submit(samples, count);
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
        catch when (execution is { IsFaulted: true })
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
