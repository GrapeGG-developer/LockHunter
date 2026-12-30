using LockHunter.Mobile.Platforms.Android;
using Microsoft.Extensions.DependencyInjection;

namespace LockHunter.Mobile;

public partial class App : Application
{
    private readonly IServiceProvider _services;

    public App(IServiceProvider services)
    {
        InitializeComponent();
        _services = services;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        try
        {
            var mainPage = _services.GetRequiredService<MainPage>();
            return new Window(new NavigationPage(mainPage)) { Title = "LockHunter" };
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            var errorPage = new ContentPage
            {
                Content = new Label
                {
                    Text = $"Ошибка запуска LockHunter:\n\n{ex.GetType().Name}: {ex.Message}\n\nПодробности записаны в lockhunter-crash.txt в папке приложения (Android/data/com.lockhunter.app/files/).",
                    Margin = 24,
                    LineBreakMode = TextBreakMode.WordWrap,
                    VerticalTextAlignment = TextAlignment.Center,
                },
            };
            return new Window(errorPage) { Title = "LockHunter" };
        }
    }
}
