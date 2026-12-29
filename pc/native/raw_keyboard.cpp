#define NOMINMAX
#include <windows.h>
#include <array>
#include <mutex>
#include <new>

// One physical key can drive both players. The low 16 bits belong to 1P.
namespace {
struct Keyboard {
    std::mutex gate;
    std::array<UINT, 768> actions{};
    UINT held = 0;
    UINT taps = 0;
    UINT alt = 0;

    void update(UINT scan, UINT vk, bool down)
    {
        std::lock_guard lock(gate);
        // Raw packets arrive before WPF opens the menu. Don't turn Alt+G/S/O
        // into a player action during that interval. Always process releases.
        if (scan == 0x38 || scan == 0x138) {
            const UINT side = scan == 0x38 ? 1 : 2;
            if (down) alt |= side;
            else alt &= ~side;
        }
        if (down && alt && (vk == 'G' || vk == 'S' || vk == 'O')) return;
        const UINT mask = actions[scan];
        if (down) {
            taps |= mask & ~held;
            held |= mask;
        } else {
            held &= ~mask;
        }
    }
};

// Keep E0 navigation keys separate from the keypad, and E1 separate from Ctrl.
UINT scanIndex(UINT scan)
{
    const UINT prefix = scan >> 8;
    return (scan & 0xff) + (prefix == 0xe0 ? 256 : prefix == 0xe1 ? 512 : 0);
}

bool navigationKey(UINT vk)
{
    return (vk >= VK_PRIOR && vk <= VK_DOWN) || vk == VK_INSERT || vk == VK_DELETE;
}

UINT keyScan(UINT vk)
{
    if (vk == VK_PAUSE) return 0xe11d;
    if (vk == VK_SNAPSHOT) return 0xe037;
    if (vk == VK_RSHIFT) return 0x36;
    if (vk == VK_LSHIFT) return 0x2a;
    // Windows may return the keypad scan for VK_UP etc. even in EX mode.
    const UINT scan = MapVirtualKeyW(vk, MAPVK_VK_TO_VSC_EX);
    return navigationKey(vk) ? (scan | 0xe000) : scan;
}
}

#define API extern "C" __declspec(dllexport)
API Keyboard *keyboard_open(HWND window)
{
    auto keys = new(std::nothrow) Keyboard;
    if (!keys) return nullptr;
    // Foreground only. Keep legacy messages for menus, shortcuts and text controls.
    RAWINPUTDEVICE device{1, 6, RIDEV_DEVNOTIFY, window};
    if (!RegisterRawInputDevices(&device, 1, sizeof(device))) {
        delete keys;
        return nullptr;
    }
    return keys;
}

API void keyboard_close(Keyboard *keys)
{
    RAWINPUTDEVICE device{1, 6, RIDEV_REMOVE, nullptr};
    RegisterRawInputDevices(&device, 1, sizeof(device));
    delete keys;
}

API void keyboard_configure(Keyboard *keys, const UINT *virtualKeys, const UINT *masks, int count)
{
    std::lock_guard lock(keys->gate);
    keys->actions.fill(0);
    keys->held = keys->taps = keys->alt = 0;
    for (int i = 0; i < count; ++i) {
        const UINT scan = keyScan(virtualKeys[i]);
        if (scan) keys->actions[scanIndex(scan)] |= masks[i];
        // WPF's existing bindings use one Enter key for both Return keys.
        if (virtualKeys[i] == VK_RETURN) keys->actions[scanIndex(0xe01c)] |= masks[i];
    }
}

API void keyboard_reset(Keyboard *keys)
{
    std::lock_guard lock(keys->gate);
    keys->held = keys->taps = keys->alt = 0;
}

API void keyboard_input(Keyboard *keys, HRAWINPUT message)
{
    RAWINPUT input{};
    UINT size = sizeof(input);
    if (GetRawInputData(message, RID_INPUT, &input, &size, sizeof(RAWINPUTHEADER)) == UINT(-1)
        || input.header.dwType != RIM_TYPEKEYBOARD) return;
    const RAWKEYBOARD &key = input.data.keyboard;
    if (key.MakeCode == 0xff) {
        keyboard_reset(keys);
        return;
    }
    if (key.VKey == 0xff) return;
    UINT scan = key.MakeCode & 0x7f;
    if (!scan || (!input.header.hDevice && navigationKey(key.VKey))) scan = keyScan(key.VKey);
    else if (key.Flags & RI_KEY_E0) scan |= 0xe000;
    else if (key.Flags & RI_KEY_E1) scan |= 0xe100;
    if (scan) keys->update(scanIndex(scan), key.VKey, !(key.Flags & RI_KEY_BREAK));
}

API UINT keyboard_sample(Keyboard *keys)
{
    std::lock_guard lock(keys->gate);
    // Preserve a make/break pair between simulation ticks for exactly one frame.
    const UINT mask = keys->held | keys->taps;
    keys->taps = 0;
    return mask;
}
