using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace Rewind.Pc;

internal sealed class RawKeyboard : SafeHandleZeroOrMinusOneIsInvalid
{
    private const string Library = "rewind_native";
    [DllImport(Library)] private static extern nint keyboard_open(nint window);
    [DllImport(Library)] private static extern void keyboard_close(nint keyboard);
    [DllImport(Library)] private static extern void keyboard_configure(RawKeyboard keyboard,
        uint[] virtualKeys, uint[] masks, int count);
    [DllImport(Library)] private static extern void keyboard_input(RawKeyboard keyboard, nint message);
    [DllImport(Library)] private static extern void keyboard_reset(RawKeyboard keyboard);
    [DllImport(Library)] private static extern uint keyboard_sample(RawKeyboard keyboard);

    public RawKeyboard(nint window) : base(true)
    {
        SetHandle(keyboard_open(window));
        if (IsInvalid) throw new InvalidOperationException("无法注册 Windows Raw Input 键盘。");
    }

    protected override bool ReleaseHandle()
    {
        keyboard_close(handle);
        return true;
    }

    public void Configure(KeyBindings bindings, GamePlatform platform)
    {
        var keys = new uint[Platforms.Get(platform).Actions.Length * 2 + KeyBindings.Shortcuts.Length];
        var masks = new uint[keys.Length];
        int index = 0;
        for (int player = 0; player <= KeyBindings.ShortcutGroup; player++)
        {
            foreach (var action in KeyBindings.Actions(platform, player))
            {
                var key = bindings.GetBinding(platform, player, action.Id).Key;
                if (key == Key.None) continue;
                keys[index] = (uint)KeyInterop.VirtualKeyFromKey(key);
                masks[index++] = 1u << ((player == 1 ? 16 : 0) + action.Bit);
            }
        }
        keyboard_configure(this, keys, masks, index);
    }

    public void Input(nint message) => keyboard_input(this, message);
    public void Reset() => keyboard_reset(this);
    public uint Sample() => keyboard_sample(this);
}
