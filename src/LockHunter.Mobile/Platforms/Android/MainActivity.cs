using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using LockHunter.Mobile.Platforms.Android;
using Microsoft.Maui;

namespace LockHunter.Mobile;

[Activity(
    // v1210: без Maui.SplashTheme — на части устройств (Xiaomi/HyperOS, Android 16) системный
    // splash приводил к вечному чёрному первому кадру. Обычная тема MAUI стартует сразу в контент.
    // v1216: MainLauncher убран — первым экраном теперь нативный LauncherActivity (без MAUI),
    // который мгновенно рисуется и передаёт работу сюда.
    Theme = "@style/Maui.MainTheme",
    MainLauncher = false,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode
        | ConfigChanges.ScreenLayout | ConfigChanges.KeyboardHidden | ConfigChanges.SmallestScreenSize
        | ConfigChanges.Density,
    WindowSoftInputMode = SoftInput.AdjustResize,
    Exported = true)]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        // Самые ранние маркеры: доказывают, что managed-код вообще запустился,
        // и разделяют падение «до MAUI» и «внутри MAUI» (v1210).
        CrashLog.NativeWrite("MainActivity.OnCreate enter (before base.OnCreate)");
        CrashLog.RegisterGlobalHandlers();
        base.OnCreate(savedInstanceState);
        CrashLog.NativeWrite("MainActivity.OnCreate done (MAUI initialized)");
    }
}
