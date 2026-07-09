using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using MyFreeBikeControlApp.Config;
using MyFreeBikeControlApp.Core;
using MyFreeBikeControlApp.Tray;
using MyFreeBikeControlApp.Views;
// Disambiguate from the System.Windows.Forms equivalents (pulled in by UseWindowsForms).
using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;

namespace MyFreeBikeControlApp;

/// <summary>
/// Application entry point. Starts hidden in the system tray (US-301), installs
/// global crash handling that logs to <c>%AppData%/MyFreeBikeControlApp/crash.log</c>
/// (US-304), and keeps running after recoverable failures.
/// </summary>
public partial class App : Application
{
    private ConfigService _configService = null!;
    private BridgeEngine _engine = null!;
    private TrayIconManager _tray = null!;
    private ConfigWindow? _configWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // ---- Global crash handling (US-304) ----
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        _configService = new ConfigService();

        // ---- Load configuration, tolerating a corrupted file (US-204) ----
        ConfigLoadResult load;
        try
        {
            load = _configService.Load();
        }
        catch (Exception ex)
        {
            LogCrash("Config load", ex);
            load = new ConfigLoadResult(AppConfig.CreateDefault(), true,
                "Settings could not be loaded; using defaults.");
        }

        _engine = new BridgeEngine(_configService, load.Config);
        _engine.StatusMessage += ShowStatus;
        _engine.Initialize(); // start the input poller

        _tray = new TrayIconManager(_engine, ShowConfigWindow, ExitApp);

        if (load.WasCorrupted && load.Warning is not null)
            ShowStatus(load.Warning);

        if (_engine.Config.AutoStart)
        {
            var result = _engine.StartBroadcast();
            if (!result.Success && result.Error is not null)
                ShowStatus(result.Error);
        }
    }

    // ------------------------------------------------------------- Windowing

    private void ShowConfigWindow()
    {
        if (_configWindow is null)
        {
            _configWindow = new ConfigWindow(_engine);
            _configWindow.Closing += (_, args) =>
            {
                // Closing hides the window back to the tray instead of exiting (US-301).
                if (!_shuttingDown)
                {
                    args.Cancel = true;
                    _configWindow!.Hide();
                }
            };
        }

        _configWindow.Show();
        _configWindow.WindowState = WindowState.Normal;
        _configWindow.Activate();
    }

    private void ShowStatus(string message)
    {
        // Route status to the config window if it's open; otherwise surface a balloon tip.
        if (_configWindow is { IsVisible: true })
            _configWindow.Dispatcher.Invoke(() => _configWindow.SetStatus(message));
        else
            _tray?.ShowBalloon("OpenBikeControl Bridge", message);
    }

    private bool _shuttingDown;

    private void ExitApp()
    {
        _shuttingDown = true;
        try { _engine.Dispose(); } catch { }
        try { _tray.Dispose(); } catch { }
        Shutdown();
    }

    // ------------------------------------------------------------- Crash handlers

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogCrash("UI thread", e.Exception);
        MessageBox.Show(
            $"An unexpected error occurred but the bridge is still running in the tray.\n\n" +
            $"{e.Exception.Message}\n\nDetails were written to:\n{_configService.CrashLogPath}",
            "OpenBikeControl Bridge", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true; // keep running whenever it's safe to
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex) LogCrash("AppDomain", ex);
    }

    private void OnUnobservedTaskException(object? sender, System.Threading.Tasks.UnobservedTaskExceptionEventArgs e)
    {
        LogCrash("Background task", e.Exception);
        e.SetObserved();
    }

    private void LogCrash(string context, Exception ex)
    {
        try
        {
            Directory.CreateDirectory(_configService.ConfigDirectory);
            var sb = new StringBuilder();
            sb.AppendLine($"===== {DateTime.Now:yyyy-MM-dd HH:mm:ss} [{context}] =====");
            sb.AppendLine(ex.ToString());
            sb.AppendLine();
            File.AppendAllText(_configService.CrashLogPath, sb.ToString());
        }
        catch { /* logging must never itself throw */ }
    }
}
