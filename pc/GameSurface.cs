using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Rewind.Pc;

public sealed class GameSurface : HwndHost
{
    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        const int childDisabled = 0x40000000 | 0x08000000;
        const int blackRectangle = 0x04; // SS_BLACKRECT until the first Present
        var hwnd = CreateWindowExW(0, "STATIC", "", childDisabled | blackRectangle, 0, 0, 1, 1,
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
