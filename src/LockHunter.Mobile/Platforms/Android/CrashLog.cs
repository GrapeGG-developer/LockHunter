using System.IO;

namespace LockHunter.Mobile.Platforms.Android;

/// <summary>
/// Краш-лог приложения (v1210 — усилен): пишет исключение во все доступные каталоги —
/// внутренний (FilesDir), внешний app-specific (Android/data/com.lockhunter.app/files/,
/// доступен пользователю через Файлы и Shizuku) и кэш. Раньше запись тихо не происходила,
/// если Platform.AppContext оказывался null на раннем старте, — теперь есть фолбэки через
/// Application.Context и прямой путь в внешнее хранилище. Маркеры этапов показывают,
/// на какой именно фазе стартует/умирает приложение.
/// </summary>
public static class CrashLog
{
    private static bool _handlersRegistered;

    public static void Write(Exception ex) => Write(ex.ToString());

    /// <summary>Метки этапов запуска: если снова чёрный экран — по последнему маркеру видно, где застряло.</summary>
    public static void WriteInfo(string stage) => Write($"[stage] {stage}");

    /// <summary>Самая ранняя запись (до MAUI-инициализации): только Application.Context и прямой IO.</summary>
    public static void NativeWrite(string text)
    {
        try
        {
            string? dir = null;
            try { dir = global::Android.App.Application.Context?.FilesDir?.AbsolutePath; } catch { }
            if (string.IsNullOrEmpty(dir))
            {
                try
                {
                    string? ext = global::Android.OS.Environment.GetExternalStorageDirectory()?.AbsolutePath;
                    if (!string.IsNullOrEmpty(ext))
                        dir = Path.Combine(ext, "Android", "data", "com.lockhunter.app", "files");
                }
                catch { }
            }
            if (string.IsNullOrEmpty(dir)) return;
            File.AppendAllText(Path.Combine(dir, "lockhunter-crash.txt"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\n[stage] {text}\n{new string('-', 60)}\n");
        }
        catch { /* логгер не должен ронять приложение */ }
    }

    /// <summary>Глобальный обработчик необработанных исключений рантайма Android (пишем ДО падения процесса).</summary>
    public static void RegisterGlobalHandlers()
    {
        if (_handlersRegistered) return;
        _handlersRegistered = true;
        try
        {
            global::Android.Runtime.AndroidEnvironment.UnhandledExceptionRaiser += (_, e) =>
            {
                try { Write(e.Exception); } catch { }
            };
        }
        catch { /* на части сборок событие может отсутствовать — остальные хендлеры в MauiProgram остаются */ }
    }

    public static void Write(string text)
    {
        string entry = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{text}\n{new string('-', 60)}\n";
        foreach (string? dir in CandidateDirs())
        {
            if (string.IsNullOrEmpty(dir)) continue;
            try { File.AppendAllText(Path.Combine(dir, "lockhunter-crash.txt"), entry); }
            catch { /* хотя бы один каталог должен быть доступен */ }
        }
    }

    /// <summary>Хвост лога для экрана диагностики и автоотчёта (null — файл нигде не найден).</summary>
    public static string? ReadTail(int maxChars = 1500)
    {
        foreach (string? dir in CandidateDirs())
        {
            if (string.IsNullOrEmpty(dir)) continue;
            try
            {
                string path = Path.Combine(dir, "lockhunter-crash.txt");
                if (!File.Exists(path)) continue;
                string all = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(all)) continue;
                return all.Length <= maxChars ? all : "…" + all[^maxChars..];
            }
            catch { }
        }
        return null;
    }

    private static string?[] CandidateDirs()
    {
        var dirs = new List<string?>();
        try
        {
            var ctx = Microsoft.Maui.ApplicationModel.Platform.AppContext;
            if (ctx != null)
            {
                dirs.Add(ctx.FilesDir?.AbsolutePath);
                try { dirs.Add(ctx.GetExternalFilesDir(null)?.AbsolutePath); } catch { }
                dirs.Add(ctx.CacheDir?.AbsolutePath);
            }
        }
        catch { }
        try
        {
            var ctx = global::Android.App.Application.Context;
            if (ctx != null)
            {
                dirs.Add(ctx.FilesDir?.AbsolutePath);
                try { dirs.Add(ctx.GetExternalFilesDir(null)?.AbsolutePath); } catch { }
            }
        }
        catch { }
        try
        {
            string? ext = global::Android.OS.Environment.GetExternalStorageDirectory()?.AbsolutePath;
            if (!string.IsNullOrEmpty(ext))
                dirs.Add(Path.Combine(ext, "Android", "data", "com.lockhunter.app", "files"));
        }
        catch { }
        return dirs.ToArray();
    }
}
