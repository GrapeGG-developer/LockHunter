using System.Windows;

namespace LockHunter.Desktop;

public partial class App : System.Windows.Application
{
    private static Mutex? _mutex;
    internal bool StartHidden;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _mutex = new Mutex(true, "LockHunter_SingleInstance_Mutex", out bool createdNew);
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        StartHidden = e.Args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase));

        var main = new MainWindow { StartHidden = StartHidden };
        MainWindow = main;
        main.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mutex?.ReleaseMutex();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
