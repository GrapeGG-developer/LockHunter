using LockHunter.Mobile.Platforms.Android;
using LockHunter.Mobile.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Graphics;

namespace LockHunter.Mobile;

public partial class App : Application
{
    private readonly IServiceProvider _services;

    public App(IServiceProvider services)
    {
        CrashLog.WriteInfo("App ctor enter");
        InitializeComponent();
        _services = services;
        CrashLog.WriteInfo("App ctor done");
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        CrashLog.WriteInfo("CreateWindow enter");
        try
        {
            // v1.2.0.5: без NavigationPage и без DI-страницы — напрямую в окно.
            // (NavigationPage + singleton-page давали чёрный экран на части устройств.)
            var relay = _services.GetService<RelayPhoneService>() ?? new RelayPhoneService();
            var biometric = _services.GetService<IBiometricAuth>() ?? new BiometricAuthService();
            var mainPage = new MainPage(relay, biometric);
            CrashLog.WriteInfo("CreateWindow: MainPage created");
            return new Window(mainPage) { Title = "LockHunter" };
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            // Fallback-страница обязана быть ВИДИМОЙ: явные цвета, без расчёта на implicit-стили.
            var errorPage = new ContentPage
            {
                BackgroundColor = Color.FromArgb("#11161D"),
                Content = new VerticalStackLayout
                {
                    Padding = 24,
                    Spacing = 12,
                    VerticalOptions = LayoutAlignment.Center,
                    Children =
                    {
                        new Label
                        {
                            Text = "LockHunter\n\nНе удалось открыть главный экран:\n\n" + ex,
                            TextColor = Colors.White,
                        },
                        new Label
                        {
                            Text = "Пришлите этот текст или файл lockhunter-crash.txt:\nAndroid/data/com.lockhunter.app/files/",
                            TextColor = Color.FromArgb("#F5B301"),
                        },
                    },
                },
            };
            return new Window(errorPage) { Title = "LockHunter" };
        }
    }
}
