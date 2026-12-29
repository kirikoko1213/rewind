using System.Runtime.InteropServices;

namespace Rewind.Pc;

internal sealed unsafe partial class SdlGamepads : IDisposable
{
    private const string Library = "SDL3";
    private const uint GamepadSubsystem = 0x2000;
    private const int StickThreshold = 16000;
    private static readonly (int SdlButton, int JoypadBit)[] Mapping =
    [
        (0, 0), (1, 8), (2, 1), (3, 9), (4, 2), (6, 3),
        (9, 10), (10, 11), (11, 4), (12, 5), (13, 6), (14, 7),
    ];

    private readonly (uint Id, nint Handle)[] ports = new (uint, nint)[2];
    private long nextScan;
    public bool Connected => ports[0].Handle != 0 || ports[1].Handle != 0;
    public string Status { get; private set; } = "未连接手柄";

    private string? DeviceLabel(int port)
    {
        var handle = ports[port].Handle;
        if (handle == 0) return null;
        var name = Marshal.PtrToStringUTF8(GetGamepadName(handle)) ?? "手柄";
        return $"手柄{port + 1}  {name}";
    }

    public static SdlGamepads? TryOpen()
    {
        try
        {
            if (!InitSubSystem(GamepadSubsystem))
                return null;
            SetGamepadEventsEnabled(false);
            return new SdlGamepads();
        }
        catch (DllNotFoundException)
        {
            return null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    public (ushort First, ushort Second) Poll()
    {
        PumpEvents();
        UpdateGamepads();
        var now = Environment.TickCount64;
        if (now >= nextScan)
        {
            Scan();
            Status = (DeviceLabel(0), DeviceLabel(1)) switch
            {
                (null, null) => "未连接手柄",
                (string first, string second) => $"{first} · {second}",
                (var first, var second) => (first ?? second)!
            };
            nextScan = now + 500;
        }
        return (Buttons(ports[0].Handle), Buttons(ports[1].Handle));
    }

    private void Scan()
    {
        for (var port = 0; port < ports.Length; port++)
        {
            var handle = ports[port].Handle;
            if (handle != 0 && !GamepadConnected(handle))
            {
                CloseGamepad(handle);
                ports[port] = default;
            }
        }

        var devices = GetGamepads(out var count);
        try
        {
            for (var i = 0; devices != null && i < count; i++)
            {
                var id = devices[i];
                if (id == ports[0].Id || id == ports[1].Id)
                    continue;
                var port = ports[0].Handle == 0 ? 0 : 1;
                if (ports[port].Handle != 0)
                    break;
                var handle = OpenGamepad(id);
                if (handle != 0)
                    ports[port] = (id, handle);
            }
        }
        finally
        {
            Free(devices);
        }
    }

    private static ushort Buttons(nint handle)
    {
        if (handle == 0 || !GamepadConnected(handle))
            return 0;
        ushort result = 0;
        foreach (var (button, bit) in Mapping)
        {
            if (GetGamepadButton(handle, button))
                result |= (ushort)(1 << bit);
        }
        var x = GetGamepadAxis(handle, 0);
        var y = GetGamepadAxis(handle, 1);
        if (x < -StickThreshold) result |= 1 << 6;
        if (x > StickThreshold) result |= 1 << 7;
        if (y < -StickThreshold) result |= 1 << 4;
        if (y > StickThreshold) result |= 1 << 5;
        if (GetGamepadAxis(handle, 4) > StickThreshold) result |= 1 << 12;
        if (GetGamepadAxis(handle, 5) > StickThreshold) result |= 1 << 13;
        return result;
    }

    public void Dispose()
    {
        foreach (var (_, handle) in ports)
        {
            if (handle != 0)
                CloseGamepad(handle);
        }
        QuitSubSystem(GamepadSubsystem);
    }

    [LibraryImport(Library, EntryPoint = "SDL_InitSubSystem")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static partial bool InitSubSystem(uint flags);

    [LibraryImport(Library, EntryPoint = "SDL_QuitSubSystem")]
    private static partial void QuitSubSystem(uint flags);

    [LibraryImport(Library, EntryPoint = "SDL_SetGamepadEventsEnabled")]
    private static partial void SetGamepadEventsEnabled([MarshalAs(UnmanagedType.I1)] bool enabled);

    [LibraryImport(Library, EntryPoint = "SDL_PumpEvents")]
    private static partial void PumpEvents();

    [LibraryImport(Library, EntryPoint = "SDL_UpdateGamepads")]
    private static partial void UpdateGamepads();

    [LibraryImport(Library, EntryPoint = "SDL_GetGamepads")]
    private static partial uint* GetGamepads(out int count);

    [LibraryImport(Library, EntryPoint = "SDL_OpenGamepad")]
    private static partial nint OpenGamepad(uint id);

    [LibraryImport(Library, EntryPoint = "SDL_GetGamepadName")]
    private static partial nint GetGamepadName(nint gamepad);

    [LibraryImport(Library, EntryPoint = "SDL_GamepadConnected")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static partial bool GamepadConnected(nint gamepad);

    [LibraryImport(Library, EntryPoint = "SDL_GetGamepadButton")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static partial bool GetGamepadButton(nint gamepad, int button);

    [LibraryImport(Library, EntryPoint = "SDL_GetGamepadAxis")]
    private static partial short GetGamepadAxis(nint gamepad, int axis);

    [LibraryImport(Library, EntryPoint = "SDL_CloseGamepad")]
    private static partial void CloseGamepad(nint gamepad);

    [LibraryImport(Library, EntryPoint = "SDL_free")]
    private static partial void Free(void* memory);
}
