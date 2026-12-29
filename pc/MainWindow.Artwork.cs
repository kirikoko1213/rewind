using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace Rewind.Pc;

public partial class MainWindow
{
    private CoverCache? covers;
    private string? selectedGame;
    private string? featuredId;
    private bool compact;
    private bool alphabetical;
    private Border? selectionFrame;
    private Brush Accent => (Brush)FindResource("AccentBrush");

    private int previousHomeButtons;

    private void NavigateHome(int buttons)
    {
        // SDL south confirms, east returns to the current tab. Only act on new presses.
        var pressed = buttons & ~previousHomeButtons;
        previousHomeButtons = buttons;
        if (pressed == 0) return;
        var tab = activeTab switch
        {
            HomeTab.Library => tabLibraryButton,
            HomeTab.MyGames => tabMyGamesButton,
            _ => tabLobbyButton
        };
        if ((pressed & (1 << 8)) != 0 || Keyboard.FocusedElement is not Button { IsVisible: true, IsEnabled: true } button)
        {
            tab.Focus();
            return;
        }
        if ((pressed & 1) != 0)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return;
        }
        var direction = (pressed & 0xf0) switch
        {
            0x10 => FocusNavigationDirection.Up,
            0x20 => FocusNavigationDirection.Down,
            0x40 => FocusNavigationDirection.Left,
            0x80 => FocusNavigationDirection.Right,
            _ => (FocusNavigationDirection?)null
        };
        if (direction.HasValue)
            button.MoveFocus(new TraversalRequest(direction.Value));
    }

    private void ResizeHome(object sender, SizeChangedEventArgs args)
    {
        if (hero == null || details == null) return;
        sidebar.Width = Math.Clamp(ActualWidth * 0.17, 170, 245);
        pageTitle.FontSize = ActualWidth < 930 ? 30 : 41;
        var contentWidth = ActualWidth - sidebar.Width - 42;
        var bannerHeight = Math.Min(ActualHeight * 0.395, contentWidth * 0.34);
        hero.Height = details.Height = Math.Clamp(Math.Min(bannerHeight, ActualHeight - 420), 154, 420);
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
        Text = text, ToolTip = text, FontSize = size, Foreground = color ?? Ink,
        FontWeight = size >= 20 ? App.TitleWeight : size >= 15 ? FontWeights.Bold : FontWeights.Normal,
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
        Color.FromRgb(234, 93, 80), Color.FromRgb(59, 142, 235), Color.FromRgb(142, 87, 202),
        Color.FromRgb(35, 162, 138), Color.FromRgb(236, 148, 55), Color.FromRgb(204, 78, 129)
    ];

    private static Color Mix(Color color, Color target, double weight) =>
        Color.FromRgb((byte)(color.R + (target.R - color.R) * weight),
            (byte)(color.G + (target.G - color.G) * weight),
            (byte)(color.B + (target.B - color.B) * weight));

    private static Color Tint(string key) => Palette[key.Sum(c => (int)c) % Palette.Length];

    private static Grid RoundedPanel(double radius)
    {
        var panel = new Grid();
        panel.SizeChanged += (_, e) =>
        {
            var r = Math.Min(radius, Math.Min(e.NewSize.Width, e.NewSize.Height) * 0.2);
            panel.Clip = new RectangleGeometry(new Rect(e.NewSize), r, r);
        };
        return panel;
    }

    private void LoadArt(Grid panel, string id, string hash, Action<BitmapSource> display)
    {
        if (covers is not { } cache || string.IsNullOrEmpty(hash)) return;
        panel.Loaded += Load;
        async void Load(object sender, RoutedEventArgs args)
        {
            panel.Loaded -= Load;
            if (cache != covers || await cache.Get(id, hash) is not { } image || cache != covers) return;
            display(image);
            if (SystemParameters.ClientAreaAnimation)
                panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0.65, 1, TimeSpan.FromMilliseconds(180)));
        }
    }

    private Grid Artwork(string id, string hash, string title, Action<Color>? colorChanged = null)
    {
        var tint = Tint(id);
        var layer = RoundedPanel(26);
        layer.Background = new LinearGradientBrush(Mix(tint, Colors.White, 0.25), Mix(tint, Colors.Black, 0.24), 64);
        var fallback = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12) };
        fallback.Children.Add(Label("◀◀", 16, Brushes.White));
        var name = Label(title, 18, Brushes.White);
        name.TextWrapping = TextWrapping.Wrap;
        name.MaxHeight = 78;
        fallback.Children.Add(name);
        layer.Children.Add(fallback);
        LoadArt(layer, id, hash, image =>
        {
            layer.Children.Clear();
            // Keep the entire box visible, extending non-square artwork into the margins.
            var color = CoverCache.ColorOf(image, tint);
            colorChanged?.Invoke(color);
            layer.Background = new SolidColorBrush(color);
            layer.Children.Add(new Border
            {
                Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill }, Opacity = 0.55,
                Effect = new System.Windows.Media.Effects.BlurEffect { Radius = 16 }
            });
            layer.Children.Add(new Border { Background = new ImageBrush(image) { Stretch = Stretch.Uniform } });
        });
        return layer;
    }

    private FrameworkElement Tile(string id, string hash, string title, string caption, string action,
        Action<Border> click, bool local = false)
    {
        var small = compact && !local;
        var body = new DockPanel();
        var frame = new Border
        {
            BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(2), Padding = new Thickness(2),
            CornerRadius = new CornerRadius(small ? 17 : 30), Child = Artwork(id, hash, small ? "" : title),
            Height = small ? 72 : 166
        };
        if (local && id == selectedGame)
        {
            frame.BorderBrush = Accent;
            selectionFrame = frame;
        }
        if (small) frame.Width = 72;
        else
        {
            DockPanel.SetDock(frame, Dock.Top);
            frame.SizeChanged += (_, e) =>
            {
                if (e.WidthChanged) frame.Height = e.NewSize.Width;
            };
        }
        body.Children.Add(frame);
        var metadata = new DockPanel { Margin = new Thickness(6, 2, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        var button = ActionButton(action, () => click(frame));
        button.ToolTip = title + "  " + action;
        if (!local)
        {
            button.Tag = "LibraryAction";
            button.Background = new SolidColorBrush(Color.FromRgb(230, 241, 255));
            button.Foreground = Accent;
            button.FontWeight = FontWeights.Bold;
            button.MinHeight = 28;
            button.Padding = new Thickness(11, 2, 11, 2);
            button.Margin = new Thickness(4, 0, 0, 0);
            button.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(button, Dock.Right);
            metadata.Children.Add(button);
        }
        var labels = new StackPanel();
        labels.Children.Add(Label(title, 16));
        labels.Children.Add(Label(caption, 13, MutedText));
        metadata.Children.Add(labels);
        body.Children.Add(metadata);
        FrameworkElement tile = body;
        if (local)
        {
            button.Content = body;
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Padding = new Thickness(0);
            button.BorderThickness = new Thickness(0);
            button.Background = Brushes.Transparent;
            tile = button;
        }
        else body.Background = Brushes.Transparent;
        tile.Margin = new Thickness(3, 2, 3, 12);
        var zoom = new ScaleTransform();
        frame.RenderTransformOrigin = new Point(0.5, 0.5);
        frame.RenderTransform = zoom;
        void Highlight()
        {
            var hot = tile.IsMouseOver || button.IsKeyboardFocused;
            frame.BorderBrush = hot || selectionFrame == frame ? Accent : Brushes.Transparent;
            if (!SystemParameters.ClientAreaAnimation) return;
            var scale = new DoubleAnimation(hot ? 1.018 : 1, TimeSpan.FromMilliseconds(140));
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty, scale);
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty, scale);
        }
        tile.MouseEnter += (_, _) => Highlight();
        tile.MouseLeave += (_, _) => Highlight();
        button.GotKeyboardFocus += (_, _) => Highlight();
        button.LostKeyboardFocus += (_, _) => Highlight();
        return tile;
    }

    private void Activate(CatalogGame entry, LocalGame? owned)
    {
        if (owned is null) _ = DownloadGameAsync(entry);
        else _ = LaunchFromMyGames(owned);
    }

    private Grid Banner(string id, string hash, string title, string subtitle, StackPanel actions, bool local)
    {
        var panel = RoundedPanel(29);
        var picture = new Border();
        var fade = new Border();
        panel.Children.Add(picture);
        panel.Children.Add(fade);
        void Paint(Color tint)
        {
            var baseColor = local ? Mix(tint, Colors.White, 0.87) : Mix(tint, Color.FromRgb(0, 45, 111), 0.56);
            panel.Background = new LinearGradientBrush(baseColor, Mix(tint, Colors.White, 0.16), 10);
            var gradient = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
            gradient.GradientStops.Add(new GradientStop(baseColor, 0.15));
            gradient.GradientStops.Add(new GradientStop(baseColor, 0.365));
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(0, baseColor.R, baseColor.G, baseColor.B), 0.70));
            fade.Background = gradient;
        }
        Paint(Tint(id));
        LoadArt(panel, id, hash, image =>
        {
            Paint(CoverCache.ColorOf(image, Tint(id)));
            // Extend the screenshot under the gradient and keep title lettering near the top.
            picture.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            picture.Effect = new System.Windows.Media.Effects.BlurEffect { Radius = 24 };
            var focus = new Border
            {
                Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Top },
                HorizontalAlignment = HorizontalAlignment.Right
            };
            panel.Children.Insert(1, focus);
            var mask = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
            mask.GradientStops.Add(new GradientStop(Colors.Transparent, 0));
            mask.GradientStops.Add(new GradientStop(Colors.Black, 0.22));
            focus.OpacityMask = mask;
            var aspect = (double)image.PixelWidth / image.PixelHeight;
            void SizePicture() => focus.Width =
                Math.Clamp(panel.ActualHeight * aspect, panel.ActualWidth * 0.375, panel.ActualWidth * 0.66);
            SizePicture();
            panel.SizeChanged += (_, _) => SizePicture();
        });
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(28, 0, 0, 0) };
        var eyebrow = Label(subtitle, 16, local ? MutedText : Brushes.White);
        eyebrow.FontWeight = FontWeights.SemiBold;
        info.Children.Add(eyebrow);
        var name = Label(title, 42, local ? Ink : Brushes.White);
        info.Children.Add(name);
        actions.Margin = new Thickness(0, 16, 0, 0);
        info.Children.Add(actions);
        panel.Children.Add(info);
        panel.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 720;
            name.FontSize = Math.Clamp(e.NewSize.Width * 0.52 / Math.Max(1, title.Length), narrow ? 21 : 26, narrow ? 28 : 42);
            actions.Margin = new Thickness(0, narrow ? 8 : 16, 0, 0);
            name.Width = eyebrow.Width = e.NewSize.Width * 0.55;
            name.HorizontalAlignment = eyebrow.HorizontalAlignment = HorizontalAlignment.Left;
            info.Margin = new Thickness(narrow ? 17 : 32, 0, 0, 0);
        };
        return panel;
    }

    private List<CatalogGame> featuredGames = [];

    private void Feature(CatalogGame entry, LocalGame? owned)
    {
        if (featuredId == entry.Id && hero.Content != null) return;
        featuredId = entry.Id;
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        var start = ActionButton(owned != null ? "▶   开始" : downloadingId == entry.Id ? "下载中…" : "获取",
            () => Activate(entry, owned));
        start.FontSize = 16;
        start.FontWeight = FontWeights.Bold;
        start.Padding = new Thickness(23, 9, 23, 9);
        start.Tag = "LibraryAction";
        start.Background = Brushes.White;
        start.Foreground = Accent;
        start.IsEnabled = downloadingId == null && pendingLobby == null;
        actions.Children.Add(start);
        var panel = Banner(entry.Id, entry.CoverSha256, entry.Title, $"{entry.PlatformName}   ·   {FormatSize(entry.Size)}", actions, false);
        if (featuredGames.Count > 1)
        {
            var next = ActionButton("❯", () =>
            {
                var game = featuredGames[(featuredGames.IndexOf(entry) + 1) % featuredGames.Count];
                Feature(game, localGames.FirstOrDefault(g => g.Id == game.Id));
            });
            next.HorizontalAlignment = HorizontalAlignment.Right;
            next.VerticalAlignment = VerticalAlignment.Center;
            next.Margin = new Thickness(0, 0, 16, 0);
            next.Width = next.Height = 40;
            next.Padding = new Thickness(0);
            next.Background = new SolidColorBrush(Color.FromArgb(212, 255, 255, 255));
            next.ToolTip = "下一款";
            panel.Children.Add(next);
        }
        hero.Content = panel;
    }

    private void Inspect(LocalGame game, string hash)
    {
        selectedGame = game.Id;
        details.Children.Clear();
        var played = game.LastPlayed > 0
            ? "上次游玩 · " + DateTimeOffset.FromUnixTimeMilliseconds(game.LastPlayed).LocalDateTime.ToString("yyyy-MM-dd HH:mm")
            : $"{game.PlatformName}   ·   {FormatSize(game.Size)}";
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        var play = ActionButton("▶   单机游玩", () => _ = PlayGame(game), true);
        var online = ActionButton("联机房间", () => StartHostLobby(game));
        play.FontSize = online.FontSize = 15;
        play.Padding = online.Padding = new Thickness(18, 8, 18, 8);
        online.Background = Brushes.White;
        online.Foreground = Accent;
        online.FontWeight = FontWeights.SemiBold;
        online.Margin = new Thickness(10, 0, 10, 0);
        var more = new Button
        {
            Content = "•••", ToolTip = "更多操作", Background = Brushes.White, Width = 42,
            Padding = new Thickness(0), ContextMenu = new ContextMenu { Background = Brushes.White }
        };
        if (BuiltinCheats.ForFile(game.FilePath) != null || catalog.Any(e => e.Id == game.Id && e.CheatRevision.Length > 0))
        {
            var cheat = new MenuItem { Header = "金手指" };
            cheat.Click += (_, _) => _ = OpenCheatsAsync(game);
            more.ContextMenu.Items.Add(cheat);
        }
        var delete = new MenuItem { Header = "删除游戏", Foreground = ErrorText };
        delete.Click += (_, _) => DeleteLocalGame(game);
        more.ContextMenu.Items.Add(delete);
        more.Click += (_, _) =>
        {
            more.ContextMenu.PlacementTarget = more;
            more.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            more.ContextMenu.IsOpen = true;
        };
        actions.Children.Add(play);
        actions.Children.Add(online);
        actions.Children.Add(more);
        actions.IsEnabled = pendingLobby == null && downloadingId == null && session == null;
        details.Children.Add(Banner(game.Id, hash, game.Title, played, actions, true));
    }

    private Border RoomCard(LobbyRoom room, string hash, Button join)
    {
        var card = new Border { CornerRadius = new CornerRadius(24), Padding = new Thickness(10), Margin = new Thickness(6) };
        void Paint(Color tint)
        {
            card.Background = new SolidColorBrush(Mix(tint, Colors.White, 0.91));
            card.BorderBrush = new SolidColorBrush(Mix(tint, Colors.White, 0.80));
            card.BorderThickness = new Thickness(1);
        }
        Paint(Tint(room.GameId));
        var content = new DockPanel();
        var art = Artwork(room.GameId, hash, room.GameTitle, Paint);
        art.Margin = new Thickness(0, 0, 19, 0);
        art.Width = art.Height = 150;
        card.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged) art.Width = art.Height = Math.Clamp(e.NewSize.Width * 0.36, 120, 190);
        };
        content.Children.Add(art);
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(Label(room.GameTitle, 21));
        var host = new DockPanel { Margin = new Thickness(0, 6, 6, 9) };
        var avatar = Label(room.Host[..1].ToUpperInvariant(), 13, Brushes.White);
        avatar.HorizontalAlignment = HorizontalAlignment.Center;
        avatar.VerticalAlignment = VerticalAlignment.Center;
        host.Children.Add(new Border { Background = new SolidColorBrush(Tint(room.Host)), CornerRadius = new CornerRadius(14),
            Width = 28, Height = 28, Margin = new Thickness(0, 0, 8, 0), Child = avatar });
        var players = Label("  1/2", 14, MutedText);
        DockPanel.SetDock(players, Dock.Right);
        host.Children.Add(players);
        host.Children.Add(Label(room.Host, 14, MutedText));
        info.Children.Add(host);
        if (room.CheatSummary.Length > 0)
        {
            var cheats = Label("金手指 · " + room.CheatSummary, 12, MutedText);
            cheats.TextWrapping = TextWrapping.Wrap;
            info.Children.Add(cheats);
        }
        join.HorizontalAlignment = HorizontalAlignment.Left;
        join.MinHeight = 36;
        join.Padding = new Thickness(20, 6, 20, 6);
        join.FontSize = 15;
        info.Children.Add(join);
        content.Children.Add(info);
        card.Child = content;
        return card;
    }
}
