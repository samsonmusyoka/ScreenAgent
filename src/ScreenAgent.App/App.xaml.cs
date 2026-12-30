using System.Windows;
using System.Windows.Threading;
using ScreenAgent.App.Services;
using ScreenAgent.App.ViewModels;
using ScreenAgent.Core.Services;

namespace ScreenAgent.App;

public partial class App : Application
{
    private AgentRuntime? _runtime;
    private MainViewModel? _vm;
    private MainWindow? _window;
    private TrayIconService? _tray;
    private GlobalHotkeyService? _hotkeys;
    private bool _showingError;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        try
        {
            var interaction = new WpfUserInteraction(Dispatcher, () => _window);
            _runtime = new AgentRuntime(interaction);

            _window = new MainWindow();
            MainWindow = _window;
            _vm = new MainViewModel(_runtime, Dispatcher);
            _window.DataContext = _vm;

            _runtime.Executor.NotificationRequested += OnNotificationRequested;
            _vm.HotkeysReloadRequested += ReloadHotkeys;
            _window.SourceInitialized += OnWindowSourceInitialized;

            _tray = new TrayIconService(
                Dispatcher,
                onShow: ShowMainWindow,
                onToggleCapture: () => ExecuteCommand(_vm?.ToggleCaptureCommand),
                onReadAloud: () => { if (_vm is not null) _ = _vm.ReadScreenAloudAsync(); },
                onKill: () => _vm?.ActivateKillSwitch(),
                onResetKill: () => _vm?.ResetKillSwitch(),
                onExit: ExitApplication);

            _window.Show();
            _runtime.Scheduler.Start();
            await _vm.InitializeAsync();
        }
        catch (Exception ex)
        {
            try { _runtime?.Log.Error("Startup failed: " + ex.Message, "startup"); } catch { }
            MessageBox.Show("ScreenAgent could not start:\n\n" + ex.Message, "ScreenAgent", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void OnWindowSourceInitialized(object? sender, EventArgs e)
    {
        if (_window is null || _runtime is null) return;
        try
        {
            _hotkeys = new GlobalHotkeyService(_window, _runtime.Log);
            _hotkeys.KillPressed += () => _vm?.ActivateKillSwitch();
            _hotkeys.VoicePressed += () => ExecuteCommand(_vm?.MicCommand);
            _hotkeys.ReadAloudPressed += () => { if (_vm is not null) _ = _vm.ReadScreenAloudAsync(); };
            ReloadHotkeys();
        }
        catch (Exception ex)
        {
            _runtime.Log.Warn("Global hotkeys unavailable: " + ex.Message, "hotkey");
        }
    }

    private void ReloadHotkeys()
    {
        if (_hotkeys is null || _runtime is null) return;
        var hotkeys = _runtime.Settings.Current.Hotkeys;
        _hotkeys.RegisterConfiguredHotkeys(hotkeys.VoiceHotkey, hotkeys.ReadAloudHotkey);
    }

    private static void ExecuteCommand(System.Windows.Input.ICommand? command)
    {
        if (command is not null && command.CanExecute(null)) command.Execute(null);
    }

    private void ShowMainWindow()
    {
        if (_window is null) return;
        if (!_window.IsVisible) _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        _window.Topmost = true;
        _window.Topmost = false;
        _window.Focus();
    }

    private void ExitApplication()
    {
        if (_window is not null) _window.Close();
        else Shutdown();
    }

    private void OnNotificationRequested(string title, string text) => _tray?.ShowBalloon(title, text);

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try { _runtime?.Log.Error("Unhandled UI exception: " + e.Exception.Message, "app"); } catch { }
        e.Handled = true;
        if (_showingError) return;
        _showingError = true;
        try
        {
            MessageBox.Show("ScreenAgent hit an unexpected error:\n\n" + e.Exception.Message,
                "ScreenAgent", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch { }
        finally
        {
            _showingError = false;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        DispatcherUnhandledException -= OnDispatcherUnhandledException;

        try { _hotkeys?.Dispose(); } catch { }
        _hotkeys = null;

        try { _tray?.Dispose(); } catch { }
        _tray = null;

        if (_vm is not null)
        {
            _vm.HotkeysReloadRequested -= ReloadHotkeys;
            try { _vm.Dispose(); } catch { }
            _vm = null;
        }

        if (_runtime is not null)
        {
            _runtime.Executor.NotificationRequested -= OnNotificationRequested;
            try { _runtime.Dispose(); } catch { }
            _runtime = null;
        }

        base.OnExit(e);
    }
}
