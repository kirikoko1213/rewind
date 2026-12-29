using System.IO;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;
using System.Windows.Media;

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

    // Sample a thumbnail so the banner and lobby cards can use the cover's own palette.
    internal static Color ColorOf(BitmapSource image, Color fallback)
    {
        var thumb = new TransformedBitmap(image, new ScaleTransform(10.0 / image.PixelWidth, 10.0 / image.PixelHeight));
        var pixels = new FormatConvertedBitmap(thumb, PixelFormats.Bgra32, null, 0);
        var stride = pixels.PixelWidth * 4;
        var bytes = new byte[stride * pixels.PixelHeight];
        pixels.CopyPixels(bytes, stride, 0);
        int r = 0, g = 0, b = 0, total = 0;
        for (int i = 0; i < bytes.Length; i += 4)
        {
            if (bytes[i + 3] < 128) continue;
            var max = Math.Max(bytes[i], Math.Max(bytes[i + 1], bytes[i + 2]));
            var min = Math.Min(bytes[i], Math.Min(bytes[i + 1], bytes[i + 2]));
            var weight = max - min;
            r += bytes[i + 2] * weight;
            g += bytes[i + 1] * weight;
            b += bytes[i] * weight;
            total += weight;
        }
        return total < 600 ? fallback : Color.FromRgb((byte)(r / total), (byte)(g / total), (byte)(b / total));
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
