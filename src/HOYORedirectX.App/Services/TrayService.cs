using System.IO;
using HOYORedirectX.App.Views;
using HOYORedirectX.Core;

namespace HOYORedirectX.App.Services;

/// <summary>
/// Optional Windows system tray icon with a themed WPF Fluent popup menu
/// matching the main application's soft-rounded Dark/Light visual style.
/// </summary>
public sealed class TrayService : IDisposable
{
    private System.Windows.Forms.NotifyIcon? _notifyIcon;
    private System.Drawing.Icon? _icon;
    private TrayMenuWindow? _activeMenu;
    private bool _isRedirectEnabled;
    private List<(string Id, string Name, bool Selected)> _games = [];
    private List<(string Id, string Name, bool Selected)> _profiles = [];
    private bool _disposed;

    public event Action? ShowRequested;
    public event Action? LaunchCurrentRequested;
    public event Action? ToggleRedirectRequested;
    public event Action<string>? SelectGameRequested;
    public event Action<string>? SelectProfileRequested;
    public event Action? ExitRequested;

    public void Initialize()
    {
        if (_notifyIcon is not null) return;

        try
        {
            string exePath = Path.Combine(AppContext.BaseDirectory, AppInfo.AppExe);
            _icon = File.Exists(exePath)
                ? System.Drawing.Icon.ExtractAssociatedIcon(exePath)
                : System.Drawing.SystemIcons.Application;
        }
        catch
        {
            _icon = System.Drawing.SystemIcons.Application;
        }

        _notifyIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = _icon,
            Text = AppInfo.ProductName,
            Visible = false
        };
        _notifyIcon.DoubleClick += (_, _) => ShowRequested?.Invoke();
        _notifyIcon.MouseUp += (_, e) =>
        {
            if (e.Button == System.Windows.Forms.MouseButtons.Right)
                ShowFluentMenu(System.Windows.Forms.Control.MousePosition);
        };
    }

    public void UpdateMenu(
        bool isRedirectEnabled,
        IEnumerable<(string Id, string Name, bool Selected)> games,
        IEnumerable<(string Id, string Name, bool Selected)> profiles)
    {
        _isRedirectEnabled = isRedirectEnabled;
        _games = [.. games];
        _profiles = [.. profiles];
    }

    private void ShowFluentMenu(System.Drawing.Point screenPx)
    {
        var app = System.Windows.Application.Current;
        if (app is null || _disposed) return;

        app.Dispatcher.Invoke(() =>
        {
            if (_disposed) return;
            if (_activeMenu is not null)
            {
                try { _activeMenu.Close(); } catch { }
                _activeMenu = null;
            }

            var menu = new TrayMenuWindow(
                screenPx,
                _isRedirectEnabled,
                _games,
                _profiles,
                () => ShowRequested?.Invoke(),
                () => LaunchCurrentRequested?.Invoke(),
                () => ToggleRedirectRequested?.Invoke(),
                id => SelectGameRequested?.Invoke(id),
                id => SelectProfileRequested?.Invoke(id),
                () => ExitRequested?.Invoke());
            menu.Closed += (_, _) =>
            {
                if (ReferenceEquals(_activeMenu, menu))
                    _activeMenu = null;
            };
            _activeMenu = menu;
            menu.Show();
        });
    }

    public void SetVisible(bool visible, string? tooltip = null)
    {
        if (_notifyIcon is null) Initialize();
        if (_notifyIcon is null) return;
        if (!string.IsNullOrWhiteSpace(tooltip))
            _notifyIcon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;
        _notifyIcon.Visible = visible;
    }

    public void UpdateTooltipIfVisible(string tooltip)
    {
        if (_notifyIcon is null || !_notifyIcon.Visible || string.IsNullOrWhiteSpace(tooltip))
            return;
        _notifyIcon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_activeMenu is not null)
        {
            try { _activeMenu.Close(); } catch { }
            _activeMenu = null;
        }
        if (_notifyIcon is not null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _notifyIcon = null;
        }
        _icon?.Dispose();
        _icon = null;
    }
}
