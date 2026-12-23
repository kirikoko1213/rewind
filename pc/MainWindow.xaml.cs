using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Rewind.Pc;

public partial class MainWindow : Window
{
    private readonly HashSet<Key> pressed = [];
    private readonly bool enableAudio;
    private readonly SdlGamepads? gamepads;
    private KeyBindings keyBindings;
    private GamePlatform activeProfile;
    private string? currentGamePath;
    private string? localPlayerLabel;
    private (ushort First, ushort Second) padButtons;
    private PlayerSession? session;
    private OnlineAccount? account;
    private WriteableBitmap? bitmap;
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
        var arguments = Environment.GetCommandLineArgs();
        if (arguments.Length == 2 && !arguments[1].StartsWith("--", StringComparison.Ordinal))
            Loaded += async (_, _) => await PlayGame(arguments[1]);
        ContentRendered += OnFirstRender;
    }

    private async void OpenGame(object sender, RoutedEventArgs args)
    {
        if (PickGame() is { } path)
            await PlayGame(path);
    }

    private async void OpenLan(object sender, RoutedEventArgs args)
    {
        var dialog = new LanRoomWindow { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Room is { } room && PickGame() is { } path)
            await PlayGame(path, room);
    }

    private async void OpenRelay(object sender, RoutedEventArgs args)
    {
        var dialog = new RelayRoomWindow(account) { Owner = this };
        var confirmed = dialog.ShowDialog() == true;
        account = dialog.Account;
        if (confirmed && dialog.Room is { } room && PickGame() is { } path)
            await PlayGame(path, room);
    }

    private string? PickGame()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "支持的游戏 (*.nes;*.zip;*.7z)|*.nes;*.zip;*.7z|FC ROM (*.nes)|*.nes|FBNeo ROM 集 (*.zip;*.7z)|*.zip;*.7z",
            CheckFileExists = true,
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private async Task PlayGame(string path, GameRoom? room = null)
    {
        CloseGame();
        currentGamePath = path;
        localPlayerLabel = room?.PlayerLabel;
        ApplyProfile();
        var running = new PlayerSession(path, enableAudio, room);
        session = running;
        RefreshUpdateButton();
        stopMenuItem.IsEnabled = true;
        RefreshControlsText();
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
        if (session.Present(ref bitmap, out var aspectRatio, out var rotation) && bitmap is not null)
        {
            screen.Width = bitmap.PixelHeight * aspectRatio;
            screen.Height = bitmap.PixelHeight;
            if (screen.LayoutTransform is not RotateTransform transform || transform.Angle != -90 * rotation)
                screen.LayoutTransform = new RotateTransform(-90 * rotation);
            if (screen.Source != bitmap)
                screen.Source = bitmap;
            saveMenuItem.IsEnabled = loadMenuItem.IsEnabled = !session.IsOnline;
        }
        if (statusText.Text != session.Status)
            statusText.Text = session.Status;
        copyCodeMenuItem.IsEnabled = session.Code is not null;
    }

    private void CopyRoomCode(object sender, RoutedEventArgs args)
    {
        if (session?.Code is { } code)
        {
            try { Clipboard.SetText(code); }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                MessageBox.Show(this, "剪贴板暂时不可用，可以手动复制状态栏里的房间码。", "Rewind");
            }
        }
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
        activeProfile = keyBindings.ResolveProfile(currentGamePath);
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
        CloseGame();
        statusText.Text = idleStatus;
    }

    private void CloseGame()
    {
        var previous = session;
        session = null;
        RefreshUpdateButton();
        previous?.Dispose();
        pressed.Clear();
        padButtons = default;
        currentGamePath = null;
        localPlayerLabel = null;
        bitmap = null;
        screen.Source = null;
        stopMenuItem.IsEnabled = false;
        copyCodeMenuItem.IsEnabled = false;
        saveMenuItem.IsEnabled = loadMenuItem.IsEnabled = false;
        ApplyProfile();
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
        updateCancellation.Cancel();
        updateCancellation.Dispose();
        CloseGame();
        gamepads?.Dispose();
        if (enableAudio)
            SdlAudio.Shutdown();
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
