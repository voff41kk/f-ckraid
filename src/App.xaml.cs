using System.IO;
using System.Threading;
using System.Windows;

namespace RaidCommand;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Local\RaidCommand_SingleInstance_Mutex";
    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        try
        {
            _singleInstanceMutex = new Mutex(initiallyOwned: false, SingleInstanceMutexName);
            try
            {
                _ownsMutex = _singleInstanceMutex.WaitOne(2000, exitContext: false);
            }
            catch (AbandonedMutexException)
            {
                _ownsMutex = true;
            }
        }
        catch
        {
            _ownsMutex = true;
        }

        if (!_ownsMutex)
        {
            System.Windows.MessageBox.Show(
                "F*CK RAID уже запущен.",
                "F*CK RAID",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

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

    public void ReleaseSingleInstanceMutex()
    {
        if (_singleInstanceMutex != null && _ownsMutex)
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { }
            _ownsMutex = false;
        }
    }

    public bool TryReacquireSingleInstanceMutex()
    {
        if (_singleInstanceMutex == null) return false;
        if (_ownsMutex) return true;
        try
        {
            _ownsMutex = _singleInstanceMutex.WaitOne(1000, exitContext: false);
        }
        catch (AbandonedMutexException)
        {
            _ownsMutex = true;
        }
        catch
        {
            _ownsMutex = false;
        }
        return _ownsMutex;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_singleInstanceMutex != null)
        {
            if (_ownsMutex)
            {
                try { _singleInstanceMutex.ReleaseMutex(); } catch { }
                _ownsMutex = false;
            }
            try { _singleInstanceMutex.Dispose(); } catch { }
            _singleInstanceMutex = null;
        }
        base.OnExit(e);
    }
}
