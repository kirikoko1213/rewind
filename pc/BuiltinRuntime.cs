using System.IO;
using System.Security.Cryptography;

namespace Rewind.Pc;

// The Neo Geo BIOS is a runtime dependency of the bundled FBNeo core, not
// catalog content. Release it from the executable into the user's private
// Rewind data directory when an arcade game needs it.
internal static class BuiltinRuntime
{
    private const string NeoGeoResource = "Rewind.Pc.runtime.neogeo.zip";
    private const string NeoGeoBiosSha256 = "e1ffd4ab180e2f6aa4a3aa4d2c6f991e19d8ef762bec8b5a6283704a2edc3bbc";
    private const int NeoGeoBiosSize = 953500;

    internal static string EnsureNeoGeoBios()
    {
        var directory = Path.Combine(RewindData.DirectoryPath, "system", "fbneo");
        var path = Path.Combine(directory, "neogeo.zip");
        if (IsExpectedNeoGeoBios(path))
            return path;
        using var resource = typeof(BuiltinRuntime).Assembly.GetManifestResourceStream(NeoGeoResource)
            ?? throw new InvalidDataException("程序缺少内置的 Neo Geo 运行库。");
        using var memory = new MemoryStream(NeoGeoBiosSize);
        resource.CopyTo(memory);
        var bytes = memory.ToArray();
        if (bytes.Length != NeoGeoBiosSize ||
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() != NeoGeoBiosSha256)
            throw new InvalidDataException("程序内置的 Neo Geo 运行库无效。");
        Directory.CreateDirectory(directory);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, path, overwrite: true);
        }
        catch (IOException) when (IsExpectedNeoGeoBios(path))
        {
            // Two Rewind instances can start at once and extract the same runtime.
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
        if (!IsExpectedNeoGeoBios(path))
            throw new IOException("无法准备内置的 Neo Geo 运行库。");
        return path;
    }

    private static bool IsExpectedNeoGeoBios(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length != NeoGeoBiosSize)
                return false;
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant() == NeoGeoBiosSha256;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
