using System.Drawing;
using System.Windows.Forms;
using System.Windows.Threading;

namespace ScreenAgent.App.Services;

/// <summary>System tray icon and menu. All callbacks are marshalled onto the WPF UI dispatcher.</summary>
public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly Dispatcher _dispatcher;
    private bool _disposed;

    public TrayIconService(
        Dispatcher dispatcher,
        Action onShow,
        Action onToggleCapture,
        Action onReadAloud,
        Action onKill,
        Action onResetKill,
        Action onExit)
    {
        _dispatcher = dispatcher;

        var menu = new ContextMenuStrip();
        menu.Items.Add("Open ScreenAgent", null, (_, _) => Invoke(onShow));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Start / stop live capture", null, (_, _) => Invoke(onToggleCapture));
        menu.Items.Add("Read screen aloud", null, (_, _) => Invoke(onReadAloud));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Kill switch (Ctrl+Alt+Q)", null, (_, _) => Invoke(onKill));
        menu.Items.Add("Reset kill switch", null, (_, _) => Invoke(onResetKill));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit ScreenAgent", null, (_, _) => Invoke(onExit));

        _icon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "ScreenAgent — desktop AI agent",
            Visible = true,
            ContextMenuStrip = menu
        };
        _icon.DoubleClick += (_, _) => Invoke(onShow);
    }

    public void ShowBalloon(string title, string message)
    {
        if (_disposed) return;
        var text = string.IsNullOrWhiteSpace(message) ? " " : message.Trim();
        if (text.Length > 240) text = text[..240] + "…";
        var caption = string.IsNullOrWhiteSpace(title) ? "ScreenAgent" : title.Trim();
        if (caption.Length > 60) caption = caption[..60] + "…";
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            try { _icon.ShowBalloonTip(4000, caption, text, ToolTipIcon.Info); }
            catch { /* balloon tips are best-effort (Focus Assist can suppress them) */ }
        });
    }

    private void Invoke(Action action) => _dispatcher.BeginInvoke(() =>
    {
        if (!_disposed) action();
    });

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _icon.Visible = false;
            _icon.Dispose();
        }
        catch { }
    }
}
