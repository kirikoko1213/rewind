using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Rewind.Pc;

internal enum VideoFilter { Nearest, Bilinear, Xbrz3x }

internal sealed class FramePipeline : SafeHandleZeroOrMinusOneIsInvalid
{
    private const string Library = "rewind_native";

    [StructLayout(LayoutKind.Sequential)]
    private struct Statistics
    {
        public double Submitted, Displayed, Worst;
        public uint Dropped, Samples;
        public int Error, Presented;
    }

    [DllImport(Library)] private static extern nint pipeline_create(double fps, double aspect, int syncFirst);
    [DllImport(Library)] private static extern void pipeline_start(FramePipeline pipeline, nint window);
    [DllImport(Library)] private static extern void pipeline_set_filter(FramePipeline pipeline, VideoFilter mode);
    [DllImport(Library)] private static extern void pipeline_stop(FramePipeline pipeline);
    [DllImport(Library)] private static extern void pipeline_destroy(nint pipeline);
    [DllImport(Library)] private static extern void pipeline_restart(FramePipeline pipeline);
    [DllImport(Library)] private static extern int pipeline_wait(FramePipeline pipeline);
    [DllImport(Library)] private static extern unsafe int pipeline_step(FramePipeline pipeline, ushort first,
        ushort second, short* sound, int present);
    [DllImport(Library)] private static extern void pipeline_stats(FramePipeline pipeline, out Statistics stats);
    [DllImport(Library)] private static extern nint pipeline_read(FramePipeline pipeline,
        out EmulatorCore.FrameInfo frame, out double aspect);

    public FramePipeline(EmulatorCore.VideoInfo video, bool useD3d, bool online) : base(true)
    {
        SetHandle(pipeline_create(video.Fps, video.AspectRatio, useD3d && !online ? 1 : 0));
        if (IsInvalid) throw new InvalidOperationException("无法初始化游戏画面缓冲或帧计时器。");
        UseD3d = useD3d;
        Description = useD3d ? "D3D11" : "WPF";
    }

    protected override bool ReleaseHandle()
    {
        pipeline_destroy(handle);
        return true;
    }

    public void Stop() => pipeline_stop(this);
    public void RestartClock() => pipeline_restart(this);
    public bool WaitForFrame() => pipeline_wait(this) != 0;

    public unsafe int Step(ushort first, ushort second, short[] sound, bool present)
    {
        fixed (short* audio = sound)
        {
            int count = pipeline_step(this, first, second, audio, present ? 1 : 0);
            if (count < 0)
                throw new InvalidOperationException("FBNeo 已结束当前游戏。若刚才显示 ROM 集错误，请核对游戏文件、父 ROM 集和 BIOS。");
            return count;
        }
    }

    // UI thread only. Avoid reformatting the same statistics on every WPF update.
    public bool UseD3d { get; private set; }
    public bool Started { get; private set; }
    public bool Presented { get; private set; }
    public string Description { get; private set; }
    private uint lastSample;

    private VideoFilter? activeFilter;

    public void Update(nint window, VideoFilter filter)
    {
        if (activeFilter != filter)
        {
            pipeline_set_filter(this, filter);
            activeFilter = filter;
        }
        if (!UseD3d || window == 0) return;
        if (!Started)
        {
            pipeline_start(this, window);
            Started = true;
        }
        pipeline_stats(this, out var stats);
        Presented = stats.Presented != 0;
        if (stats.Error < 0)
        {
            UseD3d = false;
            Description = $"WPF 回退 (0x{stats.Error:X8})";
        }
        else if (lastSample != stats.Samples)
        {
            lastSample = stats.Samples;
            var output = stats.Displayed >= 0 ? $"显示 {stats.Displayed:F1} FPS" : "显示统计暂不可用";
            Description = $"D3D11 · {output} · 提交 {stats.Submitted:F1} FPS · 最长提交间隔 {stats.Worst:F1} ms · 累计跳过 {stats.Dropped} 帧";
        }
    }

    public bool PresentWpf(ref WriteableBitmap? bitmap, out double aspect, out int rotation)
    {
        // The native read slot stays pinned until the next UI read or disposal on this thread.
        var pixels = pipeline_read(this, out var frame, out aspect);
        rotation = frame.Rotation;
        if (pixels == 0) return false;
        if (bitmap is null || bitmap.PixelWidth != frame.Width || bitmap.PixelHeight != frame.Height)
            bitmap = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null);
        int stride = checked(frame.Width * sizeof(uint));
        bitmap.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), pixels,
            checked(stride * frame.Height), stride);
        GC.KeepAlive(this);
        return true;
    }
}
