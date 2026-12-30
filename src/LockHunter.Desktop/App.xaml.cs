using System.Diagnostics;
using System.Security.Principal;
using System.Windows;

namespace LockHunter.Desktop;

public partial class App : System.Windows.Application
{
    private static Mutex? _mutex;
    internal bool StartHidden;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Повышение прав кодом вместо манифеста requireAdministrator:
        // кастомный манифест ломал запуск (SxS-ошибка) у сборки не под Windows.
        if (!WindowsPrincipalHelper.IsAdministratorStatic())
        {
            try
            {
                var psi = new ProcessStartInfo(Environment.ProcessPath!, string.Join(" ", e.Args))
                {
                    Verb = "runas",
                    UseShellExecute = true,
                };
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"LockHunter нужны права администратора для доступа к USB-носителю.\n\n{ex.Message}",
                    "LockHunter", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }
            Shutdown();
            return;
        }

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

internal static class WindowsPrincipalHelper
{
    public static bool IsAdministratorStatic() =>
        new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
}
