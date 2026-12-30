using LockHunter.Mobile.Platforms.Android;
using LockHunter.Mobile.Services;
using Microsoft.Extensions.Logging;
using ZXing.Net.Maui.Controls; // UseBarcodeReader: без этого хендлер CameraBarcodeReaderView не зарегистрирован и приложение падает на старте

namespace LockHunter.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>().UseBarcodeReader();

        // AddDebug убран: в net10 MAUI пакет Microsoft.Extensions.Logging.Debug больше не приходит транзитивно.

        builder.Services.AddSingleton<RelayPhoneService>();
        builder.Services.AddSingleton<IBiometricAuth, BiometricAuthService>();
        builder.Services.AddSingleton<MainPage>();

        return builder.Build();
    }
}
