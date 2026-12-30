using System.Windows;

namespace Rewind.Pc;

public partial class AboutWindow : Window
{
    internal AboutWindow(string version)
    {
        InitializeComponent();
        versionText.Text = $"当前版本 {version}";
    }
}
