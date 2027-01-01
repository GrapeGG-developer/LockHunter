using Android.App;
using Android.Content;
using Android.OS;
using Android.Views;
using Android.Widget;
using LockHunter.Mobile.Platforms.Android;

namespace LockHunter.Mobile;

/// <summary>
/// Нативный экран запуска (v1216): обычный Android Activity без MAUI.
/// На части устройств (Xiaomi/HyperOS, Android 16) окно MAUI до первого кадра
/// показывало «вечный» чёрный экран (чёрный windowBackground + системный splash),
/// и приложение выглядело зависшим. Этот экран рисуется мгновенно — managed-код
/// здесь минимальный, инициализация MAUI не требуется, — показывает бренд,
/// индикатор загрузки и последнюю строку диагностики краш-лога, затем передаёт
/// работу MainActivity. Если MAUI всё же упадёт на старте, пользователь видит
/// хотя бы этот экран и строку диагностики, а не пустоту.
/// </summary>
[Activity(Label = "LockHunter", Theme = "@style/LockHunterTheme", MainLauncher = true, Exported = true, NoHistory = true)]
public class LauncherActivity : Activity
{
    private bool _gone;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        try { CrashLog.NativeWrite("LauncherActivity shown (native, before MAUI)"); } catch { }

        var root = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.SetBackgroundColor(Android.Graphics.Color.ParseColor("#0B0E12"));
        root.SetPadding(56, 56, 56, 56);
        root.SetGravity(GravityFlags.Center);

        var title = new TextView(this)
        {
            Text = "LockHunter",
            TextSize = 36,
            Gravity = GravityFlags.Center,
        };
        title.SetTextColor(Android.Graphics.Color.ParseColor("#F5B301"));
        title.Typeface = Android.Graphics.Typeface.DefaultBold;

        var sub = new TextView(this)
        {
            Text = "Аварийная разблокировка ПК",
            TextSize = 16,
            Gravity = GravityFlags.Center,
        };
        sub.SetTextColor(Android.Graphics.Color.ParseColor("#8B98A5"));
        var subParams = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        subParams.TopMargin = 10;
        sub.LayoutParameters = subParams;

        var progress = new Android.Widget.ProgressBar(this);
        var progressParams = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
        progressParams.TopMargin = 36;
        progressParams.Gravity = GravityFlags.CenterHorizontal;
        progress.LayoutParameters = progressParams;

        var status = new TextView(this)
        {
            TextSize = 12,
            Gravity = GravityFlags.Center,
        };
        status.SetTextColor(Android.Graphics.Color.ParseColor("#8B98A5"));
        status.Text = LastCrashLine() ?? "Загрузка…";
        var statusParams = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        statusParams.TopMargin = 28;
        status.LayoutParameters = statusParams;

        root.AddView(title);
        root.AddView(sub);
        root.AddView(progress);
        root.AddView(status);
        SetContentView(root);

        var handler = new Handler(Looper.MainLooper);
        handler.PostDelayed(new Java.Lang.Runnable(GoMain), 900);
    }

    private void GoMain()
    {
        if (_gone || IsFinishing || IsDestroyed) return;
        _gone = true;
        try { StartActivity(new Intent(this, typeof(MainActivity))); } catch { }
        Finish();
    }

    protected override void OnDestroy()
    {
        _gone = true;
        base.OnDestroy();
    }

    private static string? LastCrashLine()
    {
        try
        {
            string? tail = CrashLog.ReadTail(400);
            if (string.IsNullOrWhiteSpace(tail)) return null;
            string[] lines = tail.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (lines.Length == 0) return null;
            string last = lines[^1].Trim();
            return last.Length > 120 ? "Диагностика: " + last[^120..] : last;
        }
        catch { return null; }
    }
}
