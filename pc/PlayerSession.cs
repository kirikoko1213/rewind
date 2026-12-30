using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;

namespace Rewind.Pc;

internal sealed class PlayerSession(string path, bool enableAudio, GameRoom? room = null, GameLink? preopenedLink = null, IReadOnlyList<CheatWrite>? cheats = null) : IDisposable
{
    internal enum StateCommand { Capture, Restore }

    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentQueue<StateCommand> stateCommands = new();
    private readonly ConcurrentQueue<(CheatWrite[] Writes, TaskCompletionSource<bool> Result)> cheatChanges = new();
    private volatile FramePipeline? pipeline;
    public FramePipeline? Pipeline => pipeline;
    public bool UseD3d { get; init; }
    public Task Shutdown { get; private set; } = Task.CompletedTask;
    public RawKeyboard? Keys { get; set; }
    private int player1;
    private int player2;
    private Task? execution;
    private string? notice;
    private volatile string? activity;
    public string? Activity => activity;
    public string? TakeNotice() => Interlocked.Exchange(ref notice, null);
    private void Notify(string text) => Interlocked.Exchange(ref notice, text);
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

    public Task<bool> ChangeCheatsAsync(CheatWrite[] writes)
    {
        if (IsOnline || execution is not { IsCompleted: false } || stop.IsCancellationRequested)
            return Task.FromResult(false);
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        cheatChanges.Enqueue((writes, result));
        return result.Task;
    }

    // Called only by the simulation thread, between frames.
    private static bool ConfigureCheats(EmulatorCore core, bool cartridge, IReadOnlyList<CheatWrite> writes,
        ref IReadOnlyList<CheatWrite>? arcadeCheats)
    {
        if (writes.Any(write => write.IsFc != cartridge)) return false;
        if (cartridge)
            return core.SetFcCheats(writes.Select(write => (write.Address << 8) | write.Value).ToArray());
        arcadeCheats = writes;
        return true;
    }

    private void Run()
    {
        if (room is not null)
            activity = "正在准备联机游戏文件…";
        using var ownedLink = preopenedLink;
        using var game = room is null ? null : LanGame.Prepare(path, stop.Token);
        var link = room is null ? null : ownedLink ?? Connect(room, game!);
        using var connectedLink = ReferenceEquals(link, ownedLink) ? null : link;
        if (room is not null && ownedLink is not null)
            ownedLink.MatchContent(room.Host, game!.Fingerprint);
        var cartridge = string.Equals(Path.GetExtension(path), ".nes", StringComparison.OrdinalIgnoreCase);
        EmulatorCore.SetNetplay(link is not null);
        using var core = EmulatorCore.Load(game?.ContentPath ?? path, game?.CoreDataDirectory);
        IReadOnlyList<CheatWrite>? activeCheats = IsOnline ? null : cheats;
        if (room is RelayRoom { CheatSummary.Length: > 0 } relay)
            activeCheats = link!.ExchangeSharedCheats(relay.Host, cartridge, relay.SharedCheats);
        IReadOnlyList<CheatWrite>? arcadeCheats = null;
        if (activeCheats is { Count: > 0 } && !ConfigureCheats(core, cartridge, activeCheats, ref arcadeCheats))
            throw new InvalidDataException("金手指与当前游戏不匹配。");
        var video = core.Info;
        var frames = new FramePipeline(video, UseD3d, IsOnline);
        pipeline = frames;
        using var interrupt = stop.Token.Register(frames.Stop);
        var samples = new short[video.AudioCapacity];
        using var audio = enableAudio ? new SdlAudio((int)Math.Round(video.SampleRate)) : null;
        var info = new List<string>();
        if (enableAudio && audio?.Available != true) info.Add("音频设备不可用");
        if (room is not null) info.Add($"联机 {room.PlayerLabel}");
        if (activeCheats is { Count: > 0 }) info.Add($"金手指 {activeCheats.Count} 项");
        RollbackSession? rollback = null;
        if (link is not null && room is not null)
        {
            activity = "正在校验游戏状态…";
            rollback = new RollbackSession(core, link, room.Host,
                (frame, first, second, sound, present) => Step(core, frame, first, second, sound, present, arcadeCheats), audio,
                (frame, restored) =>
                {
                    if (!restored)
                    {
                        activity = "正在同步游戏状态…";
                        return;
                    }
                    frames.RestartClock();
                    activity = null;
                    Notify("游戏状态已同步");
                });
        }
        activity = null;
        if (info.Count > 0) Notify(string.Join(" · ", info));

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
                continue;
            }

            while (cheatChanges.TryDequeue(out var change))
            {
                bool applied = ConfigureCheats(core, cartridge, change.Writes, ref arcadeCheats);
                change.Result.TrySetResult(applied);
            }

            var held = (Shortcut)input & Shortcut.All;
            var pressed = held & ~previous;
            const Shortcut speed = Shortcut.FastForward | Shortcut.Rewind;
            if ((held & speed) != (previous & speed))
            {
                audio?.Clear();
                frames.RestartClock();
                skipRewindTick = false;
                activity = (held & Shortcut.FastForward) != 0 ? "快进 ×3" : null;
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
                    Notify(state is null ? "存档失败" : "已存档");
                }
                else if (quickState is null)
                {
                    Notify("暂无存档");
                }
                else if (core.RestoreState(quickState))
                {
                    audio?.Clear();
                    singleFrame = savedFrame;
                    history!.Clear();
                    frames.RestartClock();
                    Notify("已读档");
                }
                else
                {
                    Notify("读档失败");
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
                    activity = "倒带中";
                }
                else
                    activity = history.Available ? "已到倒带起点" : "当前核心无法倒带";
                continue;
            }

            var second = (ushort)(Volatile.Read(ref player2) | (ushort)(keys >> 16));
            bool fast = (held & Shortcut.FastForward) != 0;
            for (int remaining = fast ? 3 : 1; remaining > 0; remaining--)
            {
                if (singleFrame % 4 == 0) history!.Record(singleFrame, first, second);
                var count = Step(core, singleFrame++, first, second, samples, remaining == 1, arcadeCheats);
                if (!fast) audio?.Submit(samples, count);
            }
        }
    }

    // Neo Geo BIOS 自检结束前不写工作 RAM。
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
        activity = room.Host ? $"等待 2P 加入 · {room.Endpoint}" : $"正在连接 · {room.Endpoint}";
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
        while (cheatChanges.TryDequeue(out var change))
            change.Result.TrySetResult(false);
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
