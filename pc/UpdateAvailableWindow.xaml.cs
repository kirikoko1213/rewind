using System.Windows;

namespace Rewind.Pc;

public partial class UpdateAvailableWindow : Window
{
    private UpdateAvailableWindow(string currentVersion, string latestVersion, bool canInstallNow)
    {
        InitializeComponent();
        versionText.Text = $"当前版本 {currentVersion}  →  最新版本 {latestVersion}";
        if (canInstallNow)
            return;

        questionText.Text = "当前正在游戏或联机中，退出后即可更新。";
        noteText.Text = $"退出游戏或取消联机房间后，再次点击「检查更新」即可更新到 {latestVersion}。";
        updateButton.Content = "知道了";
        laterButton.Visibility = Visibility.Collapsed;
    }

    internal static bool Ask(Window owner, string currentVersion, string latestVersion, bool canInstallNow)
    {
        var dialog = new UpdateAvailableWindow(currentVersion, latestVersion, canInstallNow) { Owner = owner };
        return dialog.ShowDialog() == true;
    }

    private void ConfirmUpdate(object sender, RoutedEventArgs args) => DialogResult = true;
}
