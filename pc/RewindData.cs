using System.IO;
using System.Text.Json;

namespace Rewind.Pc;

internal static class RewindData
{
    public static string DirectoryPath { get; } = ResolveDirectory();

    private static string ResolveDirectory()
    {
        if (Environment.GetEnvironmentVariable("REWIND_DATA_DIR") is { Length: > 0 } path
            && Path.IsPathFullyQualified(path))
            return Path.GetFullPath(path);

        var preferred = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rewind");
        foreach (var candidate in new[]
        {
            preferred,
            Path.Combine(AppContext.BaseDirectory, "data"),
            Path.Combine(Path.GetTempPath(), "Rewind"),
        })
        {
            if (IsWritable(candidate))
                return candidate;
        }
        return preferred;
    }

    private static bool IsWritable(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var probe = Path.Combine(directory, ".write-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or System.Security.SecurityException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    private static string SettingsPath => Path.Combine(DirectoryPath, "window.json");
    private static string KeyBindingsPath => Path.Combine(DirectoryPath, "keybindings.json");
    private static string SessionPath => Path.Combine(DirectoryPath, "session.json");
    private static string DisplaySettingsPath => Path.Combine(DirectoryPath, "display.json");
    private static string UserCore => Path.Combine(DirectoryPath, "cores", "fbneo_libretro.dll");
    private static string LegacyCore => Path.Combine(AppContext.BaseDirectory, "cores", "fbneo_libretro.dll");
    public static string ArcadeLibrary => File.Exists(UserCore) || !File.Exists(LegacyCore) ? UserCore : LegacyCore;

    public static void PreserveArcadeCore()
    {
        if (File.Exists(UserCore) || !File.Exists(LegacyCore))
            return;

        WriteAtomically(UserCore, temporary => File.Copy(LegacyCore, temporary), overwrite: false);
    }

    public static WindowSettings? ReadWindowSettings()
    {
        try
        {
            return JsonSerializer.Deserialize<WindowSettings>(File.ReadAllText(SettingsPath));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static void SaveWindowSettings(WindowSettings settings)
    {
        try
        {
            WriteAtomically(SettingsPath, temporary => File.WriteAllText(temporary, JsonSerializer.Serialize(settings)), overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Unable to save Rewind window settings: {0}", error);
        }
    }

    public static string? ReadKeyBindings()
    {
        try
        {
            return File.Exists(KeyBindingsPath) ? File.ReadAllText(KeyBindingsPath) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void SaveKeyBindings(string json)
    {
        try
        {
            WriteAtomically(KeyBindingsPath, temporary => File.WriteAllText(temporary, json), overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Unable to save Rewind key bindings: {0}", error);
        }
    }

    public static string? ReadSession()
    {
        try
        {
            return File.Exists(SessionPath) ? File.ReadAllText(SessionPath) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void SaveSession(string json)
    {
        try
        {
            WriteAtomically(SessionPath, temporary => File.WriteAllText(temporary, json), overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Unable to save Rewind session: {0}", error);
        }
    }

    public static void ClearSession()
    {
        try
        {
            File.Delete(SessionPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Unable to clear Rewind session: {0}", error);
        }
    }

    public static bool ReadMatchRefreshRate()
    {
        try
        {
            return !File.Exists(DisplaySettingsPath)
                || JsonSerializer.Deserialize<bool>(File.ReadAllText(DisplaySettingsPath));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return true;
        }
    }

    public static void SaveMatchRefreshRate(bool value)
    {
        try
        {
            WriteAtomically(DisplaySettingsPath, temporary => File.WriteAllText(temporary, JsonSerializer.Serialize(value)), overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Unable to save Rewind display settings: {0}", error);
        }
    }

    private static void WriteAtomically(string destination, Action<string> write, bool overwrite)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            write(temporary);
            File.Move(temporary, destination, overwrite);
        }
        catch (IOException) when (!overwrite && File.Exists(destination))
        {
            // Another instance saved the user's core first.
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal sealed record WindowSettings(double Width, double Height, bool Maximized);
}
