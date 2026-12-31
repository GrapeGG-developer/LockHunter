using System.IO;

namespace LockHunter.Desktop.Services;

/// <summary>
/// Каталог медиафайлов рядом с программой (v1.2.0.4+): папка Assets создаётся
/// автоматически при старте (рядом с LockHunter.exe; дополнительно читается
/// Assets на уровень выше — рядом с папкой Desktop из архива). Любые картинки
/// и звуки из неё подхватываются редактором тем и заставкой без ручного
/// указания полных путей: в теме хранится только имя файла.
/// </summary>
public static class AssetsCatalog
{
    public static string ExeDir =>
        Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;

    public static string PrimaryDir => Path.Combine(ExeDir, "Assets");

    private static string? ParentDir =>
        Directory.GetParent(ExeDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))?.FullName;

    public static IReadOnlyList<string> Roots
    {
        get
        {
            var list = new List<string> { PrimaryDir };
            string? parent = ParentDir;
            if (!string.IsNullOrEmpty(parent))
            {
                string parentAssets = Path.Combine(parent, "Assets");
                if (!string.Equals(parentAssets, PrimaryDir, StringComparison.OrdinalIgnoreCase))
                    list.Add(parentAssets);
            }
            return list;
        }
    }

    public static void EnsureCreated()
    {
        try
        {
            // Раскладка из архива релиза: Assets лежит рядом с папкой Desktop (на уровень выше exe).
            // Если такая папка уже есть — вторую (внутри Desktop) не плодим.
            string? parent = ParentDir;
            bool parentAssetsExists = !string.IsNullOrEmpty(parent) &&
                Directory.Exists(Path.Combine(parent, "Assets"));
            if (!parentAssetsExists)
                Directory.CreateDirectory(PrimaryDir);
        }
        catch { /* без прав просто работаем без папки */ }
    }

    private static readonly string[] ImageExts = { ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".gif" };
    private static readonly string[] SoundExts = { ".mp3", ".wav", ".ogg", ".m4a" };

    public static IReadOnlyList<string> ImageFiles => Scan(ImageExts);
    public static IReadOnlyList<string> SoundFiles => Scan(SoundExts);

    private static IReadOnlyList<string> Scan(string[] exts)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (string root in Roots)
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                foreach (string file in Directory.GetFiles(root).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    string name = Path.GetFileName(file);
                    if (exts.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase) && seen.Add(name))
                        result.Add(file);
                }
            }
            catch { /* каталог мог исчезнуть посреди сканирования */ }
        }
        return result;
    }

    /// <summary>
    /// Найти файл по значению из темы: абсолютный путь как есть; иначе имя
    /// файла в папках Assets (рядом с exe, затем на уровень выше); иначе — как есть.
    /// </summary>
    public static string? Resolve(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return null;
        if (Path.IsPathRooted(stored) && File.Exists(stored)) return stored;

        string name = Path.GetFileName(stored);
        foreach (string root in Roots)
        {
            string candidate = Path.Combine(root, name);
            if (File.Exists(candidate)) return candidate;
        }

        return File.Exists(stored) ? stored : null;
    }
}
