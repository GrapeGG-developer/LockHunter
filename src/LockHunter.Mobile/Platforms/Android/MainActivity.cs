using Android.App;
using Android.Content.PM;
using Android.Views;
using Microsoft.Maui;

namespace LockHunter.Mobile;

[Activity(
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode
        | ConfigChanges.ScreenLayout | ConfigChanges.KeyboardHidden | ConfigChanges.SmallestScreenSize
        | ConfigChanges.Density,
    WindowSoftInputMode = SoftInput.AdjustResize,
    Exported = true)]
public class MainActivity : MauiAppCompatActivity
{
}
