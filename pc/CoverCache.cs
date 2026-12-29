using System.IO;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;

namespace Rewind.Pc;

// Accessed on the UI thread. Share in-flight requests between tiles and the preview.
internal sealed class CoverCache(OnlineAccount account, CancellationToken lifetime)
{
    private readonly SemaphoreSlim slots = new(4);
    private readonly Dictionary<string, Task<BitmapSource?>> requests = new();

    public async Task<BitmapSource?> Get(string id, string hash)
    {
        if (hash is not { Length: 64 } || !hash.All(char.IsAsciiHexDigit))
            return null;
        if (!requests.TryGetValue(hash, out var task))
        {
            task = Task.Run(() => Load(id, hash));
            requests.Add(hash, task);
        }
        var result = await task;
        if (result is null && requests.GetValueOrDefault(hash) == task)
            requests.Remove(hash);
        while (requests.Count > 48 && requests.First().Value.IsCompleted)
            requests.Remove(requests.First().Key);
        return result;
    }

    private async Task<BitmapSource?> Load(string id, string hash)
    {
        try
        {
            await slots.WaitAsync(lifetime);
            try
            {
                var path = Path.Combine(RewindData.DirectoryPath, "covers", hash);
                var file = new FileInfo(path);
                if (file.Exists && file.Length <= OnlineAccount.MaxCoverBytes)
                {
                    var cached = await File.ReadAllBytesAsync(path, lifetime);
                    if (Convert.ToHexStringLower(SHA256.HashData(cached)) == hash)
                        return Decode(cached);
                }
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                var bytes = await account.DownloadCover(id, hash, timeout.Token);
                var image = Decode(bytes);
                try
                {
                    RewindData.WriteAtomically(path, temp => File.WriteAllBytes(temp, bytes), overwrite: true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Display the image even if the cache is read-only.
                }
                return image;
            }
            finally { slots.Release(); }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Artwork is optional. Keep the title tile on network or codec errors.
            return null;
        }
    }

    private static BitmapSource Decode(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        if (frame.PixelWidth is < 1 or > 4096 || frame.PixelHeight is < 1 or > 4096)
            throw new InvalidDataException();
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        if (frame.PixelWidth >= frame.PixelHeight)
            image.DecodePixelWidth = Math.Min(frame.PixelWidth, 640);
        else
            image.DecodePixelHeight = Math.Min(frame.PixelHeight, 640);
        image.EndInit();
        image.Freeze();
        return image;
    }
}
