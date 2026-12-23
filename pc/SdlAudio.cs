using System.Runtime.InteropServices;

namespace Rewind.Pc;

internal sealed unsafe partial class SdlAudio : IDisposable
{
    private const string Library = "SDL3";
    private const uint AudioSubsystem = 0x10;
    private const uint DefaultPlayback = 0xffffffff;
    private const int Signed16LittleEndian = 0x8010;
    private readonly nint stream;
    private readonly int queueLimit;

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioSpec
    {
        public int Format;
        public int Channels;
        public int Frequency;
    }

    public static bool TryInitialize()
    {
        try
        {
            return InitSubSystem(AudioSubsystem);
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    public static void Shutdown() => QuitSubSystem(AudioSubsystem);

    public SdlAudio(int sampleRate)
    {
        var spec = new AudioSpec { Format = Signed16LittleEndian, Channels = 2, Frequency = sampleRate };
        stream = OpenAudioDeviceStream(DefaultPlayback, in spec, 0, 0);
        // Keep only a few frames queued so sound effects stay close to the video.
        queueLimit = sampleRate * spec.Channels * sizeof(short) * 25 / 1000;
        if (stream != 0 && !ResumeAudioStreamDevice(stream))
        {
            DestroyAudioStream(stream);
            stream = 0;
        }
    }

    public bool Available => stream != 0;

    public void Submit(short[] samples, int count)
    {
        if (!Available || count == 0 || GetAudioStreamQueued(stream) >= queueLimit)
            return;
        fixed (short* data = samples)
            PutAudioStreamData(stream, data, count * sizeof(short));
    }

    public void Clear()
    {
        if (Available)
            ClearAudioStream(stream);
    }

    public void Dispose()
    {
        if (Available)
            DestroyAudioStream(stream);
    }

    [LibraryImport(Library, EntryPoint = "SDL_InitSubSystem")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static partial bool InitSubSystem(uint flags);

    [LibraryImport(Library, EntryPoint = "SDL_QuitSubSystem")]
    private static partial void QuitSubSystem(uint flags);

    [LibraryImport(Library, EntryPoint = "SDL_OpenAudioDeviceStream")]
    private static partial nint OpenAudioDeviceStream(uint device, in AudioSpec spec, nint callback, nint userdata);

    [LibraryImport(Library, EntryPoint = "SDL_ResumeAudioStreamDevice")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static partial bool ResumeAudioStreamDevice(nint stream);

    [LibraryImport(Library, EntryPoint = "SDL_GetAudioStreamQueued")]
    private static partial int GetAudioStreamQueued(nint stream);

    [LibraryImport(Library, EntryPoint = "SDL_PutAudioStreamData")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static partial bool PutAudioStreamData(nint stream, short* samples, int length);

    [LibraryImport(Library, EntryPoint = "SDL_ClearAudioStream")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static partial bool ClearAudioStream(nint stream);

    [LibraryImport(Library, EntryPoint = "SDL_DestroyAudioStream")]
    private static partial void DestroyAudioStream(nint stream);
}
