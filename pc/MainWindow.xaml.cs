using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Rewind.Pc;

public partial class MainWindow : Window
{
    private HwndSource? inputSource;
    private readonly bool enableAudio;
    private readonly SdlGamepads? gamepads;
    private readonly CancellationTokenSource lifetime = new();
    private KeyBindings keyBindings;
    private GamePlatform activeProfile;
    private LocalGame? currentGame;
    private PlayerSession? session;
    private OnlineAccount? account;
    private WriteableBitmap? bitmap;
    private Task rendererShutdown = Task.CompletedTask;
    private readonly System.Windows.Threading.DispatcherTimer statusTimer = new()
    {
        Interval = TimeSpan.FromSeconds(2)
    };
    private string? updateProgress;

    private void ShowStatus(string message)
    {
        if (windowClosed) return;
        statusTimer.Stop();
        SetStatus(message);
        statusTimer.Start();
    }

    private void ClearStatus()
    {
        statusTimer.Stop();
        RefreshActivity();
    }

    private void RefreshActivity()
    {
        if (!statusTimer.IsEnabled)
            SetStatus(updateProgress ?? session?.Activity ?? "");
    }

    private void SetStatus(string message)
    {
        if (statusBar.Text == message) return;
        statusBar.Text = message;
        statusBar.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    public MainWindow()
    {
        InitializeComponent();
        statusTimer.Tick += (_, _) => ClearStatus();
        keyBindings = KeyBindings.Load();
        activeProfile = keyBindings.ResolveProfile(null);
        RefreshProfileMenu();
        RefreshShortcutLabels();
        BuildAccentMenu();
        RestoreWindowSettings();
        enableAudio = SdlAudio.TryInitialize();
        gamepads = SdlGamepads.TryOpen();
        CompositionTarget.Rendering += OnRendering;
        ContentRendered += OnFirstRender;
        account = OnlineAccount.Load();
        if (account is null)
            ShowLogin();
        else
            EnterHome();
        Loaded += (_, _) =>
        {
            if (session is not null)
                gameView.Focus();
            else if (account is null)
                loginUsername.Focus();
        };
    }

    private async Task PlayGame(LocalGame game, GameRoom? room = null, GameLink? link = null)
    {
        CloseGame();
        gameStore?.MarkPlayed(game.Id);
        currentGame = game;
        ApplyProfile();
        IReadOnlyList<CheatWrite>? cheats = null;
        if (room is null && cheatSelections.TryGetValue(game.Id, out var selected))
        {
            var pack = ActiveCheatPack(game);
            if (pack is not null)
                cheats = BuiltinCheats.Resolve(pack, selected);
        }
        var running = new PlayerSession(game.FilePath, enableAudio, room, link, cheats)
        {
            UseD3d = d3dOption.IsChecked
        };
        session = running;
        cheatMenuItem.Visibility = !running.IsOnline && HasCheats(game) ? Visibility.Visible : Visibility.Collapsed;
        RefreshUpdateButton();
        stopMenuItem.IsEnabled = true;
        logoutMenuItem.IsEnabled = false;
        saveMenuItem.IsEnabled = loadMenuItem.IsEnabled = false;
        ShowGameView();
        surface.Visibility = running.UseD3d ? Visibility.Visible : Visibility.Collapsed;
        try
        {
            var hwnd = new WindowInteropHelper(this).EnsureHandle();
            inputSource = HwndSource.FromHwnd(hwnd);
            running.Keys = new RawKeyboard(hwnd);
            running.Keys.Configure(keyBindings, activeProfile);
            inputSource.AddHook(KeyboardMessage);
            gameView.Focus();
            await running.Start();
        }
        catch (Exception error)
        {
            if (session == running)
            {
                CloseGame();
                ShowStatus(error.Message);
            }
        }
    }

    private VideoFilter selectedFilter = VideoFilter.Xbrz3x;

    private void SetFilter(VideoFilter filter)
    {
        selectedFilter = filter;
        nearestOption.IsChecked = filter == VideoFilter.Nearest;
        bilinearOption.IsChecked = filter == VideoFilter.Bilinear;
        xbrzOption.IsChecked = filter == VideoFilter.Xbrz3x;
    }

    private void ChooseFilter(object sender, RoutedEventArgs args)
    {
        SetFilter(sender == nearestOption ? VideoFilter.Nearest :
            sender == bilinearOption ? VideoFilter.Bilinear : VideoFilter.Xbrz3x);
        SaveWindowSettings();
    }

    private void SaveDisplayOptions(object sender, RoutedEventArgs args) => SaveWindowSettings();

    private void OnRendering(object? sender, EventArgs args)
    {
        if (session is null)
        {
            if (gamepads != null && IsActive && homeView.IsVisible && !mainMenu.IsKeyboardFocusWithin)
            {
                var input = gamepads.Poll();
                if (padStatus.Text != gamepads.Status)
                {
                    padStatus.Text = gamepads.Status;
                    padStatus.Visibility = gamepads.Connected ? Visibility.Visible : Visibility.Collapsed;
                }
                NavigateHome(input.First);
            }
            else
                previousHomeButtons = 0;
            return;
        }
        if (GameHasFocus)
        {
            var pads = gamepads?.Poll() ?? (0, 0);
            var shortcuts = keyBindings.MapPad(activeProfile, KeyBindings.ShortcutGroup, pads);
            session.SetInput((ushort)(keyBindings.MapPad(activeProfile, 0, pads) | shortcuts),
                keyBindings.MapPad(activeProfile, 1, pads));
        }
        if (session.Pipeline is { } frames)
        {
            if (rendererShutdown.IsCompleted)
                frames.Update(surface.Handle, selectedFilter);
            if (!frames.UseD3d)
                PresentFrame(frames);
            if (frames.Presented && !session.IsOnline && !saveMenuItem.IsEnabled)
                saveMenuItem.IsEnabled = loadMenuItem.IsEnabled = true;
            renderStats.Visibility = statsOption.IsChecked ? Visibility.Visible : Visibility.Collapsed;
            if (statsOption.IsChecked)
                renderStats.Text = frames.Description;
        }
        if (session.TakeNotice() is { } notice)
            ShowStatus(notice);
        else
            RefreshActivity();
    }

    private void PresentFrame(FramePipeline frames)
    {
        surface.Visibility = Visibility.Collapsed;
        if (frames.PresentWpf(ref bitmap, out var aspectRatio, out var rotation) && bitmap is not null)
        {
            var width = bitmap.PixelHeight * aspectRatio;
            var height = bitmap.PixelHeight;
            if (Math.Abs(screen.Width - width) > 0.01)
                screen.Width = width;
            if (Math.Abs(screen.Height - height) > 0.01)
                screen.Height = height;
            if (screen.LayoutTransform is not RotateTransform transform || transform.Angle != -90 * rotation)
                screen.LayoutTransform = new RotateTransform(-90 * rotation);
            if (!ReferenceEquals(screen.Source, bitmap))
                screen.Source = bitmap;
            var localEnabled = session is { IsOnline: false };
            if (saveMenuItem.IsEnabled != localEnabled)
                saveMenuItem.IsEnabled = loadMenuItem.IsEnabled = localEnabled;
        }
    }

    private void CaptureState(object sender, RoutedEventArgs args) =>
        session?.Request(PlayerSession.StateCommand.Capture);

    private void RestoreState(object sender, RoutedEventArgs args) =>
        session?.Request(PlayerSession.StateCommand.Restore);

    private void OpenKeyBindings(object sender, RoutedEventArgs args)
    {
        var dialog = new KeyBindingsWindow(keyBindings, activeProfile, gamepads, sender == shortcutMenuItem) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            keyBindings = dialog.Result;
            keyBindings.Save();
            RefreshProfileMenu();
            ApplyProfile();
        }
        if (session is null) Keyboard.Focus(this);
        else gameView.Focus();
    }

    private void ChooseAutoProfile(object sender, RoutedEventArgs args) => SetFixedProfile(null);

    private void ChooseProfile(object sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { Tag: string tag }
            && Enum.TryParse<GamePlatform>(tag, out var platform))
            SetFixedProfile(platform);
    }

    private void SetFixedProfile(GamePlatform? platform)
    {
        keyBindings.FixedProfile = platform;
        keyBindings.Save();
        RefreshProfileMenu();
        ApplyProfile();
        if (session is null) Keyboard.Focus(this);
        else gameView.Focus();
    }

    private void ApplyProfile()
    {
        activeProfile = keyBindings.ResolveProfile(currentGame?.FilePath, currentGame?.Machine);
        session?.Keys?.Configure(keyBindings, activeProfile);
        RefreshShortcutLabels();
    }

    private void RefreshProfileMenu()
    {
        profileAutoItem.IsChecked = keyBindings.FixedProfile is null;
        profileFcItem.IsChecked = keyBindings.FixedProfile == GamePlatform.Fc;
        profileMdItem.IsChecked = keyBindings.FixedProfile == GamePlatform.Md;
        profileArcadeItem.IsChecked = keyBindings.FixedProfile == GamePlatform.Arcade;
        profileNeoGeoItem.IsChecked = keyBindings.FixedProfile == GamePlatform.NeoGeo;
    }

    private void RefreshShortcutLabels()
    {
        saveMenuItem.InputGestureText = keyBindings.GetBinding(activeProfile, KeyBindings.ShortcutGroup, "save").Label;
        loadMenuItem.InputGestureText = keyBindings.GetBinding(activeProfile, KeyBindings.ShortcutGroup, "load").Label;
    }

    private bool GameHasFocus => IsActive && gameView.IsKeyboardFocusWithin;

    private void OnMenuClosed(object sender, RoutedEventArgs args)
    {
        if (session is null || args.OriginalSource is not MenuItem { Parent: Menu }) return;
        // Let WPF finish moving between top-level menus before restoring game focus.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            if (session is not null && IsActive && !mainMenu.Items.OfType<MenuItem>().Any(item => item.IsSubmenuOpen))
                gameView.Focus();
        });
    }

    private nint KeyboardMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int deviceChange = 0xfe, rawInput = 0xff, languageChange = 0x51, killFocus = 0x08;
        if (session?.Keys is { } keys)
        {
            if (message == rawInput && wParam == 0 && GameHasFocus)
                keys.Input(lParam);
            else if (message is deviceChange or languageChange or killFocus)
                keys.Reset();
        }
        // Leave WM_INPUT unhandled so DefWindowProc can clean up the packet.
        return 0;
    }

    private void OnKeyDown(object sender, KeyEventArgs args)
    {
        if (session is null || !GameHasFocus)
            return;
        var key = args.Key == Key.System ? args.SystemKey : args.Key;
        if (keyBindings.IsBound(activeProfile, key))
        {
            // Prevent WPF keyboard navigation. Only Raw Input drives game controls.
            args.Handled = true;
        }
    }

    private void ResetGameInput(object sender, EventArgs args)
    {
        session?.Keys?.Reset();
        session?.SetInput(0, 0);
    }

    private void StopGame(object sender, RoutedEventArgs args)
    {
        if (session is null)
            return;
        CloseGame();
    }

    private void CloseGame()
    {
        var previous = session;
        session = null;
        RefreshUpdateButton();
        if (inputSource is { IsDisposed: false })
            inputSource.RemoveHook(KeyboardMessage);
        inputSource = null;
        previous?.Dispose();
        if (previous?.Pipeline is { Started: true })
            rendererShutdown = previous.Shutdown;
        surface.Visibility = Visibility.Collapsed;
        renderStats.Visibility = Visibility.Collapsed;
        currentGame = null;
        cheatMenuItem.Visibility = Visibility.Collapsed;
        bitmap = null;
        screen.Source = null;
        stopMenuItem.IsEnabled = false;
        saveMenuItem.IsEnabled = loadMenuItem.IsEnabled = false;
        ApplyProfile();
        if (!windowClosed)
            ShowHome();
    }

    protected override void OnClosing(CancelEventArgs args)
    {
        base.OnClosing(args);
        if (!args.Cancel)
            SaveWindowSettings();
    }

    protected override void OnClosed(EventArgs args)
    {
        CompositionTarget.Rendering -= OnRendering;
        windowClosed = true;
        lifetime.Cancel();
        CancelLobbyConnection();
        StopLobbyTimer();
        statusTimer.Stop();
        updateCancellation.Cancel();
        updateCancellation.Dispose();
        CloseGame();
        gamepads?.Dispose();
        if (enableAudio)
            SdlAudio.Shutdown();
        lifetime.Dispose();
        base.OnClosed(args);
    }

    private static readonly (string Id, string Name, Color Color)[] Accents =
    [
        ("blue", "蓝色", Color.FromRgb(0, 111, 232)),
        ("pink", "粉色", Color.FromRgb(211, 42, 117)),
        ("purple", "紫色", Color.FromRgb(136, 67, 208)),
        ("red", "红色", Color.FromRgb(205, 50, 55)),
        ("orange", "橙色", Color.FromRgb(187, 83, 0)),
        ("green", "绿色", Color.FromRgb(17, 130, 76)),
        ("teal", "青色", Color.FromRgb(0, 123, 137))
    ];
    private string selectedAccent = Accents[0].Id;

    private void BuildAccentMenu()
    {
        foreach (var accent in Accents)
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 14, Height = 14, Fill = new SolidColorBrush(accent.Color),
                Margin = new Thickness(0, 0, 10, 0)
            });
            header.Children.Add(new TextBlock { Text = accent.Name });
            var item = new MenuItem
            {
                Header = header, Tag = accent.Id, IsCheckable = true,
                IsChecked = accent.Id == selectedAccent, StaysOpenOnClick = true
            };
            System.Windows.Automation.AutomationProperties.SetName(item, accent.Name);
            item.Click += (_, _) =>
            {
                ApplyAccent(accent.Id);
                SaveWindowSettings();
            };
            accentMenu.Items.Add(item);
        }
    }

    private void ApplyAccent(string? id)
    {
        var accent = Accents.FirstOrDefault(option => option.Id == id, Accents[0]);
        selectedAccent = accent.Id;
        ((SolidColorBrush)Accent).Color = accent.Color;
        ((SolidColorBrush)FindResource("AccentSoftBrush")).Color = Mix(accent.Color, Colors.White, 0.86);
        foreach (MenuItem item in accentMenu.Items)
            item.IsChecked = (string)item.Tag == selectedAccent;
    }

    private void RestoreWindowSettings()
    {
        if (RewindData.ReadWindowSettings() is not { } settings
            || !double.IsFinite(settings.Width) || !double.IsFinite(settings.Height))
            return;

        ApplyAccent(settings.Accent);
        if (Enum.TryParse<VideoFilter>(settings.Filter, out var filter) && Enum.IsDefined(filter))
            SetFilter(filter);
        d3dOption.IsChecked = settings.UseD3d;
        statsOption.IsChecked = settings.ShowStats;
        Width = Math.Clamp(settings.Width, MinWidth, Math.Max(MinWidth, SystemParameters.WorkArea.Width));
        Height = Math.Clamp(settings.Height, MinHeight, Math.Max(MinHeight, SystemParameters.WorkArea.Height));
        if (settings.Maximized)
            WindowState = WindowState.Maximized;
    }

    private void SaveWindowSettings()
    {
        var bounds = RestoreBounds;
        if (!bounds.IsEmpty && double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height))
            RewindData.SaveWindowSettings(new(bounds.Width, bounds.Height, WindowState == WindowState.Maximized)
            {
                Accent = selectedAccent,
                Filter = selectedFilter.ToString(),
                UseD3d = d3dOption.IsChecked,
                ShowStats = statsOption.IsChecked
            });
    }
}
