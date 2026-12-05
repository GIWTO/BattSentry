using Microsoft.UI.Xaml;
using BattSentry.App.Tray;
using BattSentry.App.Views;
using BattSentry.Core;

namespace BattSentry.App;

public partial class App : Application
{
    private MainWindow? _mainWindow;
    private TrayManager? _trayManager;
    private DeviceManager? _deviceManager;
    private DispatcherTimer? _pollTimer;
    private int _refreshing;

    public static App Instance => (App)Current;
    public nint MainWindowHwnd => _mainWindow?.Hwnd ?? 0;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _deviceManager = new DeviceManager();
        _trayManager = new TrayManager();
        _trayManager.SetLowBatteryAlert(_deviceManager.Config.LowBatteryAlert);

        _trayManager.OnTogglePanelRequested += ToggleMainWindow;
        _trayManager.OnRefreshRequested += () => _ = RefreshAsync(forceEnumerate: true);
        _trayManager.OnExitRequested += ExitApp;
        _trayManager.OnDeviceChangeDetected += () => _ = RefreshAsync(forceEnumerate: true);
        _trayManager.OnLowBatteryAlertToggled += SetLowBatteryAlert;

        // 延迟创建主窗口，启动即轻量化常驻托盘
        _ = RefreshAsync(forceEnumerate: true);

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(15, _deviceManager.Config.Interval)) };
        _pollTimer.Tick += (_, _) => _ = RefreshAsync(forceEnumerate: false);
        _pollTimer.Start();
    }

    public async Task RefreshAsync(bool forceEnumerate = true)
    {
        if (_deviceManager == null || Interlocked.Exchange(ref _refreshing, 1) != 0) return;
        try
        {
            var readings = await Task.Run(() => _deviceManager.RefreshAll(forceEnumerate));
            SyncUi(readings);
        }
        finally
        {
            Interlocked.Exchange(ref _refreshing, 0);
        }
    }

    public void SyncUi(Dictionary<string, Core.Models.Reading>? readings = null)
    {
        if (_deviceManager == null) return;
        readings ??= _deviceManager.GetCurrentReadings();
        _trayManager?.UpdateReadings(readings.Values.ToList());
        _mainWindow?.UpdateReadings(readings);
    }

    public void ToggleMainWindow()
    {
        if (_mainWindow == null)
        {
            _mainWindow = new MainWindow(_deviceManager!);
            _mainWindow.UpdateReadings(_deviceManager!.GetCurrentReadings());
            _mainWindow.SyncLowBatteryToggle(_deviceManager.Config.LowBatteryAlert);
        }

        if (_mainWindow.IsPanelVisible) _mainWindow.Hide();
        else _mainWindow.ShowNearTray();
    }

    public void SetLowBatteryAlert(bool enabled)
    {
        if (_deviceManager == null) return;
        _deviceManager.SetLowBatteryAlert(enabled);
        _trayManager?.SetLowBatteryAlert(enabled);
        _mainWindow?.SyncLowBatteryToggle(enabled);
    }

    public void ExitApp()
    {
        _pollTimer?.Stop();
        _trayManager?.Dispose();
        _mainWindow?.Close();
        Current.Exit();
    }
}
