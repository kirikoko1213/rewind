using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Rewind.Pc;

public partial class MainWindow
{
    private CoverCache? covers;
    private string? selectedGame;
    private string? featuredId;
    private bool compact;
    private bool alphabetical;
    private Border? selectionFrame;
    private Brush Lime => (Brush)FindResource("AccentBrush");

    private void ResizeHome(object sender, SizeChangedEventArgs args)
    {
        if (hero != null) hero.Height = Math.Clamp(ActualHeight * 0.30 - 10, 152, 310);
    }

    private void MinimizeWindow(object sender, RoutedEventArgs args) => WindowState = WindowState.Minimized;
    private void ToggleWindow(object sender, RoutedEventArgs args) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseWindow(object sender, RoutedEventArgs args) => Close();

    private void ToggleLayout(object sender, RoutedEventArgs args)
    {
        compact = !compact;
        viewButton.Content = compact ? "封面视图" : "列表视图";
        RebuildLibrary();
    }

    private void ToggleSort(object sender, RoutedEventArgs args)
    {
        alphabetical = !alphabetical;
        sortButton.Content = alphabetical ? "游戏名称 ↑" : "最近游玩 ↓";
        RebuildMyGames();
    }

    private static TextBlock Label(string text, double size, Brush? color = null) => new()
    {
        Text = text, ToolTip = text, FontSize = size, Foreground = color ?? Brushes.White,
        FontWeight = size >= 15 ? FontWeights.Bold : FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 3)
    };

    private Button ActionButton(string text, Action action, bool primary = false)
    {
        var button = new Button { Content = text, Padding = new Thickness(14, 7, 14, 7) };
        if (primary) button.Style = (Style)FindResource("PrimaryButtonStyle");
        button.Click += (_, _) => action();
        return button;
    }

    private static readonly Color[] Palette =
    [
        Color.FromRgb(186, 67, 47), Color.FromRgb(53, 87, 185), Color.FromRgb(137, 66, 164),
        Color.FromRgb(20, 125, 116), Color.FromRgb(188, 105, 28), Color.FromRgb(161, 53, 98)
    ];

    // Full artwork over a dimmed crop of itself, including landscape and square box art.
    private Grid Artwork(string id, string hash, string title, bool backdrop = false)
    {
        var tint = Palette[id.Sum(c => (int)c) % Palette.Length];
        var layer = new Grid { ClipToBounds = true, Background = new LinearGradientBrush(tint, Color.FromRgb(19, 20, 26), 60) };
        var fallback = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12) };
        fallback.Children.Add(Label("◀◀", 18, Lime));
        var name = Label(title, 19);
        name.TextWrapping = TextWrapping.Wrap;
        name.MaxHeight = 84;
        fallback.Children.Add(name);
        if (!backdrop) layer.Children.Add(fallback);
        var crop = new Border { Opacity = backdrop ? 0.82 : 0.32 };
        if (!backdrop) crop.Effect = new System.Windows.Media.Effects.BlurEffect { Radius = 18 };
        var full = new Border();
        layer.Children.Add(crop);
        if (!backdrop) layer.Children.Add(full);
        if (covers is { } cache && !string.IsNullOrEmpty(hash))
        {
            layer.Loaded += async (_, _) =>
            {
                if (crop.Background is not null || cache != covers || await cache.Get(id, hash) is not { } image)
                    return;
                fallback.Visibility = Visibility.Collapsed;
                crop.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
                full.Background = new ImageBrush(image) { Stretch = Stretch.Uniform };
                if (SystemParameters.ClientAreaAnimation)
                    layer.BeginAnimation(OpacityProperty, new DoubleAnimation(0.3, 1, TimeSpan.FromMilliseconds(220)));
            };
        }
        return layer;
    }

    private Button Tile(string id, string hash, string title, string caption, string action,
        Action<Border> click, bool local = false)
    {
        var small = compact && !local;
        var body = new DockPanel();
        var art = Artwork(id, hash, small ? "" : title);
        var frame = new Border
        {
            BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(2), Padding = new Thickness(2),
            CornerRadius = new CornerRadius(8), Child = art, Height = small ? 78 : 204
        };
        if (local && id == selectedGame)
        {
            frame.BorderBrush = Lime;
            selectionFrame = frame;
        }
        if (small)
        {
            frame.Width = 68;
        }
        else
        {
            DockPanel.SetDock(frame, Dock.Top);
            frame.SizeChanged += (_, e) =>
            {
                if (e.WidthChanged) frame.Height = Math.Clamp(e.NewSize.Width * 1.32, 145, 350);
            };
        }
        body.Children.Add(frame);
        var labels = new StackPanel { Margin = new Thickness(5, 2, 5, 0), VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(Label(title, 15));
        var meta = new DockPanel();
        var hint = Label(action, 12, Lime);
        DockPanel.SetDock(hint, Dock.Right);
        meta.Children.Add(hint);
        meta.Children.Add(Label(caption, 12, MutedText));
        labels.Children.Add(meta);
        body.Children.Add(labels);
        var button = new Button
        {
            Content = body, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(0),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Margin = new Thickness(5, 3, 5, 12),
            ToolTip = title + "  " + action
        };
        var zoom = new ScaleTransform();
        frame.RenderTransformOrigin = new Point(0.5, 0.5);
        frame.RenderTransform = zoom;
        void Highlight()
        {
            var hot = button.IsMouseOver || button.IsKeyboardFocused;
            frame.BorderBrush = hot || selectionFrame == frame ? Lime : Brushes.Transparent;
            if (!SystemParameters.ClientAreaAnimation) return;
            var scale = new DoubleAnimation(hot ? 1.025 : 1, TimeSpan.FromMilliseconds(140));
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty, scale);
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty, scale);
        }
        button.MouseEnter += (_, _) => Highlight();
        button.MouseLeave += (_, _) => Highlight();
        button.GotKeyboardFocus += (_, _) => Highlight();
        button.LostKeyboardFocus += (_, _) => Highlight();
        button.Click += (_, _) => click(frame);
        return button;
    }

    private void Activate(CatalogGame entry, LocalGame? owned)
    {
        if (owned is null) _ = DownloadGameAsync(entry);
        else
        {
            selectedGame = owned.Id;
            selectedCategory = "all";
            ShowMyGames(this, new RoutedEventArgs());
        }
    }

    private void Feature(CatalogGame entry, LocalGame? owned)
    {
        if (featuredId == entry.Id && hero.Content != null) return;
        featuredId = entry.Id;
        var panel = Artwork(entry.Id, entry.CoverSha256, entry.Title, true);
        panel.Children.Add(new Border
        {
            Background = new LinearGradientBrush(Color.FromArgb(252, 15, 16, 19), Color.FromArgb(35, 15, 16, 19), 0)
        });
        var cover = Artwork(entry.Id, entry.CoverSha256, entry.Title);
        cover.HorizontalAlignment = HorizontalAlignment.Right;
        cover.Margin = new Thickness(0, 12, 60, 12);
        cover.Width = 170;
        panel.Children.Add(cover);
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(38, 0, 270, 0) };
        info.Children.Add(Label($"{entry.PlatformName}    /    {FormatSize(entry.Size)}", 14, Lime));
        var title = Label(entry.Title, 34);
        title.FontStyle = FontStyles.Italic;
        info.Children.Add(title);
        var start = ActionButton(owned != null ? "▶   开始游戏" : downloadingId == entry.Id ? "下载中…" : "↓   下载游戏",
            () => { if (owned != null) _ = LaunchFromMyGames(owned); else _ = DownloadGameAsync(entry); }, true);
        start.HorizontalAlignment = HorizontalAlignment.Left;
        start.Margin = new Thickness(0, 12, 0, 0);
        start.IsEnabled = downloadingId == null && pendingLobby == null;
        info.Children.Add(start);
        panel.Children.Add(info);
        hero.Content = panel;
    }

    private void Inspect(LocalGame game, string hash)
    {
        selectedGame = game.Id;
        details.Children.Clear();
        var layout = new DockPanel { Background = CardBackground };
        var info = new StackPanel { Margin = new Thickness(18, 8, 18, 12) };
        DockPanel.SetDock(info, Dock.Bottom);
        info.Children.Add(Label(game.Title, 23));
        var played = game.LastPlayed > 0
            ? "上次游玩  " + DateTimeOffset.FromUnixTimeMilliseconds(game.LastPlayed).LocalDateTime.ToString("yyyy-MM-dd HH:mm")
            : "尚未启动";
        info.Children.Add(Label($"{game.PlatformName}   ·   {FormatSize(game.Size)}", 13, MutedText));
        info.Children.Add(Label(played, 13, MutedText));
        var play = ActionButton("▶    单机游玩", () => _ = PlayGame(game), true);
        play.Margin = new Thickness(0, 12, 0, 8);
        info.Children.Add(play);
        info.Children.Add(ActionButton("联机房间", () => StartHostLobby(game)));
        var tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        if (BuiltinCheats.ForFile(game.FilePath) != null || catalog.Any(e => e.Id == game.Id && e.CheatRevision.Length > 0))
            tools.Children.Add(ActionButton("金手指", () => _ = OpenCheatsAsync(game)));
        tools.Children.Add(ActionButton("删除游戏", () => DeleteLocalGame(game)));
        foreach (Button button in tools.Children) button.Style = (Style)FindResource("LinkButtonStyle");
        info.Children.Add(tools);
        info.IsEnabled = pendingLobby == null && downloadingId == null && session == null;
        layout.Children.Add(info);
        layout.Children.Add(Artwork(game.Id, hash, game.Title));
        details.Children.Add(layout);
    }
}
