using Android.Content;
using Android.OS;
using Android.Provider;
using AndroidX.Core.Content;

namespace LockHunter.Mobile.Platforms.Android;

/// <summary>
/// Установка скачанного APK поверх текущего приложения: открытие системного
/// установщика через FileProvider (без него Android запрещает file:// URI),
/// проверка разрешения на установку из неизвестных источников (Android 8+).
/// </summary>
public static class UpdateInstaller
{
    public static string CacheApkPath(string version) =>
        Path.Combine(global::Android.App.Application.Context.CacheDir!.AbsolutePath, $"update-{version}.apk");

    /// <summary>Разрешено ли приложению просить установку пакетов (Android 8+).</summary>
    public static bool CanInstallPackages()
    {
        try
        {
            var ctx = global::Android.App.Application.Context;
            return Build.VERSION.SdkInt < BuildVersionCodes.O ||
                   ctx.PackageManager?.CanRequestPackageInstalls() == true;
        }
        catch { return false; }
    }

    /// <summary>Открыть системную настройку «Установка из неизвестных источников» для приложения.</summary>
    public static void OpenInstallPermissionSettings()
    {
        try
        {
            var ctx = global::Android.App.Application.Context;
            var intent = new Intent(Settings.ActionManageUnknownAppSources);
            intent.SetData(global::Android.Net.Uri.Parse("package:" + ctx.PackageName));
            intent.AddFlags(ActivityFlags.NewTask);
            ctx.StartActivity(intent);
        }
        catch { /* настройки недоступны — пользователь разрешит вручную */ }
    }

    /// <summary>Открыть системный установщик для скачанного APK.</summary>
    public static void OpenApk(string apkPath)
    {
        var ctx = global::Android.App.Application.Context;
        var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(ctx, ctx.PackageName + ".fileprovider", new Java.IO.File(apkPath));
        var intent = new Intent(Intent.ActionView);
        intent.SetDataAndType(uri, "application/vnd.android.package-archive");
        intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask);
        ctx.StartActivity(intent);
    }
}
