using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Rewind.Pc;

internal sealed class DisplayRefreshRate : IDisposable
{
    private const int EnumCurrentSettings = -1;
    private const uint DmDisplayFrequency = 0x00400000;
    private const uint CdsTest = 0x00000002;
    private const uint MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct DEVMODE
    {
        public fixed char dmDeviceName[32];
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        public fixed char dmFormName[32];
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    private readonly string device;
    private readonly DEVMODE original;
    private bool restored;

    private DisplayRefreshRate(string device, DEVMODE original)
    {
        this.device = device;
        this.original = original;
    }

    public static DisplayRefreshRate? TryEnable(Window window, double contentFps = 60.0)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == 0)
                return null;
            var monitor = MonitorFromWindow(handle, MonitorDefaultToNearest);
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfoW(monitor, ref info) || string.IsNullOrEmpty(info.szDevice))
                return null;
            var device = info.szDevice;
            var current = NewMode();
            if (!EnumDisplaySettingsW(device, EnumCurrentSettings, ref current))
                return null;
            if (IsGoodRatio(current.dmDisplayFrequency, contentFps))
                return null;
            var target = FindTarget(device, current, contentFps);
            if (target is null)
                return null;
            var mode = target.Value;
            if (ChangeDisplaySettingsExW(device, ref mode, 0, CdsTest, 0) != 0)
                return null;
            if (ChangeDisplaySettingsExW(device, ref mode, 0, 0, 0) != 0)
                return null;
            return new DisplayRefreshRate(device, current);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            System.Diagnostics.Trace.TraceWarning("Unable to switch display refresh rate: {0}", error);
            return null;
        }
    }

    private static bool IsGoodRatio(uint frequency, double contentFps)
    {
        if (frequency == 0 || contentFps <= 0)
            return false;
        var ratio = frequency / contentFps;
        var nearest = Math.Round(ratio);
        return nearest >= 1 && Math.Abs(ratio - nearest) <= 0.02;
    }

    private static DEVMODE? FindTarget(string device, DEVMODE current, double contentFps)
    {
        DEVMODE? best = null;
        var bestDistance = double.MaxValue;
        for (var index = 0; ; index++)
        {
            var mode = NewMode();
            if (!EnumDisplaySettingsW(device, index, ref mode))
                break;
            if (mode.dmPelsWidth != current.dmPelsWidth || mode.dmPelsHeight != current.dmPelsHeight
                || mode.dmBitsPerPel != current.dmBitsPerPel
                || !IsGoodRatio(mode.dmDisplayFrequency, contentFps))
                continue;
            var distance = Math.Abs((double)mode.dmDisplayFrequency - current.dmDisplayFrequency);
            if (distance >= bestDistance)
                continue;
            bestDistance = distance;
            best = mode;
        }
        return best;
    }

    private static DEVMODE NewMode()
    {
        var mode = new DEVMODE { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };
        return mode;
    }

    public void Dispose()
    {
        if (restored)
            return;
        restored = true;
        try
        {
            var mode = original;
            ChangeDisplaySettingsExW(device, ref mode, 0, 0, 0);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            System.Diagnostics.Trace.TraceWarning("Unable to restore display refresh rate: {0}", error);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string? deviceName, int modeNumber, ref DEVMODE devMode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsExW(string deviceName, ref DEVMODE devMode,
        nint hwnd, uint flags, nint lParam);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MONITORINFO info);
}
