using System.Windows;
using Velopack;

namespace Rewind.Pc;

public partial class App : Application
{
    [STAThread]
    private static void Main()
    {
        VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
