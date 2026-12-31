using LockHunter.Mobile.Platforms.Android;
using LockHunter.Mobile.Services;
using Microsoft.Extensions.Logging;
using ZXing.Net.Maui.Controls; // UseBarcodeReader: без этого хендлер CameraBarcodeReaderView не зарегистрирован и приложение падает на старте

namespace LockHunter.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        // Краш-диагностика: падаем — пишем в lockhunter-crash.txt (см. CrashLog).
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) CrashLog.Write(ex);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            CrashLog.Write(e.Exception);
            e.SetObserved();
        };

        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>().UseBarcodeReader();

        // AddDebug убран: в net10 MAUI пакет Microsoft.Extensions.Logging.Debug больше не приходит транзитивно.

        builder.Services.AddSingleton<RelayPhoneService>();
        builder.Services.AddSingleton<IBiometricAuth, BiometricAuthService>();
        builder.Services.AddSingleton<MainPage>();

        try { return builder.Build(); }
        catch (Exception ex) { CrashLog.Write(ex); throw; }
    }
}
