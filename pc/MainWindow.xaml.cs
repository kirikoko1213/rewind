using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Rewind.Pc;

public partial class MainWindow : Window
{
    private static readonly Key[] FirstKeys = [Key.Z, Key.RightShift, Key.Enter, Key.Up,
        Key.Down, Key.Left, Key.Right, Key.X, Key.C, Key.V];
    private static readonly Key[] SecondKeys = [Key.G, Key.R, Key.T, Key.W,
        Key.S, Key.A, Key.D, Key.H, Key.J, Key.K];
    private static readonly int[] JoypadButtons = [0, 2, 3, 4, 5, 6, 7, 8, 1, 9];

    private readonly HashSet<Key> pressed = [];
    private readonly bool enableAudio;
    private readonly SdlGamepads? gamepads;
    private (ushort First, ushort Second) padButtons;
    private PlayerSession? session;
    private OnlineAccount? account;
    private WriteableBitmap? bitmap;
    private readonly string localControls;
    private readonly string idleStatus;

    public MainWindow()
    {
        InitializeComponent();
        localControls = controlsText.Text;
        idleStatus = statusText.Text;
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
        var running = new PlayerSession(path, enableAudio, room);
        session = running;
        RefreshUpdateButton();
        stopButton.IsEnabled = true;
        if (room is not null)
            controlsText.Text = $"本机 {room.PlayerLabel}  方向键 / ZXCV / 右 Shift 投币 / Enter 开始，也可用手柄";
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
            saveButton.IsEnabled = loadButton.IsEnabled = !session.IsOnline;
        }
        if (statusText.Text != session.Status)
            statusText.Text = session.Status;
        copyCodeButton.Visibility = session.Code is null ? Visibility.Collapsed : Visibility.Visible;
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
        if (session is null || (!FirstKeys.Contains(args.Key) && !SecondKeys.Contains(args.Key)))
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
        session.SetInput((ushort)(padButtons.First | Buttons(FirstKeys)),
            (ushort)(padButtons.Second | Buttons(SecondKeys)));
    }

    private ushort Buttons(Key[] keys)
    {
        ushort result = 0;
        for (var i = 0; i < keys.Length; i++)
        {
            if (pressed.Contains(keys[i]))
                result |= (ushort)(1 << JoypadButtons[i]);
        }
        return result;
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
        bitmap = null;
        screen.Source = null;
        stopButton.IsEnabled = false;
        copyCodeButton.Visibility = Visibility.Collapsed;
        saveButton.IsEnabled = loadButton.IsEnabled = false;
        controlsText.Text = localControls;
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
