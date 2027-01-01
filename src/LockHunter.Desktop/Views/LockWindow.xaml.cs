using System.ComponentModel;
using System.Windows;
using LockHunter.Core.Themes;

namespace LockHunter.Desktop.Views;

/// <summary>
/// Полноэкранный оверлей реальной блокировки (v1.2.0.4+): разблокировка ТОЛЬКО
/// прошитой флешкой или подтверждением кнопкой с телефона. PIN удалён полностью,
/// тестового/превью-режима у окна больше нет (предпросмотр — в редакторе тем).
/// Вся отрисовка — в <see cref="LockScreenView"/>.
/// </summary>
public partial class LockWindow : Window
{
    private bool _allowClose;

    public LockWindow(LockTheme theme)
    {
        InitializeComponent();
        ScreenView.ApplyTheme(theme);

        // Реальная блокировка: глушим ввод и не даём увести фокус/закрыть окно.
        PreviewKeyDown += (_, e) => e.Handled = true;
        PreviewMouseDown += (_, e) => e.Handled = true;
        PreviewMouseWheel += (_, e) => e.Handled = true;
        Deactivated += (_, _) =>
        {
            if (!_allowClose) { Topmost = true; Activate(); }
        };
    }

    public void SetKeyStatus(string text, bool ok) =>
        ScreenView.SetKeyStatus(text, ok);

    public void UnlockAndClose()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        try
        {
            if (!_allowClose)
            {
                e.Cancel = true;
                return;
            }
            base.OnClosing(e);
        }
        catch
        {
            // Ошибка закрытия не должна ни ронять приложение, ни пропускать блокировку.
            if (!_allowClose) e.Cancel = true;
        }
    }
}
