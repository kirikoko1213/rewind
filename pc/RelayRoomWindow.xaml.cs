using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;

namespace Rewind.Pc;

public partial class RelayRoomWindow : Window
{
    private readonly CancellationTokenSource close = new();
    private bool closed;

    internal OnlineAccount? Account { get; private set; }
    internal RelayRoom? Room { get; private set; }

    internal RelayRoomWindow(OnlineAccount? account)
    {
        InitializeComponent();
        Account = account;
        serverText.Text = account?.Server.ToString() ?? "";
        createRoom.Checked += ChangeMode;
        joinRoom.Checked += ChangeMode;
        ShowAccount();
    }

    private void ShowAccount()
    {
        signInFields.Visibility = Account is null ? Visibility.Visible : Visibility.Collapsed;
        roomFields.Visibility = Account is null ? Visibility.Collapsed : Visibility.Visible;
        if (Account is not null)
        {
            accountText.Text = $"{Account.Username} · {Account.Server.Host}";
            serverText.Text = Account.Server.ToString();
            userText.Text = Account.Username;
        }
        signInButton.IsDefault = Account is null;
        roomButton.IsDefault = Account is not null;
    }

    private async void SignIn(object sender, RoutedEventArgs args)
    {
        var password = passwordText.Password;
        passwordText.Clear();
        await AccountAction(async () =>
        {
            Account = await OnlineAccount.SignIn(serverText.Text, userText.Text, password, close.Token);
        });
    }

    private async void SignOut(object sender, RoutedEventArgs args)
    {
        if (Account is not { } account)
            return;
        await AccountAction(async () =>
        {
            await account.SignOut(close.Token);
            Account = null;
        });
    }

    private async Task AccountAction(Func<Task> action)
    {
        signInButton.IsEnabled = signOutButton.IsEnabled = roomButton.IsEnabled = false;
        errorText.Text = "";
        try
        {
            await action();
            if (!closed)
                ShowAccount();
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or HttpRequestException or JsonException or OperationCanceledException)
        {
            if (!closed)
                errorText.Text = error is HttpRequestException or JsonException or OperationCanceledException
                    ? "无法访问 Rewind 账号服务，请检查后端地址和网络。" : error.Message;
        }
        finally
        {
            signInButton.IsEnabled = signOutButton.IsEnabled = roomButton.IsEnabled = true;
        }
    }

    private void ChangeMode(object sender, RoutedEventArgs args)
    {
        joinFields.Visibility = joinRoom.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        errorText.Text = "";
    }

    private void Confirm(object sender, RoutedEventArgs args)
    {
        if (Account is not { } account)
            return;
        var host = createRoom.IsChecked == true;
        var code = codeText.Text.Trim().ToLowerInvariant();
        if (!host && !RoomCode.IsValid(code))
        {
            errorText.Text = "请输入房主给你的 16 位房间码。";
            return;
        }
        Room = new RelayRoom(host, account, host ? null : code);
        DialogResult = true;
    }

    protected override void OnClosed(EventArgs args)
    {
        closed = true;
        close.Cancel();
        close.Dispose();
        base.OnClosed(args);
    }
}
