using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Velopack;
using Velopack.Logging;
using Velopack.Sources;

namespace Rewind.Pc;

internal sealed class RewindUpdateManager(IUpdateSource source) : UpdateManager(source)
{
    public static RewindUpdateManager Create()
    {
        var metadata = typeof(RewindUpdateManager).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .ToDictionary(attribute => attribute.Key, attribute => attribute.Value);
        metadata.TryGetValue("RewindUpdateUrl", out var url);
        metadata.TryGetValue("RewindUpdatePublicKey", out var publicKey);
        if (url is null && publicKey is null)
        {
            var loopback = new Uri("http://127.0.0.1:18767/");
            return new(new SimpleWebSource(loopback, new UpdateDownloader(loopback), timeout: 1));
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var root) || root.Scheme != Uri.UriSchemeHttps
            || root.UserInfo.Length != 0 || root.Query.Length != 0 || root.Fragment.Length != 0
            || !root.AbsolutePath.EndsWith('/') || string.IsNullOrWhiteSpace(publicKey))
            throw new InvalidOperationException("The signed HTTPS update source is misconfigured.");

        return new(new SignedSource(root, Convert.FromBase64String(publicKey)));
    }

    public async Task VerifyBeforeInstall(VelopackAsset release, CancellationToken cancellationToken)
    {
        if (Source is not SignedSource)
            return;

        var path = Path.Combine(Locator.PackagesDir!, release.FileName);
        bool valid;
        await using (var package = File.OpenRead(path))
        {
            valid = package.Length == release.Size
                && Convert.ToHexString(await SHA256.HashDataAsync(package, cancellationToken))
                    .Equals(release.SHA256, StringComparison.OrdinalIgnoreCase);
        }
        if (!valid)
        {
            File.Delete(path);
            throw new CryptographicException("The staged update package does not match the signed SHA-256 digest.");
        }
    }

    private sealed class SignedSource(Uri root, byte[] publicKey) : IUpdateSource
    {
        private readonly UpdateDownloader downloader = new(root);

        public async Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId,
            string channel, Guid? stagingId, VelopackAsset? latestLocalRelease)
        {
            if (appId != "Rewind" || channel != "win-x64")
                throw new InvalidOperationException("This update source is for Rewind Windows x64.");

            using var http = new HttpClient(UpdateDownloader.CreateHandler(root))
            {
                MaxResponseContentBufferSize = 1024 * 1024,
                Timeout = TimeSpan.FromSeconds(15),
            };
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(root, "releases.win-x64.signed.json"));
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
            using var response = await http.SendAsync(request).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var data = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);

            using var envelope = JsonDocument.Parse(data);
            var payload = envelope.RootElement.GetProperty("payload").GetBytesFromBase64();
            var signature = envelope.RootElement.GetProperty("signature").GetBytesFromBase64();
            using var verifier = RSA.Create();
            verifier.ImportSubjectPublicKeyInfo(publicKey, out _);
            if (!verifier.VerifyData(payload, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
                throw new CryptographicException("The update index signature is invalid.");

            var feed = VelopackAssetFeed.FromJson(Encoding.UTF8.GetString(payload));
            if (feed.Assets is not [var release] || release.PackageId != appId || release.Type != VelopackAssetType.Full
                || release.Size <= 0 || release.FileName != $"Rewind-{release.Version}-win-x64-full.nupkg"
                || release.SHA256 is not { Length: 64 } digest || !digest.All(Uri.IsHexDigit))
                throw new InvalidDataException("The signed update index does not describe a valid Windows x64 package.");

            return feed;
        }

        public Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset releaseEntry, string localFile,
            Action<int> progress, CancellationToken cancelToken)
        {
            var relativePath = $"packages/{releaseEntry.SHA256.ToLowerInvariant()}/{releaseEntry.FileName}";
            return downloader.DownloadFile(new Uri(root, relativePath).AbsoluteUri, localFile, progress, null, 5, cancelToken);
        }
    }

    private sealed class UpdateDownloader(Uri root) : HttpClientFileDownloader
    {
        public static HttpClientHandler CreateHandler(Uri root) => new()
        {
            AllowAutoRedirect = false,
            // OSS direct HTTPS is the release source; do not depend on a user proxy for update checks.
            UseProxy = false,
            UseCookies = false,
        };

        protected override HttpClientHandler CreateHttpClientHandler() => CreateHandler(root);

        public override Task DownloadFile(string url, string targetFile, Action<int> progress,
            IDictionary<string, string>? headers, double timeout, CancellationToken cancelToken = default)
        {
            if (!root.IsBaseOf(new Uri(url)))
                throw new HttpRequestException("The update package must come from the configured update source.");

            return base.DownloadFile(url, targetFile, progress, headers, timeout, cancelToken);
        }
    }
}
