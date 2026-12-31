using System.Drawing;
using System.Windows;
using Forms = System.Windows.Forms;
using Application = System.Windows.Application;

namespace LockHunter.Desktop.Services;

/// <summary>Иконка в трее: открыть окно / выйти. (Ручной блокировки из трея нет — v1.2.0.4:
/// блокировка только по вытаскиванию ключа и только с привязанным телефоном.)</summary>
public sealed class TrayService : IDisposable
{
    private readonly Forms.NotifyIcon _icon;

    public TrayService(Action showWindow, Action exit)
    {
        _icon = new Forms.NotifyIcon
        {
            Icon = LoadAppIcon(),
            Text = "LockHunter",
            Visible = true,
        };

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Открыть LockHunter", null, (_, _) => showWindow());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => exit());
        _icon.ContextMenuStrip = menu;
        _icon.DoubleClick += (_, _) => showWindow();
    }

    public void ShowBalloon(string title, string text)
    {
        try
        {
            _icon.BalloonTipTitle = title;
            _icon.BalloonTipText = text;
            _icon.ShowBalloonTip(6000);
        }
        catch { /* balloon не критичен */ }
    }

    public void SetStatus(bool keyPresent, bool locked)
    {
        string text = locked ? "LockHunter: ЗАБЛОКОВАНО"
            : keyPresent ? "LockHunter: ключ на месте"
            : "LockHunter: нет ключа";
        // NotifyIcon.Text ограничен 63 символами.
        _icon.Text = text.Length > 63 ? text[..63] : text;
    }

    private static Icon LoadAppIcon()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/Assets/app.ico");
            var streamInfo = Application.GetResourceStream(uri);
            if (streamInfo != null)
            {
                using var s = streamInfo.Stream;
                return new Icon(s);
            }
        }
        catch { /* fallback ниже */ }
        return SystemIcons.Application;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
