using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Rewind.Pc;

public partial class MainWindow
{
    private enum HomeTab { Library, MyGames, Lobby }

    private sealed record LobbyPending(bool Host, LocalGame Game, string? RoomId, string? TargetHost, string CheatSummary = "");

    private static readonly Brush CardBackground =
        new LinearGradientBrush(Color.FromRgb(0x23, 0x2D, 0x40), Color.FromRgb(0x19, 0x21, 0x31), 90);
    private static readonly Brush CardBorder = new SolidColorBrush(Color.FromRgb(0x30, 0x3C, 0x53));
    private static readonly Brush MutedText = new SolidColorBrush(Color.FromRgb(0xAE, 0xB9, 0xCC));
    private static readonly Brush ErrorText = new SolidColorBrush(Color.FromRgb(0xFF, 0x70, 0x77));
    private static readonly Brush ActiveTabBackground = new SolidColorBrush(Color.FromRgb(0x0A, 0x84, 0xFF));
    private static readonly Brush InactiveTabBackground = new SolidColorBrush(Color.FromRgb(0x22, 0x2C, 0x3E));
    private static readonly Brush ActiveTabForeground = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
    private static readonly Brush InactiveTabForeground = new SolidColorBrush(Color.FromRgb(0xC8, 0xD1, 0xE0));
    private static readonly string[] PlatformOrder = ["fc", "arcade"];

    private GameStore? gameStore;
    private HomeTab activeTab = HomeTab.Library;
    private List<CatalogGame> catalog = [];
    private List<LocalGame> localGames = [];
    private List<LobbyRoom> lobbyRooms = [];
    private bool catalogLoading;
    private bool catalogLoaded;
    private string selectedCategory = "fc";
    private readonly Dictionary<string, Dictionary<string, int>> cheatSelections = new();
    private readonly Dictionary<string, (string Revision, CheatPack Pack)> remoteCheats = new();
    private string? catalogError;
    private string? downloadError;
    private string? downloadingId;
    private bool lobbyRefreshing;
    private string? lobbyError;
    private CancellationTokenSource? lobbyConnection;
    private LobbyPending? pendingLobby;
    private DispatcherTimer? lobbyTimer;
    private bool loginRegistering;
    private bool loginBusy;

    private void ShowLogin(string? message = null)
    {
        selectedCategory = "fc";
        if (librarySearchBox is not null)
            librarySearchBox.Text = string.Empty;
        loginView.Visibility = Visibility.Visible;
        homeView.Visibility = Visibility.Collapsed;
        gameView.Visibility = Visibility.Collapsed;
        statusBar.Visibility = Visibility.Collapsed;
        mainMenu.Visibility = Visibility.Collapsed;
        controlsText.Visibility = Visibility.Collapsed;
        loginError.Text = message ?? "";
        loginPassword.Clear();
        loginConfirm.Clear();
        loginRegistering = false;
        loginBusy = false;
        loginButton.IsEnabled = true;
        UpdateLoginUi();
        if (IsLoaded)
            loginUsername.Focus();
    }

    private void UpdateLoginUi()
    {
        loginTitle.Text = loginRegistering ? "注册账号" : "登录账号";
        loginConfirmPanel.Visibility = loginRegistering ? Visibility.Visible : Visibility.Collapsed;
        loginButton.Content = loginRegistering ? "注册并登录" : "登录";
        loginSwitchButton.Content = loginRegistering ? "已有账号，去登录" : "创建账号";
    }

    private void ToggleRegister(object sender, RoutedEventArgs args)
    {
        if (loginBusy)
            return;
        loginRegistering = !loginRegistering;
        loginError.Text = "";
        UpdateLoginUi();
    }

    private async void SubmitLogin(object sender, RoutedEventArgs args)
    {
        if (loginBusy)
            return;
        var username = loginUsername.Text.Trim();
        var password = loginPassword.Password;
        if (username.Length == 0 || password.Length == 0)
        {
            loginError.Text = "请输入用户名和密码。";
            return;
        }
        if (loginRegistering && password != loginConfirm.Password)
        {
            loginError.Text = "两次输入的密码不一致。";
            return;
        }
        loginBusy = true;
        loginButton.IsEnabled = false;
        loginButton.Content = "请稍候…";
        loginError.Text = "";
        try
        {
            var signedIn = await OnlineAccount.SignIn(username, password, loginRegistering, lifetime.Token);
            if (windowClosed)
                return;
            account = signedIn;
            loginPassword.Clear();
            loginConfirm.Clear();
            EnterHome();
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or HttpRequestException
            or InvalidDataException or JsonException or OperationCanceledException)
        {
            if (!windowClosed && !lifetime.IsCancellationRequested)
                loginError.Text = error is HttpRequestException or JsonException or OperationCanceledException
                    ? "无法访问 Rewind 账号服务，请检查网络。" : error.Message;
        }
        finally
        {
            loginBusy = false;
            if (!windowClosed)
            {
                loginButton.IsEnabled = true;
                UpdateLoginUi();
            }
        }
    }

    private void EnterHome()
    {
        if (account is not { } current || windowClosed)
            return;
        gameStore = new GameStore(current.UserId);
        loginView.Visibility = Visibility.Collapsed;
        homeView.Visibility = Visibility.Visible;
        gameView.Visibility = Visibility.Collapsed;
        statusBar.Visibility = Visibility.Visible;
        mainMenu.Visibility = Visibility.Visible;
        controlsText.Visibility = Visibility.Collapsed;
        accountText.Text = $"{current.Username} · {current.Server.Host}";
        catalog = [];
        localGames = [];
        lobbyRooms = [];
        catalogLoaded = false;
        catalogLoading = false;
        catalogError = null;
        downloadError = null;
        lobbyError = null;
        downloadingId = null;
        pendingLobby = null;
        statusText.Text = $"已登录：{current.Username}";
        SelectTab(HomeTab.Library);
        RefreshMyGamesView();
        StartLobbyTimer();
        UpdateHomeMenuState();
        _ = RefreshCatalogAsync(showError: true);
        _ = RefreshLobbyAsync(showError: false);
    }

    private void ShowHome()
    {
        if (windowClosed)
            return;
        if (account is null)
        {
            ShowLogin();
            return;
        }
        loginView.Visibility = Visibility.Collapsed;
        homeView.Visibility = Visibility.Visible;
        gameView.Visibility = Visibility.Collapsed;
        statusBar.Visibility = Visibility.Visible;
        mainMenu.Visibility = Visibility.Visible;
        controlsText.Visibility = Visibility.Collapsed;
        RefreshMyGamesView();
        PreferAvailableLocalCategory();
        SelectTab(HomeTab.MyGames);
        UpdateHomeMenuState();
        _ = RefreshLobbyAsync(showError: false);
    }

    private void ShowGameView()
    {
        loginView.Visibility = Visibility.Collapsed;
        homeView.Visibility = Visibility.Collapsed;
        gameView.Visibility = Visibility.Visible;
        statusBar.Visibility = Visibility.Visible;
        mainMenu.Visibility = Visibility.Visible;
        controlsText.Visibility = Visibility.Visible;
        UpdateHomeMenuState();
    }

    private void UpdateHomeMenuState()
    {
        logoutMenuItem.IsEnabled = account is not null && session is null && lobbyConnection is null;
        refreshLibraryMenuItem.IsEnabled = account is not null && session is null;
        refreshLobbyMenuItem.IsEnabled = account is not null && session is null;
    }

    private void ShowLibrary(object sender, RoutedEventArgs args)
    {
        SelectTab(HomeTab.Library);
        if (!catalogLoaded && !catalogLoading)
            _ = RefreshCatalogAsync(showError: true);
    }

    private void ShowMyGames(object sender, RoutedEventArgs args)
    {
        RefreshMyGamesView();
        PreferAvailableLocalCategory();
        SelectTab(HomeTab.MyGames);
    }

    private void ShowLobby(object sender, RoutedEventArgs args)
    {
        SelectTab(HomeTab.Lobby);
        _ = RefreshLobbyAsync(showError: true);
    }

    private void SelectTab(HomeTab tab)
    {
        activeTab = tab;
        libraryPage.Visibility = tab == HomeTab.Library ? Visibility.Visible : Visibility.Collapsed;
        myGamesPage.Visibility = tab == HomeTab.MyGames ? Visibility.Visible : Visibility.Collapsed;
        lobbyPage.Visibility = tab == HomeTab.Lobby ? Visibility.Visible : Visibility.Collapsed;
        libraryHeader.Visibility = tab == HomeTab.Library ? Visibility.Visible : Visibility.Collapsed;
        myGamesHeader.Visibility = tab == HomeTab.MyGames ? Visibility.Visible : Visibility.Collapsed;
        lobbyHeader.Visibility = tab == HomeTab.Lobby ? Visibility.Visible : Visibility.Collapsed;
        StyleTab(tabLibraryButton, tab == HomeTab.Library);
        StyleTab(tabMyGamesButton, tab == HomeTab.MyGames);
        StyleTab(tabLobbyButton, tab == HomeTab.Lobby);
        if (tab == HomeTab.Library)
            RebuildLibrary();
        else if (tab == HomeTab.MyGames)
            RebuildMyGames();
        else
            RebuildLobby();
    }

    private static void StyleTab(Button button, bool active)
    {
        button.Background = active ? ActiveTabBackground : InactiveTabBackground;
        button.Foreground = active ? ActiveTabForeground : InactiveTabForeground;
        button.BorderBrush = active ? ActiveTabBackground : CardBorder;
        button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void ShowFcCategory(object sender, RoutedEventArgs args) => SelectCategory("fc");

    private void ShowArcadeCategory(object sender, RoutedEventArgs args) => SelectCategory("arcade");

    private void SelectCategory(string platform)
    {
        var hadSearch = activeTab == HomeTab.Library && LibrarySearchTerms().Length > 0;
        if (!PlatformOrder.Contains(platform) || (selectedCategory == platform && !hadSearch))
            return;
        selectedCategory = platform;
        if (hadSearch)
        {
            librarySearchBox.Text = string.Empty;
            return;
        }
        if (activeTab == HomeTab.Library)
            RebuildLibrary();
        else if (activeTab == HomeTab.MyGames)
            RebuildMyGames();
    }

    private string[] LibrarySearchTerms() =>
        librarySearchBox.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private void OnLibrarySearchChanged(object sender, TextChangedEventArgs args)
    {
        if (librarySearchHint is null || clearLibrarySearchButton is null)
            return;
        var empty = librarySearchBox.Text.Length == 0;
        librarySearchHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        clearLibrarySearchButton.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (activeTab == HomeTab.Library)
            RebuildLibrary();
    }

    private void ClearLibrarySearch(object sender, RoutedEventArgs args)
    {
        librarySearchBox.Text = string.Empty;
        librarySearchBox.Focus();
    }

    private void PreferAvailableLocalCategory()
    {
        if (localGames.Count == 0 || localGames.Any(game => game.Platform == selectedCategory))
            return;
        var available = PlatformOrder.FirstOrDefault(platform => localGames.Any(game => game.Platform == platform));
        if (available is not null)
            selectedCategory = available;
    }

    private void UpdateCategorySidebar()
    {
        categorySidebar.Visibility = activeTab == HomeTab.Lobby ? Visibility.Collapsed : Visibility.Visible;
        var searching = activeTab == HomeTab.Library && LibrarySearchTerms().Length > 0;
        categorySidebar.Opacity = searching ? 0.52 : 1;
        if (activeTab == HomeTab.MyGames)
        {
            categoryFcCount.Text = localGames.Count(game => game.Platform == "fc").ToString();
            categoryArcadeCount.Text = localGames.Count(game => game.Platform == "arcade").ToString();
        }
        else
        {
            categoryFcCount.Text = catalog.Count(item => item.Platform == "fc").ToString();
            categoryArcadeCount.Text = catalog.Count(item => item.Platform == "arcade").ToString();
        }
        StyleTab(categoryFcButton, !searching && selectedCategory == "fc");
        StyleTab(categoryArcadeButton, !searching && selectedCategory == "arcade");
    }

    private void Logout(object sender, RoutedEventArgs args)
    {
        if (account is not { } current)
            return;
        if (session is not null)
        {
            statusText.Text = "请先退出游戏再退出登录。";
            return;
        }
        CancelLobbyConnection();
        StopLobbyTimer();
        logoutMenuItem.IsEnabled = false;
        account = null;
        gameStore = null;
        catalog = [];
        localGames = [];
        lobbyRooms = [];
        catalogLoaded = false;
        catalogLoading = false;
        catalogError = null;
        downloadError = null;
        downloadingId = null;
        lobbyError = null;
        OnlineAccount.ClearSavedSession();
        ShowLogin();
        _ = current.SignOut(CancellationToken.None);
    }

    private void HandleCloudAuthExpired(string message)
    {
        CancelLobbyConnection();
        StopLobbyTimer();
        OnlineAccount.ClearSavedSession();
        account = null;
        gameStore = null;
        catalog = [];
        localGames = [];
        lobbyRooms = [];
        catalogLoaded = false;
        catalogLoading = false;
        catalogError = null;
        downloadError = null;
        downloadingId = null;
        lobbyError = null;
        ShowLogin(message);
    }

    private static bool IsCloudError(Exception error) =>
        error is CloudAuthException or IOException or HttpRequestException or InvalidDataException
            or JsonException or OperationCanceledException;

    private bool HandleCloudError(Exception error)
    {
        if (error is not CloudAuthException auth)
            return false;
        HandleCloudAuthExpired(auth.Message);
        return true;
    }

    private async Task RefreshCatalogAsync(bool showError)
    {
        if (account is not { } current || catalogLoading || session is not null)
            return;
        catalogLoading = true;
        catalogError = null;
        if (activeTab == HomeTab.Library)
            RebuildLibrary();
        try
        {
            var games = await current.ListGames(lifetime.Token);
            if (windowClosed || account != current || session is not null)
                return;
            catalog = games;
            catalogLoaded = true;
            downloadError = null;
            statusText.Text = $"游戏库已刷新 · 共 {games.Count} 款";
        }
        catch (Exception error) when (IsCloudError(error))
        {
            if (HandleCloudError(error))
                return;
            if (!windowClosed && account == current)
            {
                catalogError = error is OperationCanceledException ? "请求超时，请重试。" : error.Message;
                if (showError)
                    statusText.Text = catalogError;
            }
        }
        finally
        {
            catalogLoading = false;
            if (!windowClosed && account == current && session is null)
            {
                RebuildLibrary();
                RefreshMyGamesView();
            }
        }
    }

    private async Task DownloadGameAsync(CatalogGame entry)
    {
        if (account is not { } current || gameStore is null || downloadingId is not null || session is not null)
            return;
        downloadingId = entry.Id;
        downloadError = null;
        statusText.Text = $"正在下载「{entry.Title}」…";
        RebuildLibrary();
        using var download = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        download.CancelAfter(TimeSpan.FromMinutes(entry.IsArcade ? 10 : 2));
        try
        {
            var data = await current.DownloadRom(entry, download.Token).ConfigureAwait(false);
            if (windowClosed || account != current)
                return;
            gameStore.Install(entry, data);
            RunOnUi(() =>
            {
                if (windowClosed || account != current)
                    return;
                downloadError = null;
                statusText.Text = $"已下载「{entry.Title}」到「我的游戏」";
                RefreshMyGamesView();
            });
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (error is CloudAuthException auth)
            {
                RunOnUi(() => HandleCloudAuthExpired(auth.Message));
                return;
            }
            var message = error is OperationCanceledException && download.IsCancellationRequested
                && !lifetime.IsCancellationRequested
                ? "下载超时，请检查网络后重试。"
                : error is OperationCanceledException ? "下载已取消。" : $"下载失败：{error.Message}";
            RunOnUi(() =>
            {
                if (windowClosed || account != current)
                    return;
                downloadError = message;
                statusText.Text = message;
            });
        }
        finally
        {
            RunOnUi(() =>
            {
                downloadingId = null;
                if (!windowClosed && account == current && session is null)
                    RebuildLibrary();
            });
        }
    }

    private void RunOnUi(Action action)
    {
        if (windowClosed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;
        if (Dispatcher.CheckAccess())
        {
            action();
            return;
        }
        try
        {
            Dispatcher.Invoke(action);
        }
        catch (TaskCanceledException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void RefreshLibraryMenu(object sender, RoutedEventArgs args)
    {
        if (account is null || session is not null)
            return;
        _ = RefreshCatalogAsync(showError: true);
    }

    private void RefreshLobbyMenu(object sender, RoutedEventArgs args)
    {
        if (account is null || session is not null)
            return;
        SelectTab(HomeTab.Lobby);
        _ = RefreshLobbyAsync(showError: true);
    }

    private Border Card(UIElement child) => new()
    {
        Background = CardBackground,
        BorderBrush = CardBorder,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(18),
        Padding = new Thickness(18, 15, 18, 15),
        Margin = new Thickness(0, 0, 0, 10),
        Child = child,
    };

    private void AddNotice(StackPanel host, string message, bool error = false)
    {
        host.Children.Add(Card(new TextBlock
        {
            Text = message,
            Foreground = error ? ErrorText : MutedText,
            TextWrapping = TextWrapping.Wrap,
        }));
    }

    private void RebuildLibrary()
    {
        libraryList.Children.Clear();
        var terms = LibrarySearchTerms();
        var searching = terms.Length > 0;
        IEnumerable<CatalogGame> selected = searching
            ? catalog.Where(entry => terms.All(term => entry.Title.Contains(term, StringComparison.OrdinalIgnoreCase)))
            : catalog.Where(entry => entry.Platform == selectedCategory);
        var entries = selected.OrderBy(entry => Array.IndexOf(PlatformOrder, entry.Platform)).ToList();
        librarySearchSummary.Text = searching ? $"全库搜索「{string.Join(" ", terms)}」 · {entries.Count} 款" : "";
        librarySearchSummary.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        UpdateCategorySidebar();
        if (catalogLoading)
        {
            AddNotice(libraryList, "正在读取游戏库…");
            return;
        }
        if (catalog.Count == 0)
        {
            AddNotice(libraryList, catalogError ?? "云端暂无游戏。", error: catalogError is not null);
            return;
        }
        if (catalogError is not null)
            AddNotice(libraryList, $"刷新失败 · {catalogError}", error: true);
        if (downloadError is not null)
            AddNotice(libraryList, downloadError, error: true);
        if (entries.Count == 0)
        {
            AddNotice(libraryList, searching
                ? $"全库没有找到匹配「{string.Join(" ", terms)}」的游戏。"
                : $"「{(selectedCategory == "arcade" ? "ARC" : "FC")}」分类暂无游戏。");
            return;
        }
        foreach (var entry in entries)
        {
            var owned = gameStore?.Find(entry.Id) is not null;
            var downloading = downloadingId == entry.Id;
            var info = new StackPanel();
            info.Children.Add(new TextBlock
            {
                Text = entry.Title,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            info.Children.Add(new TextBlock
            {
                Text = (searching ? $"{entry.PlatformName} · " : "") + FormatSize(entry.Size) + (owned ? " · 已在「我的游戏」" : " · 未下载"),
                Foreground = MutedText,
                FontSize = 12,
                Margin = new Thickness(0, 4, 0, 0),
            });
            var button = new Button
            {
                Content = downloading ? "下载中…" : owned ? "已拥有" : "获取",
                IsEnabled = !downloading && !owned && downloadingId is null,
                Padding = new Thickness(16, 6, 16, 6),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
            };
            if (!owned && !downloading)
                button.Click += (_, _) => _ = DownloadGameAsync(entry);
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(info, 0);
            Grid.SetColumn(button, 1);
            grid.Children.Add(info);
            grid.Children.Add(button);
            libraryList.Children.Add(Card(grid));
        }
    }

    private void RefreshMyGamesView()
    {
        localGames = gameStore?.List() ?? [];
        RebuildMyGames();
    }

    private void RebuildMyGames()
    {
        myGamesList.Children.Clear();
        UpdateCategorySidebar();
        if (localGames.Count == 0)
        {
            AddNotice(myGamesList, "还没有下载游戏。请先到「游戏库」获取游戏。");
            return;
        }
        var games = localGames.Where(game => game.Platform == selectedCategory).ToList();
        if (games.Count == 0)
        {
            AddNotice(myGamesList, $"「{(selectedCategory == "arcade" ? "ARC" : "FC")}」分类下还没有下载的游戏。请在「游戏库」对应分类里获取。");
            return;
        }
        foreach (var game in games)
        {
            var info = new StackPanel();
            info.Children.Add(new TextBlock
            {
                Text = game.Title,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var played = game.LastPlayed > 0
                ? "上次游玩 " + DateTimeOffset.FromUnixTimeMilliseconds(game.LastPlayed).LocalDateTime.ToString("yyyy-MM-dd HH:mm")
                : "尚未启动";
            info.Children.Add(new TextBlock
            {
                Text = $"{FormatSize(game.Size)} · {played}",
                Foreground = MutedText,
                FontSize = 12,
                Margin = new Thickness(0, 4, 0, 0),
            });
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            var start = new Button
            {
                Content = "启动",
                Background = ActiveTabBackground,
                Foreground = ActiveTabForeground,
                FontWeight = FontWeights.SemiBold,
                Padding = new Thickness(16, 6, 16, 6),
                IsEnabled = session is null && downloadingId is null,
            };
            start.Click += async (_, _) => await LaunchFromMyGames(game);
            var hasRemoteCheats = catalog.Any(entry => entry.Id == game.Id && entry.CheatRevision.Length > 0);
            if (BuiltinCheats.ForFile(game.FilePath) is not null || hasRemoteCheats)
            {
                var cheat = new Button
                {
                    Content = "金手指",
                    Padding = new Thickness(14, 6, 14, 6),
                    Margin = new Thickness(8, 0, 0, 0),
                    IsEnabled = session is null && downloadingId is null && pendingLobby is null,
                };
                cheat.Click += async (_, _) => await OpenCheatsAsync(game);
                actions.Children.Add(cheat);
            }
            var delete = new Button
            {
                Content = "删除",
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(8, 0, 0, 0),
                IsEnabled = session is null && downloadingId is null && pendingLobby is null,
            };
            delete.Click += (_, _) => DeleteLocalGame(game);
            actions.Children.Add(start);
            actions.Children.Add(delete);
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(info, 0);
            Grid.SetColumn(actions, 1);
            grid.Children.Add(info);
            grid.Children.Add(actions);
            myGamesList.Children.Add(Card(grid));
        }
    }

    private async Task OpenCheatsAsync(LocalGame game)
    {
        if (session is not null || downloadingId is not null)
            return;
        var builtin = BuiltinCheats.ForFile(game.FilePath);
        var entry = catalog.FirstOrDefault(item => item.Id == game.Id && item.CheatRevision.Length > 0);
        CheatPack? pack = null;
        // Arcade packs are built into the client, but a cheat file uploaded on
        // the admin page takes priority so updated options reach every player.
        if (entry is not null && (game.IsArcade || builtin is null))
        {
            if (account is { } current)
            {
                if (!remoteCheats.TryGetValue(game.Id, out var cached) || cached.Revision != entry.CheatRevision)
                {
                    statusText.Text = $"正在读取「{game.Title}」的金手指…";
                    try
                    {
                        var remote = await current.DownloadCheats(entry, lifetime.Token);
                        if (windowClosed || account != current || session is not null)
                            return;
                        pack = BuiltinCheats.FromRemote(remote.Revision, remote, isFc: !game.IsArcade);
                        remoteCheats[game.Id] = (remote.Revision, pack);
                    }
                    catch (Exception error) when (IsCloudError(error))
                    {
                        if (HandleCloudError(error))
                            return;
                        if (!windowClosed && account == current && session is null)
                            statusText.Text = error is OperationCanceledException ? "读取金手指超时，请重试。" : $"读取金手指失败：{error.Message}";
                        if (builtin is null)
                            return;
                        remoteCheats.Remove(game.Id);
                    }
                }
                else
                {
                    pack = cached.Pack;
                }
            }
        }
        pack ??= builtin;
        if (pack is null)
        {
            statusText.Text = $"「{game.Title}」暂未找到对应的金手指";
            return;
        }
        cheatSelections.TryGetValue(game.Id, out var selected);
        var dialog = new CheatWindow(game.Title, pack, selected) { Owner = this };
        if (dialog.ShowDialog() != true)
            return;
        if (dialog.Result.Count == 0)
        {
            cheatSelections.Remove(game.Id);
            statusText.Text = $"「{game.Title}」金手指已全部关闭";
        }
        else
        {
            cheatSelections[game.Id] = dialog.Result.ToDictionary(item => item.Key, item => item.Value);
            statusText.Text = $"「{game.Title}」已启用 {dialog.Result.Count} 项金手指，单机或由你创建联机房间时生效";
        }
    }

    private SharedCheatPlan? SelectedCheatPlan(LocalGame game)
    {
        if (!cheatSelections.TryGetValue(game.Id, out var selected))
            return null;
        var pack = ActiveCheatPack(game);
        return pack is null ? null : BuiltinCheats.SharedPlan(pack, selected);
    }

    private CheatPack? ActiveCheatPack(LocalGame game)
    {
        if (remoteCheats.TryGetValue(game.Id, out var cached) && cached.Revision.Length > 0)
            return cached.Pack;
        return BuiltinCheats.ForFile(game.FilePath);
    }

    private async Task LaunchFromMyGames(LocalGame game)
    {
        if (session is not null || downloadingId is not null)
            return;
        var choice = LaunchModeWindow.Choose(this, game.Title);
        if (choice is null)
            return;
        if (choice == LaunchMode.Single)
            await PlayGame(game);
        else
            StartHostLobby(game);
    }

    private void DeleteLocalGame(LocalGame game)
    {
        if (session is not null || gameStore is null || downloadingId is not null || pendingLobby is not null)
            return;
        if (MessageBox.Show(this, $"删除「{game.Title}」的本地游戏？", "Rewind",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        try
        {
            gameStore.Delete(game.Id);
            statusText.Text = $"已删除「{game.Title}」";
            RefreshMyGamesView();
            RebuildLibrary();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            statusText.Text = error.Message;
        }
    }

    private static string FormatSize(int bytes) => bytes >= 1024 * 1024
        ? $"{bytes / 1048576.0:0.##} MB"
        : $"{Math.Max(1, (int)Math.Ceiling(bytes / 1024.0))} KB";

    private async Task RefreshLobbyAsync(bool showError)
    {
        if (account is not { } current || lobbyRefreshing || session is not null)
            return;
        lobbyRefreshing = true;
        try
        {
            var rooms = await current.ListRooms(lifetime.Token);
            if (windowClosed || account != current || session is not null)
                return;
            lobbyRooms = rooms;
            lobbyError = null;
        }
        catch (Exception error) when (IsCloudError(error))
        {
            if (HandleCloudError(error))
                return;
            if (!windowClosed && account == current)
            {
                lobbyError = error is OperationCanceledException ? "请求超时，请重试。" : error.Message;
                if (showError)
                    statusText.Text = lobbyError;
            }
        }
        finally
        {
            lobbyRefreshing = false;
            if (!windowClosed && account == current && session is null && activeTab == HomeTab.Lobby)
                RebuildLobby();
        }
    }

    private void StartLobbyTimer()
    {
        StopLobbyTimer();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            if (account is not null && session is null && !windowClosed
                && homeView.Visibility == Visibility.Visible && activeTab == HomeTab.Lobby)
                _ = RefreshLobbyAsync(showError: false);
        };
        lobbyTimer = timer;
        timer.Start();
    }

    private void StopLobbyTimer()
    {
        lobbyTimer?.Stop();
        lobbyTimer = null;
    }

    private void RebuildLobby()
    {
        UpdateCategorySidebar();
        if (pendingLobby is { } pending)
        {
            lobbyCurrentPanel.Visibility = Visibility.Visible;
            if (pending.Host)
            {
                lobbyCurrentText.Text = pending.RoomId is null
                    ? $"正在创建房间：{pending.Game.Title}…"
                    : $"房间已创建：{pending.Game.Title}" +
                      (pending.CheatSummary.Length > 0 ? $"\n娱乐模式金手指：{pending.CheatSummary}" : "\n原版模式（无金手指）") +
                      "\n等待其他玩家在联机大厅加入…";
            }
            else
            {
                lobbyCurrentText.Text = $"正在加入 {pending.TargetHost} 的房间：{pending.Game.Title}…" +
                    (pending.CheatSummary.Length > 0 ? $"\n娱乐模式金手指：{pending.CheatSummary}" : "");
            }
        }
        else
        {
            lobbyCurrentPanel.Visibility = Visibility.Collapsed;
        }
        lobbyErrorText.Text = lobbyError ?? "";
        lobbyList.Children.Clear();
        if (lobbyRooms.Count == 0)
        {
            AddNotice(lobbyList, "当前没有等待加入的房间。可以在「我的游戏」里启动游戏并选择联机来创建房间。");
            return;
        }
        foreach (var room in lobbyRooms)
        {
            var local = gameStore?.Find(room.GameId);
            var own = room.Host == account?.Username;
            var info = new StackPanel();
            info.Children.Add(new TextBlock
            {
                Text = room.GameTitle,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            info.Children.Add(new TextBlock
            {
                Text = $"房主 {room.Host}" + (local is null ? " · 本机尚未下载" : " · 本机已下载"),
                Foreground = MutedText,
                FontSize = 12,
                Margin = new Thickness(0, 4, 0, 0),
            });
            if (room.CheatSummary.Length > 0)
            {
                info.Children.Add(new TextBlock
                {
                    Text = $"娱乐模式金手指：{room.CheatSummary}",
                    Foreground = ActiveTabBackground,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 0),
                });
            }
            string buttonText;
            bool enabled;
            Action? action = null;
            if (own)
            {
                buttonText = pendingLobby?.RoomId == room.Id ? "我的房间" : "等待中";
                enabled = false;
            }
            else if (local is null)
            {
                buttonText = "去游戏库获取";
                enabled = pendingLobby is null && downloadingId is null;
                action = () =>
                {
                    SelectTab(HomeTab.Library);
                    statusText.Text = $"请先在游戏库获取「{room.GameTitle}」并下载到「我的游戏」。";
                };
            }
            else
            {
                buttonText = "加入";
                enabled = pendingLobby is null && downloadingId is null;
                action = () => StartGuestLobby(local, room);
            }
            var button = new Button
            {
                Content = buttonText,
                IsEnabled = enabled,
                Padding = new Thickness(16, 6, 16, 6),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
            };
            if (action is not null)
                button.Click += (_, _) => action();
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(info, 0);
            Grid.SetColumn(button, 1);
            grid.Children.Add(info);
            grid.Children.Add(button);
            lobbyList.Children.Add(Card(grid));
        }
    }

    private void StartHostLobby(LocalGame game)
    {
        if (account is not { } current || session is not null || downloadingId is not null)
            return;
        var shared = SelectedCheatPlan(game);
        if (shared is { Writes.Length: > SharedCheatProtocol.MaxWrites })
        {
            statusText.Text = "启用的金手指过多，无法创建联机房间，请减少效果后重试。";
            return;
        }
        var cheatSummary = shared?.Summary ?? "";
        CancelLobbyConnection();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        lobbyConnection = cts;
        pendingLobby = new LobbyPending(true, game, null, null, cheatSummary);
        SelectTab(HomeTab.Lobby);
        RebuildLobby();
        UpdateHomeMenuState();
        statusText.Text = cheatSummary.Length > 0 ? $"正在创建娱乐模式房间：{game.Title}（{cheatSummary}）…" : $"正在创建原版模式房间：{game.Title}…";
        var room = new RelayRoom(true, current, null, game.Id, game.Title, cheatSummary, shared?.Writes);
        _ = Task.Run(() => OpenLobbySocket(room, game, cts, true, null));
    }

    private void StartGuestLobby(LocalGame game, LobbyRoom roomInfo)
    {
        if (account is not { } current || session is not null || downloadingId is not null)
            return;
        if (gameStore?.Find(roomInfo.GameId) is not { } local)
        {
            statusText.Text = $"请先在游戏库获取「{roomInfo.GameTitle}」并下载到「我的游戏」。";
            return;
        }
        CancelLobbyConnection();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        lobbyConnection = cts;
        pendingLobby = new LobbyPending(false, local, roomInfo.Id, roomInfo.Host, roomInfo.CheatSummary);
        SelectTab(HomeTab.Lobby);
        RebuildLobby();
        UpdateHomeMenuState();
        statusText.Text = roomInfo.CheatSummary.Length > 0
            ? $"正在加入 {roomInfo.Host} 的娱乐模式房间：{roomInfo.GameTitle}（{roomInfo.CheatSummary}）…"
            : $"正在加入 {roomInfo.Host} 的原版模式房间：{roomInfo.GameTitle}…";
        var room = new RelayRoom(false, current, roomInfo.Id, roomInfo.GameId, roomInfo.GameTitle, roomInfo.CheatSummary);
        _ = Task.Run(() => OpenLobbySocket(room, local, cts, false, roomInfo.Host));
    }

    private void OpenLobbySocket(RelayRoom room, LocalGame game, CancellationTokenSource cts, bool hostRoom, string? targetHost)
    {
        var token = cts.Token;
        RelayLink? link = null;
        try
        {
            link = RelayLink.Open(room, code =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (windowClosed || lobbyConnection != cts || token.IsCancellationRequested)
                        return;
                    if (pendingLobby is { } pending)
                        pendingLobby = pending with { RoomId = code };
                    RebuildLobby();
                    statusText.Text = (room.CheatSummary.Length > 0
                        ? $"娱乐模式房间已创建：{game.Title}（{room.CheatSummary}），"
                        : $"原版模式房间已创建：{game.Title}，") + "等待其他玩家加入…";
                    _ = RefreshLobbyAsync(showError: false);
                });
            }, token);
            if (windowClosed || token.IsCancellationRequested)
            {
                link.Dispose();
                return;
            }
            var readyLink = link;
            link = null;
            Dispatcher.BeginInvoke(() =>
            {
                if (windowClosed || lobbyConnection != cts || token.IsCancellationRequested)
                {
                    readyLink.Dispose();
                    return;
                }
                lobbyConnection = null;
                pendingLobby = null;
                cts.Dispose();
                RebuildLobby();
                UpdateHomeMenuState();
                _ = PlayGame(game, room, readyLink);
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (windowClosed || lobbyConnection != cts)
                    return;
                lobbyConnection = null;
                pendingLobby = null;
                cts.Dispose();
                RebuildLobby();
                UpdateHomeMenuState();
                if (error is CloudAuthException auth)
                {
                    HandleCloudAuthExpired(auth.Message);
                    return;
                }
                statusText.Text = error is IOException or InvalidDataException
                    ? error.Message
                    : "联机房间连接失败，请重试。";
                _ = RefreshLobbyAsync(showError: false);
            });
        }
        finally
        {
            link?.Dispose();
        }
    }

    private void CancelLobby(object sender, RoutedEventArgs args)
    {
        if (lobbyConnection is null)
            return;
        CancelLobbyConnection();
        RebuildLobby();
        UpdateHomeMenuState();
        statusText.Text = "已取消联机房间。";
        _ = RefreshLobbyAsync(showError: false);
    }

    private void CancelLobbyConnection()
    {
        if (lobbyConnection is not { } cts)
            return;
        lobbyConnection = null;
        pendingLobby = null;
        cts.Cancel();
        UpdateHomeMenuState();
    }
}
