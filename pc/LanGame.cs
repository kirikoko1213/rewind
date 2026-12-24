using System.Buffers;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Rewind.Pc;

internal sealed class LanGame : IDisposable
{
    private readonly DirectoryInfo workspace;
    public string ContentPath { get; }
    public string CoreDataDirectory { get; }
    public byte[] Fingerprint { get; }

    private LanGame(DirectoryInfo workspace, string content, byte[] fingerprint)
    {
        this.workspace = workspace;
        ContentPath = content;
        CoreDataDirectory = Path.Combine(workspace.FullName, "data");
        Fingerprint = fingerprint;
    }

    public static LanGame Prepare(string path, CancellationToken token)
    {
        path = Path.GetFullPath(path);
        var workspace = CreateWorkspace();
        try
        {
            using var identity = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var arcade = Path.GetExtension(path).ToLowerInvariant() is ".zip" or ".7z";
            identity.AppendData(arcade ? "arcade"u8 : "fc"u8);
            AddFile(identity, Path.Combine(AppContext.BaseDirectory, "rewind_native.dll"), null, token);

            var filename = Path.GetFileName(path);
            var content = Path.Combine(workspace.FullName, arcade ? filename.ToLowerInvariant() : filename);
            AddFile(identity, path, content, token);
            if (arcade)
            {
                if (!File.Exists(EmulatorCore.ArcadeLibrary))
                    throw new FileNotFoundException("请先把 Windows x64 版 fbneo_libretro.dll 放到 Rewind.exe 旁的 cores 文件夹。");
                // FBNeo identifies the driver by the archive filename.
                identity.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(filename.ToLowerInvariant())));
                AddFile(identity, EmulatorCore.ArcadeLibrary, null, token);
                var bios = Path.Combine(Path.GetDirectoryName(path)!, "neogeo.zip");
                if (!File.Exists(bios))
                    bios = Path.Combine(EmulatorCore.DataDirectory, "system", "fbneo", "neogeo.zip");
                if (File.Exists(bios) && !string.Equals(path, bios, StringComparison.OrdinalIgnoreCase))
                    AddFile(identity, bios, Path.Combine(workspace.FullName, "neogeo.zip"), token);
            }

            return new LanGame(workspace, content, identity.GetHashAndReset());
        }
        catch
        {
            RemoveWorkspace(workspace);
            throw;
        }
    }

    private static DirectoryInfo CreateWorkspace()
    {
        try
        {
            return Directory.CreateTempSubdirectory("rewind-lan-");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Some Windows configurations deny new directories under %TEMP% even
            // though the app data directory is writable, so keep the workspace
            // beside the rest of this user's Rewind data in that case.
            var root = Directory.CreateDirectory(Path.Combine(RewindData.DirectoryPath, "online"));
            return Directory.CreateDirectory(Path.Combine(root.FullName, "rewind-lan-" + Guid.NewGuid().ToString("N")));
        }
    }

    private static void AddFile(IncrementalHash identity, string source, string? copy, CancellationToken token)
    {
        using var input = File.OpenRead(source);
        using var output = copy is null ? null : File.Open(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var count = input.Read(buffer);
                if (count == 0)
                    break;
                hash.AppendData(buffer, 0, count);
                output?.Write(buffer, 0, count);
            }
            identity.AppendData(hash.GetHashAndReset());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void RemoveWorkspace(DirectoryInfo workspace)
    {
        try
        {
            workspace.Delete(recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose() => RemoveWorkspace(workspace);
}
