using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rewind.Pc;

internal sealed record LocalGame(string Id, string Title, int Size, string FilePath, long LastPlayed, string CoverSha256, string Platform = "fc")
{
    public bool IsArcade => Platform is "arcade" or "neogeo";
    public string PlatformName => Platforms.TryParseStorageKey(Platform, out var platform) ? Platforms.Get(platform).Name : Platform;
}

internal sealed class GameStore(string userId)
{
    // FC 卡带上限 32 MiB；Neo Geo 等街机 ROM 集可以有上百 MiB。
    private const int MaxRomBytes = 128 * 1024 * 1024;
    private const int MaxBiosBytes = 8 * 1024 * 1024;
    private static readonly Regex Hex64 = new("^[0-9a-f]{64}$", RegexOptions.Compiled);
    private static readonly Regex ArchiveNamePattern = new("^[a-z0-9][a-z0-9._-]{0,119}$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private sealed class GameMetadata
    {
        public string Title { get; set; } = "";
        public string Platform { get; set; } = "";
        public int Size { get; set; }
        public string FileName { get; set; } = "";
        public long LastPlayed { get; set; }
        public string CoverSha256 { get; set; } = "";
        public string BiosFileName { get; set; } = "";
        public string BiosSha256 { get; set; } = "";
        public int BiosSize { get; set; }
    }

    private string Root => Path.Combine(RewindData.DirectoryPath, "games", userId);

    public List<LocalGame> List()
    {
        if (!Directory.Exists(Root))
            return [];
        var games = new List<LocalGame>();
        foreach (var directory in Directory.EnumerateDirectories(Root))
        {
            var game = ReadMetadata(Path.GetFileName(directory));
            if (game is not null)
                games.Add(game);
        }
        return games.OrderByDescending(game => game.LastPlayed).ThenBy(game => game.Title).ToList();
    }

    public LocalGame? Find(string id) => Hex64.IsMatch(id) ? ReadMetadata(id) : null;

    public LocalGame Install(CatalogGame entry, byte[] data, byte[]? bios = null)
    {
        if (data.Length != entry.Size || data.Length is < 16 or > MaxRomBytes)
            throw new InvalidDataException("下载的游戏大小与游戏库不一致。");
        var digest = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        if (digest != entry.Id)
            throw new InvalidDataException("下载的游戏校验失败，请重试。");
        var detected = entry.IsArcade ? ArcadeFileName(entry, data) : DetectFileName(data);
        if (entry.Platform == "fc" && detected != "game.nes")
            throw new InvalidDataException("FC 游戏目录中的文件格式无效。");
        string? biosPath = null;
        byte[]? verifiedBios = null;
        if (entry.Platform == "neogeo")
        {
            if (bios is null || bios.Length != entry.BiosSize || entry.BiosSize is < 1 or > MaxBiosBytes ||
                entry.BiosFileName != "neogeo.zip" || entry.BiosSha256.Length != 64)
                throw new InvalidDataException("Neo Geo BIOS 缺失或大小与游戏库不一致。");
            var biosDigest = Convert.ToHexString(SHA256.HashData(bios)).ToLowerInvariant();
            if (biosDigest != entry.BiosSha256)
                throw new InvalidDataException("Neo Geo BIOS 校验失败，请重试。");
            verifiedBios = bios;
            biosPath = entry.BiosFileName;
        }
        var folder = Path.Combine(Root, entry.Id);
        Directory.CreateDirectory(folder);
        var existing = ReadMetadata(entry.Id);
        foreach (var stale in Directory.EnumerateFiles(folder))
        {
            var name = Path.GetFileName(stale);
            if (name == "game.json")
                continue;
            if (!string.Equals(name, detected, StringComparison.Ordinal) &&
                !string.Equals(name, biosPath, StringComparison.Ordinal))
                File.Delete(stale);
        }
        var path = Path.Combine(folder, detected);
        WriteAtomically(path, data);
        if (verifiedBios is not null && biosPath is not null)
            WriteAtomically(Path.Combine(folder, biosPath), verifiedBios);
        var metadata = new GameMetadata
        {
            Title = entry.Title,
            Platform = entry.Platform,
            Size = data.Length,
            FileName = detected,
            LastPlayed = existing?.LastPlayed ?? 0,
            CoverSha256 = entry.CoverSha256,
            BiosFileName = entry.Platform == "neogeo" ? entry.BiosFileName : "",
            BiosSha256 = entry.Platform == "neogeo" ? entry.BiosSha256 : "",
            BiosSize = entry.Platform == "neogeo" ? entry.BiosSize : 0,
        };
        WriteAtomically(Path.Combine(folder, "game.json"), JsonSerializer.SerializeToUtf8Bytes(metadata, JsonOptions));
        return new LocalGame(entry.Id, entry.Title, data.Length, path, metadata.LastPlayed, entry.CoverSha256, entry.Platform);
    }

    public void MarkPlayed(string id)
    {
        if (!Hex64.IsMatch(id))
            return;
        var folder = Path.Combine(Root, id);
        var metadataPath = Path.Combine(folder, "game.json");
        if (!File.Exists(metadataPath))
            return;
        try
        {
            var metadata = JsonSerializer.Deserialize<GameMetadata>(File.ReadAllBytes(metadataPath), JsonOptions);
            if (metadata is null)
                return;
            metadata.LastPlayed = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            WriteAtomically(metadataPath, JsonSerializer.SerializeToUtf8Bytes(metadata, JsonOptions));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            System.Diagnostics.Trace.TraceWarning("Unable to mark Rewind game played: {0}", error);
        }
    }

    public void Delete(string id)
    {
        if (!Hex64.IsMatch(id))
            throw new InvalidDataException("游戏 ID 无效。");
        var folder = Path.Combine(Root, id);
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    private LocalGame? ReadMetadata(string id)
    {
        if (!Hex64.IsMatch(id))
            return null;
        var folder = Path.Combine(Root, id);
        var metadataPath = Path.Combine(folder, "game.json");
        if (!File.Exists(metadataPath))
            return null;
        try
        {
            var metadata = JsonSerializer.Deserialize<GameMetadata>(File.ReadAllBytes(metadataPath), JsonOptions);
            if (metadata is null || string.IsNullOrWhiteSpace(metadata.Title)
                || metadata.Size is < 16 or > MaxRomBytes
                || string.IsNullOrWhiteSpace(metadata.FileName)
                || !string.Equals(Path.GetFileName(metadata.FileName), metadata.FileName, StringComparison.Ordinal))
                return null;
            var platform = string.IsNullOrWhiteSpace(metadata.Platform)
                ? (Path.GetExtension(metadata.FileName).ToLowerInvariant() == ".nes" ? "fc" : "arcade")
                : metadata.Platform;
            if (platform is not ("fc" or "arcade" or "neogeo"))
                return null;
            if (platform != "fc" && (!ArchiveNamePattern.IsMatch(metadata.FileName)
                || Path.GetExtension(metadata.FileName) is not (".zip" or ".7z")))
                return null;
            var path = Path.Combine(folder, metadata.FileName);
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != metadata.Size)
                return null;
            if (platform == "neogeo")
            {
                if (metadata.BiosFileName != "neogeo.zip" || metadata.BiosSize is < 1 or > MaxBiosBytes
                    || !Hex64.IsMatch(metadata.BiosSha256))
                    return null;
                var bios = new FileInfo(Path.Combine(folder, metadata.BiosFileName));
                if (!bios.Exists || bios.Length != metadata.BiosSize)
                    return null;
            }
            return new LocalGame(id, metadata.Title, metadata.Size, path, metadata.LastPlayed, metadata.CoverSha256, platform);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static string DetectFileName(byte[] data)
    {
        if (data.Length >= 4 && data[0] == 0x4E && data[1] == 0x45 && data[2] == 0x53 && data[3] == 0x1A)
            return "game.nes";
        if (data.Length >= 4 && data[0] == 0x50 && data[1] == 0x4B && data[2] == 0x03 && data[3] == 0x04)
            return "game.zip";
        if (data.Length >= 6 && data[0] == 0x37 && data[1] == 0x7A && data[2] == 0xBC && data[3] == 0xAF
            && data[4] == 0x27 && data[5] == 0x1C)
            return "game.7z";
        throw new InvalidDataException("下载的游戏文件格式不受支持。");
    }

    private static string ArcadeFileName(CatalogGame entry, byte[] data)
    {
        var name = entry.FileName;
        if (!ArchiveNamePattern.IsMatch(name) || !string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal))
            throw new InvalidDataException("街机 ROM 集文件名无效。");
        var extension = Path.GetExtension(name);
        var valid = extension switch
        {
            ".zip" => data.Length >= 4 && data[0] == 0x50 && data[1] == 0x4B,
            ".7z" => data.Length >= 6 && data[0] == 0x37 && data[1] == 0x7A && data[2] == 0xBC && data[3] == 0xAF
                && data[4] == 0x27 && data[5] == 0x1C,
            _ => false,
        };
        if (!valid)
            throw new InvalidDataException("下载的街机 ROM 集格式无效。");
        return name;
    }

    private static void WriteAtomically(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, data);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
