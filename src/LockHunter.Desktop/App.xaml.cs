using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace LockHunter.Desktop;

public partial class App : System.Windows.Application
{
    private static Mutex? _mutex;
    private TcpListener? _showListener;
    private readonly DateTime _startedAt = DateTime.Now;

    private const string MutexName = "LockHunter_SingleInstance_Mutex";
    private const int ShowSignalPort = 18081; // loopback-сигнал «покажи окно» второму запуску

    internal bool StartHidden;
    internal MainWindow? MainWin;

    internal static string LogDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LockHunter", "logs");
    internal static string LogPath => Path.Combine(LogDir, "lockhunter.log");

    /// <summary>Лог запуска/падений: «кликнул — ничего не произошло» больше не бывает молча.</summary>
    internal static void StartupTrace(string message)
    {
        try
        {
            Directory.CreateDirectory(LogDir);
            File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
        }
        catch { /* лог не должен ронять приложение */ }
    }

    /// <summary>Сигнал уже запущенному (в трее) экземпляру: показать окно.</summary>
    internal static bool SignalShowToRunningInstance()
    {
        try
        {
            using var client = new TcpClient();
            var connect = client.ConnectAsync(IPAddress.Loopback, ShowSignalPort);
            if (!connect.Wait(500) || !client.Connected) return false;
            using var stream = client.GetStream();
            stream.WriteByte(1);
            stream.Flush();
            return true;
        }
        catch { return false; }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        StartupTrace($"OnStartup (args: {string.Join(" ", e.Args)})");

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
        {
            StartupTrace($"UNHANDLED (AppDomain): {ex.ExceptionObject}");
            if (ex.ExceptionObject is Exception aex)
            {
                Services.CrashReportService.WriteReport("AppDomain", aex, "appdomain");
                // Фатальный краш: процесс сейчас умрёт — даём фоновой автоотправке шанс уйти (до 10 сек).
                try { Services.CrashReportService.LastSendTask?.Wait(TimeSpan.FromSeconds(10)); } catch { }
            }
        };
        TaskScheduler.UnobservedTaskException += (_, ex) =>
        {
            StartupTrace($"UNOBSERVED TASK: {ex.Exception}");
            Services.CrashReportService.WriteReport("TaskScheduler", ex.Exception, "task");
            ex.SetObserved();
        };
        StartupTrace($"Crash auto-send: {Services.CrashReportService.DescribeAutoSendState()}");

        StartHidden = e.Args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase));

        // 1) Уже запущен (висит в трее)? Показать его окно и выйти — БЕЗ запроса UAC.
        //    Раньше второй запуск молча завершался по мьютексу: «кликаю — ничего не происходит».
        bool alreadyRunning = false;
        try
        {
            using var existing = Mutex.OpenExisting(MutexName);
            alreadyRunning = true;
        }
        catch (UnauthorizedAccessException) { alreadyRunning = true; /* чужой (повышенный) экземпляр есть */ }
        catch (Exception) { /* объекта нет — не запущен */ }

        if (alreadyRunning)
        {
            bool signaled = SignalShowToRunningInstance();
            StartupTrace($"Second instance: already running, window signal sent = {signaled}");
            if (!signaled)
            {
                System.Windows.MessageBox.Show(
                    "LockHunter уже запущен — посмотрите его значок в трее (у часов) и кликните дважды.\n\n" +
                    "Если там старая версия: кликните её значок в трее правой кнопкой → «Выход», затем запустите эту версию снова.",
                    "LockHunter", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            }
            Shutdown();
            return;
        }

        // 2) Повышение прав кодом вместо манифеста requireAdministrator:
        //    кастомный манифест ломал запуск (SxS-ошибка) у сборки не под Windows.
        if (!WindowsPrincipalHelper.IsAdministratorStatic())
        {
            try
            {
                string args = string.Join(" ", e.Args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
                var psi = new ProcessStartInfo(Environment.ProcessPath!, args)
                {
                    Verb = "runas",
                    UseShellExecute = true,
                };
                Process.Start(psi);
                StartupTrace("Relaunched elevated (runas).");
            }
            catch (Exception ex)
            {
                StartupTrace($"Elevation relaunch failed: {ex}");
                System.Windows.MessageBox.Show($"LockHunter нужны права администратора для доступа к USB-носителю.\n\n{ex.Message}",
                    "LockHunter", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }
            Shutdown();
            return;
        }

        // 3) Один экземпляр: мьютекс создаём только после elevation.
        _mutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            SignalShowToRunningInstance();
            StartupTrace("Second instance (post-elevation mutex): exiting.");
            Shutdown();
            return;
        }

        // 4) Главное окно. Падение конструктора больше не молчаливое.
        try
        {
            var main = new MainWindow { StartHidden = StartHidden };
            MainWindow = main;
            MainWin = main;
            main.Show();
            StartupTrace("MainWindow shown.");
            StartShowListener();
        }
        catch (Exception ex)
        {
            StartupTrace($"MainWindow init FAILED: {ex}");
            System.Windows.MessageBox.Show(
                $"Не удалось запустить LockHunter.\n\n{ex.Message}\n\nПодробности записаны в лог:\n{LogPath}",
                "LockHunter", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            Shutdown();
        }
    }

    private void StartShowListener()
    {
        try
        {
            _showListener = new TcpListener(IPAddress.Loopback, ShowSignalPort);
            _showListener.Start();
            _ = Task.Run(async () =>
            {
                while (_showListener != null)
                {
                    TcpClient client;
                    try { client = await _showListener.AcceptTcpClientAsync(); }
                    catch { break; }
                    try { using (client) { client.GetStream().ReadByte(); } } catch { }
                    try { Dispatcher.Invoke(() => MainWin?.RequestShowFromSecondInstance()); }
                    catch { /* приложение завершается */ }
                }
            });
            StartupTrace($"Show-listener listening on 127.0.0.1:{ShowSignalPort}.");
        }
        catch (Exception ex)
        {
            StartupTrace($"Show-listener failed: {ex.Message}");
        }
    }

    private static DateTime _lastCrashDialogAt = DateTime.MinValue;

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        StartupTrace($"DISPATCHER UNHANDLED: {e.Exception}");
        e.Handled = true; // не умираем молча; детали — в отчёте и логе

        string? reportPath = null;
        try { reportPath = Services.CrashReportService.WriteReport("Dispatcher", e.Exception, "dispatcher"); }
        catch { /* отчёт не должен ронять обработчик */ }

        // Диалог — не чаще раза в 30 секунд: повторяющиеся ошибки (таймеры превью) не плодят окна.
        if ((DateTime.Now - _lastCrashDialogAt).TotalSeconds < 30) return;
        _lastCrashDialogAt = DateTime.Now;
        try
        {
            string text = "В LockHunter произошла ошибка.\n\n" +
                          $"{e.Exception.Message}\n\n" +
                          (reportPath != null
                              ? $"Отчёт об ошибке сохранён:\n{reportPath}\n\nОткрыть папку с отчётами?"
                              : $"Подробности записаны в лог:\n{LogPath}");
            var answer = System.Windows.MessageBox.Show(
                text, "LockHunter", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Error);
            if (answer == System.Windows.MessageBoxResult.Yes)
                Services.CrashReportService.OpenReportsFolder();
        }
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _showListener?.Stop(); } catch { }
        _showListener = null;
        try { _mutex?.ReleaseMutex(); } catch { }
        _mutex?.Dispose();
        _mutex = null;
        StartupTrace("OnExit.");
        base.OnExit(e);
    }
}

internal static class WindowsPrincipalHelper
{
    public static bool IsAdministratorStatic() =>
        new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
}
