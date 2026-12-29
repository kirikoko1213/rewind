using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Input;
using Velopack;

namespace Rewind.Pc;

public partial class App : Application
{
    private static readonly string FontDirectory = ResolveFontDirectory();

    private static string ResolveFontDirectory()
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "Fonts", "PingFangSC");
        return File.Exists(Path.Combine(bundled, "PingFangSC-Regular.ttf"))
            ? bundled
            : Path.Combine(RewindData.DirectoryPath, "Fonts", "PingFangSC");
    }

    public static FontFamily UiFont { get; } = Directory.Exists(FontDirectory)
        ? new FontFamily(new Uri(FontDirectory + Path.DirectorySeparatorChar),
            "./#PingFang SC, PingFang SC, Microsoft YaHei UI, Segoe UI")
        : new FontFamily("PingFang SC, Microsoft YaHei UI, Segoe UI");

    // The refinec files expose Regular, Medium and Semibold as 400, 700 and 900 in WPF.
    public static FontWeight TitleWeight { get; } =
        File.Exists(Path.Combine(FontDirectory, "PingFangSC-Semibold.ttf")) ? FontWeights.Black : FontWeights.SemiBold;

    public App()
    {
        BindWindowCommand(SystemCommands.CloseWindowCommand, SystemCommands.CloseWindow);
        BindWindowCommand(SystemCommands.MinimizeWindowCommand, SystemCommands.MinimizeWindow);
        BindWindowCommand(SystemCommands.MaximizeWindowCommand, SystemCommands.MaximizeWindow);
        BindWindowCommand(SystemCommands.RestoreWindowCommand, SystemCommands.RestoreWindow);
    }

    private static void BindWindowCommand(RoutedCommand command, Action<Window> execute) =>
        CommandManager.RegisterClassCommandBinding(typeof(Window),
            new CommandBinding(command, (sender, _) => execute((Window)sender)));

    [STAThread]
    private static void Main()
    {
        VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
