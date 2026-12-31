using System.IO;

namespace LockHunter.Mobile.Platforms.Android;

/// <summary>
/// Краш-лог приложения: пишет исключение во все доступные каталоги —
/// внутренний (FilesDir), внешний app-specific (Android/data/com.lockhunter.app/files/,
/// доступен пользователю через Файлы) и кэш. Используется диагностикой падений.
/// </summary>
public static class CrashLog
{
    public static void Write(Exception ex) => Write(ex.ToString());

    /// <summary>Метки этапов запуска (v1.2.0.5): если снова чёрный экран — по последнему маркеру видно, где застряло.</summary>
    public static void WriteInfo(string stage) => Write($"[stage] {stage}");

    public static void Write(string text)
    {
        try
        {
            var ctx = Microsoft.Maui.ApplicationModel.Platform.AppContext;
            if (ctx == null) return;

            string entry = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{text}\n{new string('-', 60)}\n";
            string?[] dirs =
            {
                ctx.FilesDir?.AbsolutePath,
                ctx.GetExternalFilesDir(null)?.AbsolutePath,
                ctx.CacheDir?.AbsolutePath,
            };

            foreach (string? dir in dirs)
            {
                if (string.IsNullOrEmpty(dir)) continue;
                try { File.AppendAllText(Path.Combine(dir, "lockhunter-crash.txt"), entry); }
                catch { /* хотя бы один каталог должен быть доступен */ }
            }
        }
        catch { /* логгер не должен ронять приложение */ }
    }
}
