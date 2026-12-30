using Android.App;
using Android.Content;
using Android.OS;

namespace LockHunter.Mobile.Platforms.Android;

/// <summary>
/// Локальное уведомление о challenge (push-lite, v1.2.0.0).
/// Настоящий cloud-push (FCM) требует Firebase-проект владельца — это расширение,
/// а не замена: уведомление приходит, пока процесс приложения жив.
/// </summary>
public static class LocalNotifier
{
    private const string ChannelId = "lockhunter_challenge";

    public static void ShowChallenge()
    {
        var ctx = Microsoft.Maui.ApplicationModel.Platform.AppContext;
        var nm = ctx.GetSystemService(Context.NotificationService) as NotificationManager;
        if (nm == null) return;

        if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
        {
            var channel = new NotificationChannel(
                ChannelId, "LockHunter — разблокировка", NotificationImportance.High);
            channel.Description = "ПК заблокирован и ждёт подтверждения отпечатком";
            nm.CreateNotificationChannel(channel);
        }

        var intent = new Intent(ctx, typeof(MainActivity));
        intent.SetFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop);
        var pi = PendingIntent.GetActivity(ctx, 0, intent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

        var builder = new Notification.Builder(ctx, ChannelId)
            .SetContentTitle("LockHunter")
            .SetContentText("Компьютер заблокирован — подтвердите разблокировку отпечатком пальца")
            .SetSmallIcon(global::Android.Resource.Drawable.IcDialogInfo)
            .SetContentIntent(pi)
            .SetAutoCancel(true);

        nm.Notify(42, builder.Build());
    }
}
