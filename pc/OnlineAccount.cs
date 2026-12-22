using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Rewind.Pc;

internal sealed class OnlineAccount(Uri server, string username, string session)
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(12),
    };

    private sealed record AccountUser(string Username);
    private sealed record SignInResponse(AccountUser User, string Session);

    public Uri Server => server;
    public string Username => username;
    public string Session => session;

    public static async Task<OnlineAccount> SignIn(string address, string username, string password, CancellationToken token)
    {
        if (!Uri.TryCreate(address.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var server) ||
            (server.Scheme != Uri.UriSchemeHttps && !(server.Scheme == Uri.UriSchemeHttp && server.IsLoopback)) ||
            string.IsNullOrEmpty(server.Host) || server.UserInfo.Length != 0 ||
            server.Query.Length != 0 || server.Fragment.Length != 0)
            throw new ArgumentException("请输入 Rewind 后端的 HTTPS 地址。本机开发可用 http://127.0.0.1:18766。");

        using var response = await Http.PostAsJsonAsync(new Uri(server, "v1/auth/login"),
            new { username = username.Trim(), password }, token);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new InvalidOperationException("用户名或密码有误。");
        if (response.StatusCode == HttpStatusCode.BadRequest)
            throw new InvalidOperationException("请检查账号格式和密码长度。");
        if (!response.IsSuccessStatusCode)
            throw new IOException($"登录失败，服务器返回 {(int)response.StatusCode}。");
        var result = await response.Content.ReadFromJsonAsync<SignInResponse>(cancellationToken: token);
        if (result?.User is null || string.IsNullOrEmpty(result.Session) || string.IsNullOrEmpty(result.User.Username))
            throw new InvalidDataException("服务器没有返回有效的账号会话。");
        return new OnlineAccount(server, result.User.Username, result.Session);
    }

    public async Task SignOut(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(server, "v1/auth/logout"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session);
        using var response = await Http.SendAsync(request, token);
        if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.Unauthorized)
            throw new IOException($"退出账号失败，服务器返回 {(int)response.StatusCode}。");
    }
}

internal sealed record RelayRoom(bool Host, OnlineAccount Account, string? Code) : GameRoom(Host);
