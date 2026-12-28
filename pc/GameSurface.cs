using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Rewind.Pc;

public sealed class GameSurface : HwndHost
{
    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        const int childDisabled = 0x40000000 | 0x08000000;
        var hwnd = CreateWindowExW(0, "STATIC", "", childDisabled, 0, 0, 1, 1,
            parent.Handle, 0, 0, 0);
        if (hwnd == 0)
            throw new System.ComponentModel.Win32Exception();
        return new HandleRef(this, hwnd);
    }

    protected override void DestroyWindowCore(HandleRef hwnd) => DestroyWindow(hwnd.Handle);

    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint CreateWindowExW(int exStyle, string name, string title, int style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32")]
    private static extern bool DestroyWindow(nint hwnd);
}

internal sealed class GamePresenter(Task previous)
{
    private const string Library = "rewind_native";
    [DllImport(Library)] private static extern int presenter_open(nint window, out nint presenter);
    [DllImport(Library)] private static extern int presenter_wait(nint presenter);
    [DllImport(Library)] private static extern unsafe int presenter_draw(nint presenter, uint* data,
        int width, int height, int rotation, double aspect, out uint displayed);
    [DllImport(Library)] private static extern void presenter_close(nint presenter);

    private readonly object gate = new();
    private uint[] pending = [];
    private EmulatorCore.FrameInfo frame;
    private double aspect;
    private bool ready;
    private volatile bool stopped;
    private readonly TaskCompletionSource firstPresent = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task FirstPresent => firstPresent.Task;
    private int dropped;
    public volatile string Statistics = "D3D11";
    public volatile bool Failed;
    public volatile bool Presented;
    public Task Completion { get; private set; } = previous;
    public bool Started { get; private set; }

    public void Start(nint window)
    {
        Started = true;
        var prior = Completion;
        Completion = Task.Factory.StartNew(() => Run(window, prior), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    // Never hold the producer lock while waiting for DXGI or presenting.
    public void Submit(uint[] pixels, EmulatorCore.FrameInfo info, double ratio)
    {
        lock (gate)
        {
            if (ready) dropped++;
            int count = checked(info.Width * info.Height);
            if (pending.Length < count) pending = new uint[count];
            Array.Copy(pixels, pending, count);
            frame = info;
            aspect = ratio;
            ready = true;
            Monitor.Pulse(gate);
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            stopped = true;
            Monitor.Pulse(gate);
        }
    }

    private unsafe void Run(nint window, Task previous)
    {
        nint presenter = 0;
        try
        {
            // Only one flip chain can own this HWND. The UI must keep pumping messages.
            previous.GetAwaiter().GetResult();
            if (stopped) return;
            Marshal.ThrowExceptionForHR(presenter_open(window, out presenter));
            uint[] drawing = [];
            var timer = Stopwatch.StartNew();
            double start = 0, last = 0, worst = 0;
            int submitted = 0;
            uint baseline = 0;
            while (!stopped)
            {
                int wait = presenter_wait(presenter);
                Marshal.ThrowExceptionForHR(wait);
                if (wait != 0) continue;
                EmulatorCore.FrameInfo info;
                double ratio;
                lock (gate)
                {
                    while (!ready && !stopped) Monitor.Wait(gate);
                    if (stopped) return;
                    (drawing, pending) = (pending, drawing);
                    info = frame;
                    ratio = aspect;
                    ready = false;
                }
                uint displayed;
                int result;
                fixed (uint* data = drawing)
                    result = presenter_draw(presenter, data, info.Width, info.Height,
                        info.Rotation, ratio, out displayed);
                Marshal.ThrowExceptionForHR(result);
                firstPresent.TrySetResult();
                if (result != 0) continue;
                Presented = true;
                double now = timer.Elapsed.TotalMilliseconds;
                if (last == 0)
                {
                    start = last = now;
                    baseline = displayed;
                    continue;
                }
                worst = Math.Max(worst, now - last);
                last = now;
                submitted++;
                double elapsed = now - start;
                if (elapsed < 1000) continue;
                string output = baseline > 0 && displayed >= baseline
                    ? $"显示 {(displayed - baseline) * 1000 / elapsed:F1} FPS"
                    : "显示统计暂不可用";
                Statistics = $"D3D11 · {output} · 提交 {submitted * 1000 / elapsed:F1} FPS · 最长提交间隔 {worst:F1} ms · 累计跳过 {Volatile.Read(ref dropped)} 帧";
                baseline = displayed;
                start = now;
                submitted = 0;
                worst = 0;
            }
        }
        catch (Exception error)
        {
            Statistics = $"WPF 回退 (0x{error.HResult:X8})";
            Failed = true;
        }
        finally
        {
            firstPresent.TrySetResult();
            if (presenter != 0) presenter_close(presenter);
        }
    }
}
