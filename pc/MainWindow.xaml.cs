using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Rewind.Pc;

public partial class MainWindow : Window
{
    private readonly HashSet<Key> pressed = [];
    private readonly bool enableAudio;
    private readonly SdlGamepads? gamepads;
    private readonly CancellationTokenSource lifetime = new();
    private KeyBindings keyBindings;
    private GamePlatform activeProfile;
    private string? currentGamePath;
    private string? localPlayerLabel;
    private (ushort First, ushort Second) padButtons;
    private PlayerSession? session;
    private OnlineAccount? account;
    private WriteableBitmap? bitmap;
    private int presentPending;
    private Task rendererShutdown = Task.CompletedTask;
    private readonly string idleStatus;

    public MainWindow()
    {
        InitializeComponent();
        idleStatus = statusText.Text;
        keyBindings = KeyBindings.Load();
        activeProfile = keyBindings.ResolveProfile(null);
        RefreshProfileMenu();
        RefreshControlsText();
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
            if (account is null)
                loginUsername.Focus();
        };
    }

    private async Task PlayGame(LocalGame game, GameRoom? room = null, GameLink? link = null)
    {
        CloseGame();
        gameStore?.MarkPlayed(game.Id);
        currentGamePath = game.FilePath;
        localPlayerLabel = room?.PlayerLabel;
        ApplyProfile();
        IReadOnlyList<CheatWrite>? cheats = null;
        if (room is null && cheatSelections.TryGetValue(game.Id, out var selected))
        {
            var pack = ActiveCheatPack(game);
            if (pack is not null)
                cheats = BuiltinCheats.Resolve(pack, selected);
        }
        var running = new PlayerSession(game.FilePath, enableAudio, room, link, game.Title, cheats)
        {
            Presenter = d3dOption.IsChecked ? new GamePresenter(rendererShutdown) : null
        };
        session = running;
        running.FrameAvailable += OnFrameAvailable;
        RefreshUpdateButton();
        stopMenuItem.IsEnabled = true;
        logoutMenuItem.IsEnabled = false;
        saveMenuItem.IsEnabled = loadMenuItem.IsEnabled = false;
        ShowGameView();
        surface.Visibility = running.Presenter is null ? Visibility.Collapsed : Visibility.Visible;
        Keyboard.Focus(this);
        try
        {
            await running.Start();
        }
        catch (Exception error)
        {
            if (session == running)
            {
                CloseGame();
                statusText.Text = error.Message;
            }
        }
    }

    private void OnRendering(object? sender, EventArgs args)
    {
        if (session is null)
            return;
        if (IsActive)
            padButtons = gamepads?.Poll() ?? (0, 0);
        UpdateInput();
        var renderer = session.Presenter;
        if (renderer is { Started: false } && surface.Handle != 0)
            renderer.Start(surface.Handle);
        if (renderer is { Presented: true } && !session.IsOnline && !saveMenuItem.IsEnabled)
            saveMenuItem.IsEnabled = loadMenuItem.IsEnabled = true;
        renderStats.Visibility = statsOption.IsChecked ? Visibility.Visible : Visibility.Collapsed;
        if (statsOption.IsChecked)
            renderStats.Text = renderer?.Statistics ?? "WPF";
        if (statusText.Text != session.Status)
            statusText.Text = session.Status;
    }

    private void OnFrameAvailable()
    {
        if (windowClosed || Interlocked.Exchange(ref presentPending, 1) != 0)
            return;
        try
        {
            Dispatcher.BeginInvoke(PresentFrame);
        }
        catch (InvalidOperationException)
        {
            Interlocked.Exchange(ref presentPending, 0);
        }
    }

    private void PresentFrame()
    {
        Interlocked.Exchange(ref presentPending, 0);
        if (session is not { } current || current.Presenter is { Failed: false })
            return;
        surface.Visibility = Visibility.Collapsed;
        if (current.Present(ref bitmap, out var aspectRatio, out var rotation) && bitmap is not null)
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
            var localEnabled = !current.IsOnline;
            if (saveMenuItem.IsEnabled != localEnabled)
                saveMenuItem.IsEnabled = loadMenuItem.IsEnabled = localEnabled;
        }
        if (statusText.Text != current.Status)
            statusText.Text = current.Status;
    }

    private void CaptureState(object sender, RoutedEventArgs args) =>
        session?.Request(PlayerSession.StateCommand.Capture);

    private void RestoreState(object sender, RoutedEventArgs args) =>
        session?.Request(PlayerSession.StateCommand.Restore);

    private void OpenKeyBindings(object sender, RoutedEventArgs args)
    {
        var dialog = new KeyBindingsWindow(keyBindings, activeProfile) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            keyBindings = dialog.Result;
            keyBindings.Save();
            RefreshProfileMenu();
            ApplyProfile();
        }
        Keyboard.Focus(this);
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
        Keyboard.Focus(this);
    }

    private void ApplyProfile()
    {
        var localPlatform = localGames.FirstOrDefault(game =>
            string.Equals(game.FilePath, currentGamePath, StringComparison.OrdinalIgnoreCase))?.Machine;
        activeProfile = keyBindings.ResolveProfile(currentGamePath, localPlatform);
        pressed.Clear();
        UpdateInput();
        RefreshControlsText();
    }

    private void RefreshProfileMenu()
    {
        profileAutoItem.IsChecked = keyBindings.FixedProfile is null;
        profileFcItem.IsChecked = keyBindings.FixedProfile == GamePlatform.Fc;
        profileMdItem.IsChecked = keyBindings.FixedProfile == GamePlatform.Md;
        profileArcadeItem.IsChecked = keyBindings.FixedProfile == GamePlatform.Arcade;
        profileNeoGeoItem.IsChecked = keyBindings.FixedProfile == GamePlatform.NeoGeo;
    }

    private void RefreshControlsText()
    {
        var profileName = Platforms.Get(activeProfile).Name;
        if (localPlayerLabel is not null)
            controlsText.Text = $"当前键位：{profileName}    本机 {localPlayerLabel}  {keyBindings.Describe(activeProfile, 0)}，也可用手柄";
        else
            controlsText.Text = $"当前键位：{profileName}\n"
                + $"1P  {keyBindings.Describe(activeProfile, 0)}\n"
                + $"2P  {keyBindings.Describe(activeProfile, 1)}";
    }

    private void OnKeyDown(object sender, KeyEventArgs args)
    {
        if (session is null)
            return;
        if (args.Key is Key.F5 or Key.F8)
        {
            if (!args.IsRepeat && !session.IsOnline)
                session.Request(args.Key == Key.F5 ? PlayerSession.StateCommand.Capture : PlayerSession.StateCommand.Restore);
            args.Handled = true;
            return;
        }
        UpdateKey(args, down: true);
    }

    private void OnKeyUp(object sender, KeyEventArgs args) => UpdateKey(args, down: false);

    private void UpdateKey(KeyEventArgs args, bool down)
    {
        if (session is null || !keyBindings.IsBound(activeProfile, args.Key))
            return;
        if (down)
            pressed.Add(args.Key);
        else
            pressed.Remove(args.Key);
        UpdateInput();
        args.Handled = true;
    }

    private void UpdateInput()
    {
        if (!IsActive || session is null)
            return;
        session.SetInput((ushort)(padButtons.First | keyBindings.BuildMask(activeProfile, 0, pressed)),
            (ushort)(padButtons.Second | keyBindings.BuildMask(activeProfile, 1, pressed)));
    }

    private void OnDeactivated(object? sender, EventArgs args)
    {
        pressed.Clear();
        padButtons = default;
        session?.SetInput(0, 0);
    }

    private void StopGame(object sender, RoutedEventArgs args)
    {
        if (session is null)
            return;
        CloseGame();
        statusText.Text = idleStatus;
    }

    private void CloseGame()
    {
        var previous = session;
        session = null;
        previous?.FrameAvailable -= OnFrameAvailable;
        Interlocked.Exchange(ref presentPending, 0);
        RefreshUpdateButton();
        previous?.Dispose();
        if (previous?.Presenter is { } renderer)
        {
            renderer.Stop();
            rendererShutdown = renderer.Completion;
        }
        surface.Visibility = Visibility.Collapsed;
        renderStats.Visibility = Visibility.Collapsed;
        pressed.Clear();
        padButtons = default;
        currentGamePath = null;
        localPlayerLabel = null;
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
        updateToastTimer?.Stop();
        updateToastTimer = null;
        updateCancellation.Cancel();
        updateCancellation.Dispose();
        CloseGame();
        gamepads?.Dispose();
        if (enableAudio)
            SdlAudio.Shutdown();
        lifetime.Dispose();
        base.OnClosed(args);
    }

    private void RestoreWindowSettings()
    {
        if (RewindData.ReadWindowSettings() is not { } settings
            || !double.IsFinite(settings.Width) || !double.IsFinite(settings.Height))
            return;

        Width = Math.Clamp(settings.Width, MinWidth, Math.Max(MinWidth, SystemParameters.WorkArea.Width));
        Height = Math.Clamp(settings.Height, MinHeight, Math.Max(MinHeight, SystemParameters.WorkArea.Height));
        if (settings.Maximized)
            WindowState = WindowState.Maximized;
    }

    private void SaveWindowSettings()
    {
        var bounds = RestoreBounds;
        if (!bounds.IsEmpty && double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height))
            RewindData.SaveWindowSettings(new(bounds.Width, bounds.Height, WindowState == WindowState.Maximized));
    }
}
