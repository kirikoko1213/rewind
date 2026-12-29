using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rewind.Pc;

internal sealed record CatalogGame(string Id, string Title, int Size, string GameId, string CoverSha256, string CheatRevision,
    string Platform = "fc", string FileName = "", string Machine = "fc")
{
    public bool IsArcade => Platform == "arcade";
    public string PlatformName => Platforms.TryParseStorageKey(Platform, out var platform) ? Platforms.Get(platform).Name : Platform;
}
internal sealed record LobbyRoom(string Id, string GameId, string GameTitle, string Host, long CreatedAt);

internal sealed record RemoteCheatEntry(string Group, string Title, int[] Writes);

internal sealed record RemoteCheatPack(string Revision, List<RemoteCheatEntry> Entries);

internal sealed class CloudAuthException(string message) : Exception(message);

internal sealed class OnlineAccount
{
    private const int MaxRomBytes = 128 * 1024 * 1024;
    private static readonly Regex Hex32 = new("^[0-9a-f]{32}$", RegexOptions.Compiled);
    private static readonly Regex Hex64 = new("^[0-9a-f]{64}$", RegexOptions.Compiled);
    private static readonly Regex ArchiveNamePattern = new("^[a-z0-9][a-z0-9._-]{0,119}$", RegexOptions.Compiled);
    private static readonly Regex UsernamePattern = new("^[a-z0-9_]{3,32}$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly HttpClient Api = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(15),
    };
    private static readonly HttpClient Asset = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromMinutes(2),
    };

    private sealed record AccountUser(string? Id, string? Username);
    private sealed record SignInResponse(AccountUser? User, string? Session, long ExpiresAt);
    private sealed record GameDto(string? Id, string? Title, int Size, string? GameId, string? CoverSha256, string? CheatRevision,
        string? Platform, string? FileName, string? Machine);
    private sealed record GameListResponse(List<GameDto>? Games);
    private sealed record LobbyRoomDto(string? Id, string? GameId, string? GameTitle, string? Host, long CreatedAt, string? CheatSummary = null);
    private sealed record LobbyListResponse(List<LobbyRoomDto>? Rooms);
    private sealed record CheatEntryDto(string? Group, string? Title, int[]? Writes);
    private sealed record CheatPackDto(string? Revision, List<CheatEntryDto>? Entries);

    private sealed class StoredSession
    {
        public int Version { get; set; } = 1;
        public string Server { get; set; } = "";
        public string UserId { get; set; } = "";
        public string Username { get; set; } = "";
        public string Session { get; set; } = "";
        public long ExpiresAt { get; set; }
    }

    public static Uri BaseUri { get; } = ResolveServer();
    public Uri Server => BaseUri;
    public string UserId { get; }
    public string Username { get; }
    public string Session { get; }
    public long ExpiresAt { get; }

    private OnlineAccount(string userId, string username, string session, long expiresAt)
    {
        UserId = userId;
        Username = username;
        Session = session;
        ExpiresAt = expiresAt;
    }

    private static Uri ResolveServer()
    {
        var metadata = typeof(OnlineAccount).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .ToDictionary(attribute => attribute.Key, attribute => attribute.Value);
        metadata.TryGetValue("RewindCloudUrl", out var url);
        if (string.IsNullOrWhiteSpace(url))
            url = "http://127.0.0.1:18766";
        if (!Uri.TryCreate(url.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var server) ||
            (server.Scheme != Uri.UriSchemeHttp && server.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrEmpty(server.Host) || server.UserInfo.Length != 0 ||
            server.Query.Length != 0 || server.Fragment.Length != 0)
            throw new InvalidOperationException("Rewind 云端服务地址配置无效。");
        return server;
    }

    public static OnlineAccount? Load()
    {
        if (RewindData.ReadSession() is not { Length: > 0 } json)
            return null;
        try
        {
            var stored = JsonSerializer.Deserialize<StoredSession>(json, JsonOptions);
            if (stored is null || stored.Version != 1
                || !string.Equals(stored.Server, BaseUri.AbsoluteUri, StringComparison.OrdinalIgnoreCase)
                || stored.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                || !Hex32.IsMatch(stored.UserId)
                || !UsernamePattern.IsMatch(stored.Username)
                || !Hex64.IsMatch(stored.Session))
            {
                RewindData.ClearSession();
                return null;
            }
            return new OnlineAccount(stored.UserId, stored.Username, stored.Session, stored.ExpiresAt);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            RewindData.ClearSession();
            return null;
        }
    }

    public static async Task<OnlineAccount> SignIn(string username, string password, bool register, CancellationToken token)
    {
        var path = register ? "v1/auth/register" : "v1/auth/login";
        using var response = await Api.PostAsJsonAsync(new Uri(BaseUri, path),
            new { username = username.Trim(), password }, JsonOptions, token);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new InvalidOperationException("用户名或密码有误。");
        if (response.StatusCode == HttpStatusCode.BadRequest)
            throw new InvalidOperationException("用户名需为 3–32 位字母、数字或下划线，密码至少 8 个字符。");
        if (response.StatusCode == HttpStatusCode.Conflict)
            throw new InvalidOperationException("该用户名已被注册。");
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new InvalidOperationException("操作过于频繁，请稍后重试。");
        if (!response.IsSuccessStatusCode)
            throw new IOException($"请求失败，服务器返回 {(int)response.StatusCode}。");
        var result = await response.Content.ReadFromJsonAsync<SignInResponse>(JsonOptions, token);
        if (result?.User is null || string.IsNullOrEmpty(result.User.Id) || !Hex32.IsMatch(result.User.Id)
            || string.IsNullOrEmpty(result.User.Username) || !UsernamePattern.IsMatch(result.User.Username)
            || string.IsNullOrEmpty(result.Session) || !Hex64.IsMatch(result.Session)
            || result.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            throw new InvalidDataException("服务器没有返回有效的账号会话。");
        var account = new OnlineAccount(result.User.Id, result.User.Username, result.Session, result.ExpiresAt);
        account.Save();
        return account;
    }

    public async Task SignOut(CancellationToken token)
    {
        try
        {
            using var request = Request(HttpMethod.Post, "v1/auth/logout");
            using var response = await Api.SendAsync(request, token);
        }
        catch (Exception)
        {
            // The server session can expire on its own; local sign-out already completed.
        }
    }

    public static void ClearSavedSession() => RewindData.ClearSession();

    private void Save()
    {
        var stored = new StoredSession
        {
            Server = BaseUri.AbsoluteUri,
            UserId = UserId,
            Username = Username,
            Session = Session,
            ExpiresAt = ExpiresAt,
        };
        RewindData.SaveSession(JsonSerializer.Serialize(stored, JsonOptions));
    }

    private HttpRequestMessage Request(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, new Uri(BaseUri, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Session);
        return request;
    }

    public async Task<List<CatalogGame>> ListGames(CancellationToken token)
    {
        // Include the old neogeo filter so a previous backend still returns
        // those games; the updated backend folds that alias into arcade.
        using var response = await Api.SendAsync(Request(HttpMethod.Get,
            "v1/games?platform=fc&platform=arcade&platform=neogeo"), token);
        await EnsureSuccess(response, "读取游戏库");
        var document = await response.Content.ReadFromJsonAsync<GameListResponse>(JsonOptions, token);
        if (document?.Games is null)
            throw new InvalidDataException("云端游戏目录无效。");
        var games = new List<CatalogGame>();
        foreach (var item in document.Games)
        {
            if (item is null)
                continue;
            var id = item.Id ?? "";
            var gameId = item.GameId ?? "";
            var cover = item.CoverSha256 ?? "";
            var cheats = item.CheatRevision ?? "";
            if (!Hex64.IsMatch(id) || item.Size is < 16 or > MaxRomBytes)
                throw new InvalidDataException("云端游戏目录无效。");
            if (gameId.Length > 0 && !Hex32.IsMatch(gameId))
                throw new InvalidDataException("云端游戏 ID 无效。");
            if ((cover.Length > 0 && !Hex64.IsMatch(cover)) || (cheats.Length > 0 && !Hex64.IsMatch(cheats)))
                throw new InvalidDataException("云端游戏资源版本无效。");
            // An older backend has no platform fields and only serves FC games.
            // The previous release also used platform=neogeo; fold that into
            // the single arcade category while keeping its control profile.
            var reportedPlatform = string.IsNullOrWhiteSpace(item.Platform) ? "fc" : item.Platform.Trim().ToLowerInvariant();
            var fileName = item.FileName?.Trim() ?? "";
            string platform, machine;
            if (reportedPlatform == "fc")
            {
                platform = "fc";
                machine = "fc";
                fileName = "game.nes";
            }
            else if (reportedPlatform is "arcade" or "neogeo")
            {
                platform = "arcade";
                var reportedMachine = item.Machine?.Trim().ToLowerInvariant() ?? "";
                machine = reportedPlatform == "neogeo" || reportedMachine == "neogeo" ? "neogeo" : "arcade";
                if (!ArchiveNamePattern.IsMatch(fileName) || Path.GetExtension(fileName) is not (".zip" or ".7z"))
                    throw new InvalidDataException("街机 ROM 集文件名无效。");
            }
            else
                continue;
            var title = string.IsNullOrWhiteSpace(item.Title) ? "游戏" : item.Title.Trim();
            games.Add(new CatalogGame(id, title, item.Size, gameId, cover, cheats, platform, fileName, machine));
        }
        return games.DistinctBy(game => game.Id).ToList();
    }

    public async Task<RemoteCheatPack> DownloadCheats(CatalogGame game, CancellationToken token)
    {
        if ((game.Platform != "fc" && game.Platform != "arcade") || game.CheatRevision.Length == 0)
            throw new InvalidDataException("该游戏暂未提供金手指。");
        var maxWrite = game.Platform == "arcade" ? 0xFFFFFF : 0x27FFFF;
        using var response = await Api.SendAsync(Request(HttpMethod.Get, $"v1/games/{game.Id}/cheats"), token);
        await EnsureSuccess(response, "读取金手指");
        var document = await response.Content.ReadFromJsonAsync<CheatPackDto>(JsonOptions, token);
        if (document?.Entries is null || document.Revision != game.CheatRevision || document.Entries.Count == 0 || document.Entries.Count > 256)
            throw new InvalidDataException("金手指版本与游戏目录不一致，请刷新游戏库后重试。");
        var entries = new List<RemoteCheatEntry>(document.Entries.Count);
        foreach (var item in document.Entries)
        {
            var group = item.Group?.Trim() ?? "";
            var title = item.Title?.Trim() ?? "";
            var writes = item.Writes ?? [];
            if (group.Length == 0 || title.Length == 0 || writes.Length == 0 || writes.Length > 128 ||
                writes.Any(write => write < 0 || write > maxWrite))
                throw new InvalidDataException("服务器返回的金手指数据无效。");
            entries.Add(new RemoteCheatEntry(group, title, writes));
        }
        return new RemoteCheatPack(document.Revision, entries);
    }

    public Task<byte[]> DownloadRom(CatalogGame game, CancellationToken token) =>
        DownloadAsset($"v1/games/{game.Id}/rom", game.Size, game.Id, "游戏", "下载游戏", token);

    public const int MaxCoverBytes = 5 * 1024 * 1024;

    public Task<byte[]> DownloadCover(string id, string digest, CancellationToken token) =>
        DownloadAsset($"v1/games/{id}/cover", null, digest, "封面", "下载封面", token);

    private async Task<byte[]> DownloadAsset(string path, int? size, string digest, string kind, string action, CancellationToken token)
    {
        using var response = await Api.SendAsync(Request(HttpMethod.Get, path),
            HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode is HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect
            or HttpStatusCode.Found or HttpStatusCode.SeeOther)
        {
            var location = response.Headers.Location ?? throw new InvalidDataException("下载地址缺失。");
            if (!location.IsAbsoluteUri)
                location = new Uri(BaseUri, location);
            if (!IsWebAddress(location))
                throw new InvalidDataException("云端资源的下载地址无效。");
            using var assetResponse = await SendAsset(location, token);
            if (!assetResponse.IsSuccessStatusCode)
                throw new IOException($"{kind}下载失败，服务器返回 {(int)assetResponse.StatusCode}。");
            return await ReadVerifiedAsset(assetResponse, size, digest, kind, token);
        }
        await EnsureSuccess(response, action);
        return await ReadVerifiedAsset(response, size, digest, kind, token);
    }

    private static async Task<HttpResponseMessage> SendAsset(Uri location, CancellationToken token)
    {
        // The Windows Schannel client can fail on some machines for HTTPS assets. The
        // Rewind backend is HTTP-first, so try the same signed OSS URL over HTTP first.
        if (location.Scheme == Uri.UriSchemeHttps)
        {
            var plain = new UriBuilder(location) { Scheme = Uri.UriSchemeHttp, Port = -1 }.Uri;
            try
            {
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
                attempt.CancelAfter(TimeSpan.FromSeconds(20));
                using var request = new HttpRequestMessage(HttpMethod.Get, plain);
                var response = await Asset.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attempt.Token);
                if (response.IsSuccessStatusCode)
                    return response;
                response.Dispose();
            }
            catch (HttpRequestException)
            {
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
            }
        }
        using var httpsRequest = new HttpRequestMessage(HttpMethod.Get, location);
        return await Asset.SendAsync(httpsRequest, HttpCompletionOption.ResponseHeadersRead, token);
    }

    private static async Task<byte[]> ReadVerifiedAsset(HttpResponseMessage response, int? size, string digest, string kind, CancellationToken token)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var memory = new MemoryStream(size ?? 0);
        var buffer = new byte[64 * 1024];
        while (true)
        {
            var count = await stream.ReadAsync(buffer, token);
            if (count == 0)
                break;
            if (memory.Length + count > (size ?? MaxCoverBytes))
                throw new InvalidDataException($"下载的{kind}大小与游戏库不一致。");
            memory.Write(buffer, 0, count);
        }
        if (size.HasValue && memory.Length != size)
            throw new InvalidDataException($"下载的{kind}大小与游戏库不一致。");
        var data = memory.ToArray();
        var actual = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        if (actual != digest)
            throw new InvalidDataException($"下载的{kind}校验失败，请重试。");
        return data;
    }

    public async Task<List<LobbyRoom>> ListRooms(CancellationToken token)
    {
        using var response = await Api.SendAsync(Request(HttpMethod.Get, "v1/netplay/rooms"), token);
        await EnsureSuccess(response, "读取联机大厅");
        var document = await response.Content.ReadFromJsonAsync<LobbyListResponse>(JsonOptions, token);
        if (document?.Rooms is null)
            throw new InvalidDataException("联机大厅数据无效。");
        var rooms = new List<LobbyRoom>();
        foreach (var item in document.Rooms)
        {
            if (item is null)
                continue;
            var id = item.Id ?? "";
            var gameId = item.GameId ?? "";
            var title = item.GameTitle ?? "";
            var host = item.Host ?? "";
            var cheatSummary = item.CheatSummary ?? "";
            if (!Regex.IsMatch(id, "^[0-9a-f]{16}$") || !Hex64.IsMatch(gameId)
                || string.IsNullOrWhiteSpace(title) || title.Length > 160
                || !UsernamePattern.IsMatch(host) || item.CreatedAt <= 0 || cheatSummary.Length > 160)
                throw new InvalidDataException("联机大厅数据无效。");
            // Older relays may still list rooms requiring shared cheat configuration.
            if (cheatSummary.Length == 0)
                rooms.Add(new LobbyRoom(id, gameId, title, host, item.CreatedAt));
        }
        return rooms.DistinctBy(room => room.Id).ToList();
    }

    private static bool IsWebAddress(Uri uri) =>
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        !string.IsNullOrEmpty(uri.Host) && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0;

    private static async Task EnsureSuccess(HttpResponseMessage response, string action)
    {
        if (response.IsSuccessStatusCode)
            return;
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new CloudAuthException("登录已失效，请重新登录。");
        var detail = await ReadError(response);
        var message = response.StatusCode switch
        {
            HttpStatusCode.Forbidden => $"{action}失败：没有权限。",
            HttpStatusCode.NotFound => $"{action}失败：内容不存在或已下架。",
            HttpStatusCode.TooManyRequests => $"{action}失败：操作过于频繁，请稍后重试。",
            _ => $"{action}失败，服务器返回 {(int)response.StatusCode}。",
        };
        throw new IOException(string.IsNullOrWhiteSpace(detail) ? message : $"{message} {detail}");
    }

    private static async Task<string?> ReadError(HttpResponseMessage response)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync();
            if (text.Length > 4096)
                text = text[..4096];
            using var document = JsonDocument.Parse(text);
            return document.RootElement.TryGetProperty("error", out var error) ? error.GetString() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}

internal sealed record RelayRoom(bool Host, OnlineAccount Account, string? Code, string GameId, string GameTitle) : GameRoom(Host);
