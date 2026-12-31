using LockHunter.Mobile.Platforms.Android;
using LockHunter.Mobile.Services;
using Microsoft.Extensions.Logging;

namespace LockHunter.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        CrashLog.RegisterGlobalHandlers();
        CrashLog.WriteInfo("CreateMauiApp enter");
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
        // ВАЖНО (фикс чёрного экрана, v1208): ZXing.Net.Maui (.UseBarcodeReader) здесь НЕТ.
        // Его регистрация хендлеров/CameraX на части устройств (Xiaomi/HyperOS) роняла старт
        // ещё до первого кадра. Сканирование QR — отдельный нативный экран (QrScanActivity,
        // Camera2 + ZXing core), создаётся только по кнопке «Сканировать».
        builder
            .UseMauiApp<App>();

        // AddDebug убран: в net10 MAUI пакет Microsoft.Extensions.Logging.Debug больше не приходит транзитивно.

        builder.Services.AddSingleton<RelayPhoneService>();
        builder.Services.AddSingleton<IBiometricAuth, BiometricAuthService>();
        // MainPage НЕ регистрируем синглтоном и не резолвим через DI в CreateWindow (v1.2.0.5):
        // собираем страницу руками в App.CreateWindow — меньше слоёв между стартом и первым кадром.

        try
        {
            var app = builder.Build();
            CrashLog.WriteInfo("MauiApp built");
            return app;
        }
        catch (Exception ex) { CrashLog.Write(ex); throw; }
    }
}
