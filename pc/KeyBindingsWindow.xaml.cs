using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Rewind.Pc;

public partial class KeyBindingsWindow : Window
{
    private const string DefaultHint =
        "点击按键按钮后按下新键，Esc 取消；同一玩家重复的按键会自动互换。F5、F8 保留给临时存档和恢复。";

    private sealed record CaptureTarget(GamePlatform Platform, int Player, BindingAction Action, Button Button);

    private readonly KeyBindings working;
    private readonly Dictionary<(int Player, string ActionId), Button> buttons = new();
    private CaptureTarget? capture;

    internal KeyBindings Result => working;

    internal KeyBindingsWindow(KeyBindings settings, GamePlatform initialProfile)
    {
        InitializeComponent();
        working = settings.Clone();
        profileBox.ItemsSource = Platforms.All;
        profileBox.DisplayMemberPath = nameof(PlatformDefinition.Name);
        profileBox.SelectedItem = Platforms.All.FirstOrDefault(item => item.Platform == initialProfile)
            ?? Platforms.All[0];
    }

    private void OnProfileChanged(object sender, SelectionChangedEventArgs args)
    {
        CancelCapture();
        BuildRows();
    }

    private void BuildRows()
    {
        rowsHost.Children.Clear();
        buttons.Clear();
        if (profileBox.SelectedItem is not PlatformDefinition definition)
            return;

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
            button.Content = KeyNames.Format(working.GetKey(definition.Platform, player, actionId));
    }

    private void BeginCapture(GamePlatform platform, int player, BindingAction action, Button button)
    {
        CancelCapture();
        capture = new CaptureTarget(platform, player, action, button);
        button.Content = "按下新键…";
        hintText.Text = $"正在设置 {Platforms.Get(platform).Name} · {(player == 0 ? "1P" : "2P")} · {action.Label} 的按键（按 Esc 取消）";
    }

    private void CancelCapture()
    {
        if (capture is null)
            return;
        var target = capture;
        capture = null;
        target.Button.Content = KeyNames.Format(working.GetKey(target.Platform, target.Player, target.Action.Id));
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
        if (key is Key.F5 or Key.F8)
        {
            hintText.Text = "F5 和 F8 已用于临时存档和恢复，请按其他按键，或按 Esc 取消。";
            return;
        }
        if (key == Key.None || KeyInterop.VirtualKeyFromKey(key) == 0)
            return;

        working.SetKey(capture.Platform, capture.Player, capture.Action.Id, key);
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
