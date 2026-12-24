using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Rewind.Pc;

internal sealed unsafe partial class EmulatorCore : IDisposable
{
    private const string Library = "rewind_native";

    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct VideoInfo
    {
        public readonly int Width;
        public readonly int Height;
        public readonly int AudioCapacity;
        public readonly int PixelCapacity;
        public readonly double Fps;
        public readonly double SampleRate;
        public readonly double AspectRatio;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct FrameInfo
    {
        public readonly int Width;
        public readonly int Height;
        public readonly int Rotation;
        public readonly int ShutdownRequested;
    }

    public VideoInfo Info { get; }
    public bool IsArcade { get; }
    public static string ArcadeLibrary => RewindData.ArcadeLibrary;
    public static string DataDirectory => RewindData.DirectoryPath;

    private EmulatorCore(VideoInfo info, bool arcade)
    {
        Info = info;
        IsArcade = arcade;
    }

    public static EmulatorCore Load(string path, string? dataDirectory = null)
    {
        path = Path.GetFullPath(path);
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".nes" => LoadCartridge(path),
            ".zip" or ".7z" => LoadArcade(path, dataDirectory ?? DataDirectory),
            _ => throw new InvalidDataException("请选择 FC 的 .nes 文件，或 FBNeo 的 .zip / .7z ROM 集。"),
        };
    }

    private static EmulatorCore LoadCartridge(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length is < 16 or > 32 * 1024 * 1024)
            throw new InvalidDataException("FC ROM 文件大小无效。");
        var rom = new byte[(int)file.Length];
        file.ReadExactly(rom);
        fixed (byte* data = rom)
        {
            if (Open(data, (nuint)rom.Length, out var info) == 0)
                throw new InvalidOperationException("无法打开这个 FC ROM。请选择有效的 .nes 文件。");
            return new EmulatorCore(info, arcade: false);
        }
    }

    private static EmulatorCore LoadArcade(string path, string home)
    {
        var dll = ArcadeLibrary;
        if (!File.Exists(dll))
            throw new FileNotFoundException($"缺少 FBNeo 核心。请将 Windows x64 版 fbneo_libretro.dll 放到 {Path.GetDirectoryName(dll)}。", dll);
        if (!File.Exists(path))
            throw new FileNotFoundException("找不到街机 ROM 集。", path);
        BuiltinRuntime.EnsureNeoGeoBios();

        var system = Path.Combine(home, "system");
        var saves = Path.Combine(home, "saves");
        Directory.CreateDirectory(Path.Combine(system, "fbneo"));
        Directory.CreateDirectory(Path.Combine(saves, "fbneo"));

        var romPath = Utf8Path(path);
        var systemPath = Utf8Path(system);
        var savePath = Utf8Path(saves);
        fixed (byte* rom = romPath, systemDirectory = systemPath, saveDirectory = savePath)
        {
            if (OpenArcade(dll, rom, systemDirectory, saveDirectory, out var info) == 0)
            {
                var detail = Marshal.PtrToStringUTF8(ArcadeError())?.Trim();
                var message = "FBNeo 无法启动这个游戏。请检查核心为 Windows x64 版，并确认 ROM 集文件名、版本及父 ROM 集与核心匹配。";
                throw new InvalidOperationException(string.IsNullOrEmpty(detail) ? message : $"{message}\n{detail}");
            }
            return new EmulatorCore(info, arcade: true);
        }
    }

    private static byte[] Utf8Path(string path) => Encoding.UTF8.GetBytes(path + '\0');

    public int Step(ushort player1, ushort player2, uint[]? pixels, short[] sound, out FrameInfo info)
    {
        fixed (uint* video = pixels)
        fixed (short* audio = sound)
            return (int)Frame(player1, player2, video, audio, out info);
    }

    public byte[]? CaptureState()
    {
        var size = StateSize;
        if (size == 0)
            return null;
        var state = new byte[size];
        return WriteState(state) ? state : null;
    }

    public int StateSize => checked((int)StorageSize(1));

    public bool WriteState(Span<byte> state)
    {
        fixed (byte* data = state)
            return StorageRead(1, data, (nuint)state.Length) != 0;
    }

    public bool RestoreState(ReadOnlySpan<byte> state)
    {
        fixed (byte* data = state)
            return StorageWrite(1, data, (nuint)state.Length) != 0;
    }

    public byte[]? CaptureSyncState()
    {
        if (IsArcade)
        {
            // FBNeo's YM2610 audio resampler keeps a small amount of carry
            // state that some core builds restore incompletely after a
            // rollback. That only changes audio samples, not gameplay, but
            // it makes the full savestate hash differ between peers. Use
            // the exposed main system RAM as the gameplay fingerprint.
            var memory = ArcadeMemory(2, out var size);
            if (memory != 0 && size > 0 && size <= int.MaxValue)
            {
                var state = new byte[(int)size];
                Marshal.Copy(memory, state, 0, state.Length);
                return state;
            }
        }
        return CaptureState();
    }

    public void Dispose() => Close();

    public static void SetNetplay(bool enabled) => SetNetplayNative(enabled ? 1 : 0);

    [LibraryImport(Library, EntryPoint = "rewind_open")]
    private static partial int Open(byte* rom, nuint size, out VideoInfo info);

    [LibraryImport(Library, EntryPoint = "rewind_open_arcade", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int OpenArcade(string library, byte* rom, byte* system, byte* saves, out VideoInfo info);

    [LibraryImport(Library, EntryPoint = "rewind_arcade_error")]
    private static partial nint ArcadeError();

    [LibraryImport(Library, EntryPoint = "rewind_close")]
    private static partial void Close();

    [LibraryImport(Library, EntryPoint = "rewind_set_netplay")]
    private static partial void SetNetplayNative(int enabled);

    [LibraryImport(Library, EntryPoint = "rewind_frame")]
    private static partial nuint Frame(ushort player1, ushort player2, uint* video, short* audio, out FrameInfo info);

    [LibraryImport(Library, EntryPoint = "rewind_storage_size")]
    private static partial nuint StorageSize(int state);

    [LibraryImport(Library, EntryPoint = "rewind_storage_read")]
    private static partial int StorageRead(int state, byte* data, nuint size);

    [LibraryImport(Library, EntryPoint = "rewind_storage_write")]
    private static partial int StorageWrite(int state, byte* data, nuint size);

    [LibraryImport(Library, EntryPoint = "rewind_arcade_memory_write")]
    private static partial int ArcadeMemoryWrite(uint id, nuint offset, byte* data, nuint size);

    [LibraryImport(Library, EntryPoint = "rewind_arcade_memory")]
    private static partial nint ArcadeMemory(uint id, out nuint size);

    [LibraryImport(Library, EntryPoint = "rewind_fc_set_cheats")]
    private static partial int FcSetCheats(int* writes, nuint count);

    public bool WriteArcadeMemory(uint offset, ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty || offset > 0xffff || data.Length > 0x10000 - (int)offset)
            return false;
        fixed (byte* pointer = data)
            return ArcadeMemoryWrite(2, offset, pointer, (nuint)data.Length) != 0;
    }

    public bool SetFcCheats(int[] writes)
    {
        if (writes.Length == 0 || writes.Length > 0x2800)
            return false;
        fixed (int* pointer = writes)
            return FcSetCheats(pointer, (nuint)writes.Length) != 0;
    }
}
