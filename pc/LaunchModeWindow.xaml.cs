using System.Windows;

namespace Rewind.Pc;

internal enum LaunchMode { Single, Online }

public partial class LaunchModeWindow : Window
{
    private LaunchModeWindow(string gameTitle)
    {
        InitializeComponent();
        titleText.Text = $"「{gameTitle}」";
    }

    internal LaunchMode? Result { get; private set; }

    internal static LaunchMode? Choose(Window owner, string gameTitle)
    {
        var dialog = new LaunchModeWindow(gameTitle) { Owner = owner };
        return dialog.ShowDialog() == true ? dialog.Result : null;
    }

    private void Single(object sender, RoutedEventArgs args)
    {
        Result = LaunchMode.Single;
        DialogResult = true;
    }

    private void Online(object sender, RoutedEventArgs args)
    {
        Result = LaunchMode.Online;
        DialogResult = true;
    }
}
