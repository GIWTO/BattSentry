using System.Runtime.InteropServices;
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

    public static App Instance => (App)Current;
    public DeviceManager DeviceManager => _deviceManager!;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _deviceManager = new DeviceManager();
        _trayManager = new TrayManager();
        _trayManager.SetLowBatteryAlert(_deviceManager.Config.LowBatteryAlert);

        _trayManager.OnTogglePanelRequested += ToggleMainWindow;
        _trayManager.OnRefreshRequested += () => _ = RefreshAsync();
        _trayManager.OnExitRequested += ExitApp;
        _trayManager.OnDeviceChangeDetected += () => _ = RefreshAsync();
        _trayManager.OnLowBatteryAlertToggled += SetLowBatteryAlert;

        // 核心优化 1：启动时绝不预先创建 MainWindow，完全按需延迟加载，节约 50MB+ 初始视觉树内存！
        _mainWindow = null;

        // 初始化读取一次
        _ = Task.Run(async () =>
        {
            await RefreshAsync();
            // 核心优化 2：初始化后立即修剪物理工作集内存
            TrimWorkingSet();
        });

        // 启动后台定时轮询
        int intervalSec = Math.Max(15, _deviceManager.Config.Interval);
        _pollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(intervalSec)
        };
        _pollTimer.Tick += async (s, e) =>
        {
            await RefreshAsync();
            // 面板隐藏时，自动保持低物理内存占用
            if (_mainWindow == null || !_mainWindow.IsPanelVisible)
            {
                TrimWorkingSet();
            }
        };
        _pollTimer.Start();
    }

    public async Task RefreshAsync()
    {
        if (_deviceManager == null) return;

        var readings = await Task.Run(() => _deviceManager.RefreshAll());

        // 多外设独立托盘图标系统：向 TrayManager 传递全部外设数据
        _trayManager?.UpdateReadings(readings.Values.ToList());

        // 如果主窗口已创建且正在显示，同步更新界面
        if (_mainWindow != null)
        {
            _mainWindow.UpdateReadings(readings);
        }
    }

    public void ToggleMainWindow()
    {
        // 按需延迟初始化窗口
        if (_mainWindow == null)
        {
            _mainWindow = new MainWindow(_deviceManager!);
            _mainWindow.UpdateReadings(_deviceManager!.GetCurrentReadings());
            _mainWindow.SyncLowBatteryToggle(_deviceManager.Config.LowBatteryAlert);
        }

        if (_mainWindow.IsPanelVisible)
        {
            _mainWindow.Hide();
            // 隐藏后立即主动垃圾回收并归还物理工作集内存
            TrimWorkingSet();
        }
        else
        {
            _mainWindow.ShowNearTray();
        }
    }

    /// <summary>低电量闪烁提醒开关：写入配置并同步托盘 / 面板 UI。</summary>
    public void SetLowBatteryAlert(bool enabled)
    {
        if (_deviceManager == null)
        {
            return;
        }

        _deviceManager.SetLowBatteryAlert(enabled);
        _trayManager?.SetLowBatteryAlert(enabled);
        _mainWindow?.SyncLowBatteryToggle(enabled);

        // 立即重绘一次，让提示语与图标状态马上跟上
        _ = RefreshAsync();
    }

    public static void TrimWorkingSet()
    {
        try
        {
            // 深度回收托管堆
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);

            // 核心神技：调用 Windows 内核 API，立即修剪当前进程物理工作集 (Working Set)
            EmptyWorkingSet(GetCurrentProcess());
        }
        catch { }
    }

    public void ExitApp()
    {
        _pollTimer?.Stop();
        _trayManager?.Dispose();
        _mainWindow?.Close();
        Current.Exit();
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EmptyWorkingSet(nint hProcess);
}
