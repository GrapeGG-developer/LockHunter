using Microsoft.Win32;

namespace LockHunter.Desktop.Services;

/// <summary>Автозапуск через HKCU\...\Run (запуск с ключом --tray, окно скрыто).</summary>
public static class AutoStartService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "LockHunter";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) != null;
    }

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
            ?? throw new InvalidOperationException("Не удалось открыть ключ автозапуска");
        if (enabled)
        {
            string exe = Environment.ProcessPath
                ?? throw new InvalidOperationException("Не удалось определить путь к exe");
            key.SetValue(ValueName, $"\"{exe}\" --tray");
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
