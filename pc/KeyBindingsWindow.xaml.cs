using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Rewind.Pc;

public partial class KeyBindingsWindow : Window
{
    private const string DefaultHint =
        "点击键位后按键盘或手柄键，Esc 取消。快捷键仅限单机，同组重复按键自动互换。";

    private sealed record CaptureTarget(GamePlatform Platform, int Player, BindingAction Action, Button Button);

    private readonly KeyBindings working;
    private readonly Dictionary<(int Player, string ActionId), Button> buttons = new();
    private CaptureTarget? capture;
    private readonly SdlGamepads? gamepads;
    private (ushort First, ushort Second)? lastInput;
    private uint heldAtCapture;

    internal KeyBindings Result => working;

    internal KeyBindingsWindow(KeyBindings settings, GamePlatform initialProfile, SdlGamepads? gamepads, bool showShortcuts)
    {
        InitializeComponent();
        this.gamepads = gamepads;
        Loaded += (_, _) => System.Windows.Media.CompositionTarget.Rendering += TestGamepads;
        Closed += (_, _) => System.Windows.Media.CompositionTarget.Rendering -= TestGamepads;
        working = settings.Clone();
        if (showShortcuts) sectionBox.SelectedIndex = 1;
        profileBox.ItemsSource = Platforms.All;
        profileBox.DisplayMemberPath = nameof(PlatformDefinition.Name);
        profileBox.SelectedItem = Platforms.All.FirstOrDefault(item => item.Platform == initialProfile)
            ?? Platforms.All[0];
    }

    private void TestGamepads(object? sender, EventArgs args)
    {
        if (!IsActive) return;
        var input = gamepads?.Poll() ?? (0, 0);
        var status = gamepads?.Status ?? "手柄服务不可用，请检查 SDL3.dll";
        if (deviceText.Text != status) deviceText.Text = status;
        if (capture is not null)
        {
            uint held = Pack(input);
            uint pressed = held & ~heldAtCapture;
            heldAtCapture = held;
            if (pressed != 0)
            {
                int bit = System.Numerics.BitOperations.TrailingZeroCount(pressed);
                CompleteCapture(InputBinding.Gamepad(bit / 16, bit % 16));
            }
        }
        if (lastInput == input) return;
        lastInput = input;
        padTest.Text = input == (0, 0)
            ? "按手柄键测试。左摇杆与十字键共用方向。"
            : $"手柄1  {DescribePad(input.First)}     手柄2  {DescribePad(input.Second)}";
    }

    private static uint Pack((ushort First, ushort Second) input) =>
        input.First | ((uint)input.Second << 16);

    private static string DescribePad(ushort input) => input == 0 ? "—" :
        string.Join(" + ", KeyBindings.PadNames.Where((_, bit) => (input & (1 << bit)) != 0));

    private void OnProfileChanged(object sender, SelectionChangedEventArgs args)
    {
        if (rowsHost is null) return;
        CancelCapture();
        BuildRows();
    }

    private void BuildRows()
    {
        rowsHost.Children.Clear();
        buttons.Clear();
        if (profileBox.SelectedItem is not PlatformDefinition definition)
            return;

        if (sectionBox.SelectedIndex == 1)
        {
            foreach (var action in KeyBindings.Shortcuts)
            {
                var label = new TextBlock { Text = action.Label, VerticalAlignment = VerticalAlignment.Center };
                var button = CreateKeyButton(definition.Platform, KeyBindings.ShortcutGroup, action);
                var row = CreateRow(label, button, new Border(), header: false);
                Grid.SetColumnSpan(button, 2);
                rowsHost.Children.Add(row);
            }
            RefreshButtons();
            return;
        }

        rowsHost.Children.Add(CreateRow(
            new TextBlock { Text = "动作", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center },
            new TextBlock { Text = "1P 按键", FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
            new TextBlock { Text = "2P 按键", FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
            header: true));

        foreach (var action in definition.Actions)
        {
            var label = new TextBlock
            {
                Text = action.Label,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 6, 8, 6),
            };
            var first = CreateKeyButton(definition.Platform, 0, action);
            var second = CreateKeyButton(definition.Platform, 1, action);
            rowsHost.Children.Add(CreateRow(label, first, second, header: false));
        }
        RefreshButtons();
    }

    private Button CreateKeyButton(GamePlatform platform, int player, BindingAction action)
    {
        var button = new Button
        {
            Margin = new Thickness(4, 3, 4, 3),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        button.Click += (_, _) => BeginCapture(platform, player, action, button);
        buttons[(player, action.Id)] = button;
        return button;
    }

    private static Grid CreateRow(UIElement label, UIElement first, UIElement second, bool header)
    {
        var row = new Grid { Margin = new Thickness(0, header ? 0 : 2, 0, header ? 6 : 2) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        Grid.SetColumn(label, 0);
        Grid.SetColumn(first, 1);
        Grid.SetColumn(second, 2);
        row.Children.Add(label);
        row.Children.Add(first);
        row.Children.Add(second);
        if (header)
        {
            label.SetValue(MarginProperty, new Thickness(0, 4, 0, 4));
            first.SetValue(MarginProperty, new Thickness(4, 4, 4, 4));
            second.SetValue(MarginProperty, new Thickness(4, 4, 4, 4));
        }
        return row;
    }

    private void RefreshButtons()
    {
        if (profileBox.SelectedItem is not PlatformDefinition definition)
            return;
        foreach (var ((player, actionId), button) in buttons)
            button.Content = working.GetBinding(definition.Platform, player, actionId).Label;
    }

    private void BeginCapture(GamePlatform platform, int player, BindingAction action, Button button)
    {
        CancelCapture();
        heldAtCapture = Pack(gamepads?.Poll() ?? (0, 0));
        capture = new CaptureTarget(platform, player, action, button);
        button.Content = "按下新键…";
        var group = player == KeyBindings.ShortcutGroup ? "快捷键" : $"{player + 1}P";
        hintText.Text = $"正在设置 {Platforms.Get(platform).Name} · {group} · {action.Label}，请按键盘或手柄键（Esc 取消）";
    }

    private void CancelCapture()
    {
        if (capture is null)
            return;
        var target = capture;
        capture = null;
        target.Button.Content = working.GetBinding(target.Platform, target.Player, target.Action.Id).Label;
        hintText.Text = DefaultHint;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs args)
    {
        if (capture is null)
            return;
        args.Handled = true;
        if (args.IsRepeat)
            return;
        var key = args.Key switch
        {
            Key.System => args.SystemKey,
            Key.ImeProcessed => args.ImeProcessedKey,
            _ => args.Key
        };
        if (key == Key.Escape)
        {
            CancelCapture();
            return;
        }
        if (key == Key.None || KeyInterop.VirtualKeyFromKey(key) == 0)
            return;

        CompleteCapture(new InputBinding(key));
    }

    private void CompleteCapture(InputBinding binding)
    {
        if (capture is null) return;
        if (!working.SetBinding(capture.Platform, capture.Player, capture.Action.Id, binding))
        {
            hintText.Text = $"{binding.Label} 已被{(capture.Player == KeyBindings.ShortcutGroup ? "玩家键位" : "快捷键")}占用，请换一个键或按 Esc 取消。";
            return;
        }
        capture = null;
        RefreshButtons();
        hintText.Text = "已设置。可以继续点击其他按键修改，完成后点「确定」。";
    }

    private void ResetProfile(object sender, RoutedEventArgs args)
    {
        if (profileBox.SelectedItem is not PlatformDefinition definition)
            return;
        CancelCapture();
        working.ResetProfile(definition.Platform);
        RefreshButtons();
        hintText.Text = $"已恢复 {definition.Name} 的默认键位，点「确定」保存。";
    }

    private void Confirm(object sender, RoutedEventArgs args)
    {
        CancelCapture();
        DialogResult = true;
    }
}
