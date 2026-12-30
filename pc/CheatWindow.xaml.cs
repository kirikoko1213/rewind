using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Rewind.Pc;

public partial class CheatWindow : Window
{
    private readonly Dictionary<string, ComboBox> selectors = new();
    private readonly Brush divider = (Brush)Application.Current.FindResource("SurfaceBorderBrush");

    internal IReadOnlyDictionary<string, int> Result { get; private set; } = new Dictionary<string, int>();

    internal CheatWindow(string gameTitle, CheatPack pack, IReadOnlyDictionary<string, int>? selected, bool creatingRoom = false)
    {
        InitializeComponent();
        titleText.Text = $"金手指 · {gameTitle}";
        if (creatingRoom)
        {
            Title = "创建联机房间";
            subtitleText.Text = "金手指对双方生效，开局后不可修改。全部关闭即可创建普通房间。";
            confirmButton.Content = "创建房间";
        }
        for (var index = 0; index < pack.Groups.Length; index++)
        {
            var group = pack.Groups[index];
            var row = new Grid { Margin = new Thickness(1, 8, 1, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
            var label = new TextBlock
            {
                Text = group.Name,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 0, 18, 0),
            };
            var box = new ComboBox
            {
                MinHeight = 38,
                ItemsSource = new[] { "关闭" }.Concat(group.Options.Select(option => option.Label)).ToArray(),
            };
            box.SelectedIndex = selected is not null && selected.TryGetValue(group.Name, out var chosen)
                ? Math.Clamp(chosen, 0, group.Options.Length)
                : 0;
            Grid.SetColumn(label, 0);
            Grid.SetColumn(box, 1);
            row.Children.Add(label);
            row.Children.Add(box);
            selectors[group.Name] = box;
            rowsHost.Children.Add(row);
            if (index < pack.Groups.Length - 1)
                rowsHost.Children.Add(new Border { Height = 1, Background = divider, Margin = new Thickness(0, 2, 0, 2) });
        }
    }

    private void ResetAll(object sender, RoutedEventArgs args)
    {
        foreach (var selector in selectors.Values)
            selector.SelectedIndex = 0;
    }

    private void Confirm(object sender, RoutedEventArgs args)
    {
        Result = selectors.Where(item => item.Value.SelectedIndex > 0)
            .ToDictionary(item => item.Key, item => item.Value.SelectedIndex);
        DialogResult = true;
    }
}
