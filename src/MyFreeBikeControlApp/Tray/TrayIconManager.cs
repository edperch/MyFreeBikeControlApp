using System.Windows;
using MyFreeBikeControlApp.Core;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
// Disambiguate from System.Windows.Forms.Application.
using Application = System.Windows.Application;

namespace MyFreeBikeControlApp.Tray;

/// <summary>
/// Owns the system-tray <see cref="Forms.NotifyIcon"/> (US-301..303). Provides the
/// Configure / Start-Stop Broadcast / Exit context menu, swaps between the gray
/// (idle) and green (active) icons as broadcast state changes, and opens the
/// config window on double-click.
/// </summary>
public sealed class TrayIconManager : IDisposable
{
    private readonly BridgeEngine _engine;
    private readonly Action _openConfig;
    private readonly Action _exit;

    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ToolStripMenuItem _broadcastItem;

    private readonly Drawing.Icon _idleIcon;
    private readonly Drawing.Icon _activeIcon;

    public TrayIconManager(BridgeEngine engine, Action openConfig, Action exit)
    {
        _engine = engine;
        _openConfig = openConfig;
        _exit = exit;

        _idleIcon = LoadIcon("Assets/tray-idle.ico");
        _activeIcon = LoadIcon("Assets/tray-active.ico");

        var menu = new Forms.ContextMenuStrip();

        var configureItem = new Forms.ToolStripMenuItem("Configure…");
        configureItem.Click += (_, _) => _openConfig();

        _broadcastItem = new Forms.ToolStripMenuItem("Start Broadcast");
        _broadcastItem.Click += (_, _) => ToggleBroadcast();

        var exitItem = new Forms.ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => _exit();

        menu.Items.Add(configureItem);
        menu.Items.Add(_broadcastItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _idleIcon,
            Visible = true,
            Text = "OpenBikeControl Bridge — stopped",
            ContextMenuStrip = menu,
        };
        _notifyIcon.DoubleClick += (_, _) => _openConfig();

        _engine.BroadcastStateChanged += OnBroadcastStateChanged;
        _engine.ClientCountChanged += OnClientCountChanged;

        UpdateState(_engine.IsBroadcasting);
    }

    private void ToggleBroadcast()
    {
        if (_engine.IsBroadcasting)
        {
            _engine.StopBroadcast();
        }
        else
        {
            var result = _engine.StartBroadcast();
            if (!result.Success && result.Error is not null)
                ShowBalloon("Could not start broadcasting", result.Error);
        }
    }

    private void OnBroadcastStateChanged(bool running)
    {
        // Marshal to the UI thread — the event may arrive from a worker thread.
        Application.Current?.Dispatcher.Invoke(() => UpdateState(running));
    }

    private void UpdateState(bool running)
    {
        _notifyIcon.Icon = running ? _activeIcon : _idleIcon;
        _broadcastItem.Text = running ? "Stop Broadcast" : "Start Broadcast";
        _broadcastItem.Checked = running; // shows a checkmark while active (US-302)
        UpdateTooltip();
    }

    private void OnClientCountChanged(int count)
    {
        _clientCount = count;
        Application.Current?.Dispatcher.Invoke(UpdateTooltip);
    }

    private int _clientCount;

    private void UpdateTooltip()
    {
        string state;
        if (_engine.IsBroadcasting)
        {
            string pad = _engine.Poller.IsConnected ? "controller connected" : "no controller";
            string apps = _clientCount == 1 ? "1 app" : $"{_clientCount} apps";
            state = $"broadcasting, {pad}, {apps}";
        }
        else
        {
            state = "stopped";
        }

        // NotifyIcon.Text is capped at 63 chars.
        string text = $"OpenBikeControl Bridge — {state}";
        _notifyIcon.Text = text.Length > 63 ? text[..63] : text;
    }

    /// <summary>Shows a tray balloon notification.</summary>
    public void ShowBalloon(string title, string message)
    {
        Application.Current?.Dispatcher.Invoke(() =>
        {
            _notifyIcon.BalloonTipTitle = title;
            _notifyIcon.BalloonTipText = message;
            _notifyIcon.ShowBalloonTip(4000);
        });
    }

    private static Drawing.Icon LoadIcon(string relativePath)
    {
        var uri = new Uri($"pack://application:,,,/{relativePath}", UriKind.Absolute);
        var info = Application.GetResourceStream(uri)
            ?? throw new InvalidOperationException($"Icon resource not found: {relativePath}");
        using var stream = info.Stream;
        return new Drawing.Icon(stream);
    }

    public void Dispose()
    {
        _engine.BroadcastStateChanged -= OnBroadcastStateChanged;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _idleIcon.Dispose();
        _activeIcon.Dispose();
    }
}
