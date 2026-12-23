using System.IO;
using System.Windows;

namespace RaidCommand;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            try
            {
                var logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RaidCommand");
                Directory.CreateDirectory(logDir);
                File.AppendAllText(Path.Combine(logDir, "crash.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {args.Exception}\n\n");
            }
            catch { }
            args.Handled = true;
            System.Windows.MessageBox.Show(
                $"Произошла ошибка: {args.Exception.Message}\nПодробности записаны в %APPDATA%\\RaidCommand\\crash.log",
                "Raid Command", MessageBoxButton.OK, MessageBoxImage.Error);
        };

        var main = new MainWindow();
        MainWindow = main;
        main.Show();
    }
}
