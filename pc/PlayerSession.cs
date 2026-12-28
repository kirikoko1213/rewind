using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Rewind.Pc;

internal sealed class PlayerSession(string path, bool enableAudio, GameRoom? room = null, GameLink? preopenedLink = null, string? title = null, IReadOnlyList<CheatWrite>? cheats = null) : IDisposable
{
    internal enum StateCommand { Capture, Restore }

    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentQueue<StateCommand> stateCommands = new();
    private readonly object frameLock = new();
    private uint[]? pixels;
    private EmulatorCore.VideoInfo video;
    private EmulatorCore.FrameInfo frame;
    private bool frameReady;
    private int player1;
    private int player2;
    private Task? execution;
    private volatile string status = "正在打开游戏…";

    public string Status => status;
    public bool IsOnline => room is not null;
    public event Action? FrameAvailable;
    public GamePresenter? Presenter { get; init; }

    private double FrameAspect => video.AspectRatio <= 0 ? (double)frame.Width / frame.Height
        : (frame.Rotation & 1) != 0 ? 1 / video.AspectRatio : video.AspectRatio;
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

    public bool Present(ref WriteableBitmap? bitmap, out double aspectRatio, out int rotation)
    {
        aspectRatio = 0;
        rotation = 0;
        lock (frameLock)
        {
            if (!frameReady || pixels is null)
                return false;

            if (bitmap is null || bitmap.PixelWidth != frame.Width || bitmap.PixelHeight != frame.Height)
                bitmap = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null);
            bitmap.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), pixels, frame.Width * sizeof(uint), 0);
            frameReady = false;
            rotation = frame.Rotation;
            aspectRatio = FrameAspect;
            return true;
        }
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
        video = core.Info;
        pixels = new uint[video.PixelCapacity];
        var samples = new short[video.AudioCapacity];
        using var audio = enableAudio ? new SdlAudio((int)Math.Round(video.SampleRate)) : null;
        RollbackSession? rollback = null;
        if (link is not null && room is not null)
        {
            status = "正在校验双方的初始模拟状态…";
            rollback = new RollbackSession(core, link, room.Host,
                (frame, first, second, sound, present) => Step(core, frame, first, second, sound, present, arcadeCheats), audio);
        }
        var displayTitle = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(path) : title;
        var playing = audio?.Available == true ? displayTitle : $"{displayTitle} · 音频设备不可用";
        if (room is not null)
            playing = $"{playing} · 联机 {room.PlayerLabel}";
        if (activeCheats is { Count: > 0 })
            playing = room is null
                ? $"{playing} · 金手指 {activeCheats.Count} 项"
                : $"{playing} · 娱乐模式 · 金手指 {activeCheats.Count} 项";
        status = playing;

        var frameTicks = Stopwatch.Frequency / video.Fps;
        var nextFrame = 0.0;
        uint singleFrame = 0;
        var firstPresent = Presenter?.FirstPresent;
        byte[]? quickState = null;
        var token = stop.Token;
        using var frameTimer = new FrameTimer();
        while (!token.IsCancellationRequested)
        {
            var now = Stopwatch.GetTimestamp();
            if (now < nextFrame)
            {
                frameTimer.WaitUntil(nextFrame, token);
                continue;
            }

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

            var first = (ushort)Volatile.Read(ref player1);
            if (rollback is not null)
            {
                rollback.Advance(first);
                now = Stopwatch.GetTimestamp();
            }
            else
            {
                var second = (ushort)Volatile.Read(ref player2);
                var count = Step(core, singleFrame++, first, second, samples, present: true, arcadeCheats);
                // Start the local clock after the first GPU upload. Netplay never waits for video.
                // Some arcade cores run several steps before producing a bitmap.
                if (firstPresent is not null && frame.Width > 0 && frame.Height > 0)
                {
                    try { firstPresent.Wait(1000, token); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                    firstPresent = null;
                    now = Stopwatch.GetTimestamp();
                }
                audio?.Submit(samples, count);
            }
            nextFrame = now - nextFrame > 4 * frameTicks ? now + frameTicks : nextFrame + frameTicks;
        }
    }

    private sealed class FrameTimer : IDisposable
    {
        private readonly nint handle;

        public FrameTimer()
        {
            if (OperatingSystem.IsWindows())
                handle = CreateWaitableTimerExW(0, null, 0x00000002, 0x1F0003);
        }

        public void WaitUntil(double deadlineTicks, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                var remainingTicks = deadlineTicks - Stopwatch.GetTimestamp();
                if (remainingTicks <= 0)
                    return;
                if (handle != 0)
                {
                    var due = -(long)(remainingTicks * 10000000.0 / Stopwatch.Frequency);
                    if (due > -1)
                        due = -1;
                    if (SetWaitableTimerEx(handle, ref due, 0, 0, 0, 0, 0))
                    {
                        WaitForSingleObject(handle, 0xFFFFFFFF);
                        continue;
                    }
                }
                Thread.Yield();
            }
        }

        public void Dispose()
        {
            if (handle != 0)
                CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWaitableTimerExW(nint attributes, string? name, uint flags, uint access);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetWaitableTimerEx(nint timer, ref long dueTime, int period,
        nint completionRoutine, nint argument, nint wakeContext, uint tolerableDelay);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(nint handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    // Neo Geo BIOS 自检结束前不写工作 RAM；按模拟帧号判断，回滚重放时也会得到相同结果。
    private const uint ArcadeCheatWarmupFrames = 720;

    private int Step(EmulatorCore core, uint frameIndex, ushort first, ushort second, short[] samples, bool present,
        IReadOnlyList<CheatWrite>? arcadeCheats)
    {
        if (arcadeCheats is { Count: > 0 } && frameIndex >= ArcadeCheatWarmupFrames)
            ApplyCheats(core, arcadeCheats);
        if (!present)
        {
            var count = core.Step(first, second, null, samples, out var hiddenFrame);
            EnsureRunning(hiddenFrame);
            return count;
        }

        int rendered;
        bool ready;
        lock (frameLock)
        {
            rendered = core.Step(first, second, pixels, samples, out frame);
            EnsureRunning(frame);
            ready = frame.Width > 0 && frame.Height > 0;
            frameReady = ready;
        }
        if (ready)
        {
            if (Presenter is { Failed: false } renderer)
                renderer.Submit(pixels!, frame, FrameAspect);
            else
                FrameAvailable?.Invoke();
        }
        return rendered;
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

    private static void EnsureRunning(EmulatorCore.FrameInfo frame)
    {
        if (frame.ShutdownRequested != 0)
            throw new InvalidOperationException("FBNeo 已结束当前游戏。若刚才显示 ROM 集错误，请核对游戏文件、父 ROM 集和 BIOS。");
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
            stop.Dispose();
        }
    }
}
