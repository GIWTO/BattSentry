using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using BattSentry.Core;
using BattSentry.Core.Models;
using System.Runtime.InteropServices;

namespace BattSentry.App.Views;

public partial class MainWindow : Window
{
    private readonly DeviceManager _deviceManager;
    private AppWindow? _appWindow;
    private readonly nint _hwnd;
    private bool _syncingToggle;

    public bool IsPanelVisible { get; private set; }

    public MainWindow(DeviceManager deviceManager)
    {
        InitializeComponent();
        _deviceManager = deviceManager;
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);

        // 初始化低电量提醒开关（避免触发 Toggled 回写）
        _syncingToggle = true;
        LowBatteryToggle.IsOn = deviceManager.Config.LowBatteryAlert;
        _syncingToggle = false;

        SetupMicaBackdrop();
        SetupWindowStyle();
    }

    private void SetupMicaBackdrop()
    {
        if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
        }
    }

    private void SetupWindowStyle()
    {
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        if (_appWindow != null)
        {
            // 关键修复：基于窗口真实 DPI 动态乘算物理像素，绝不再被 125%/150%/200% 高分屏挤压！
            uint dpi = GetDpiForWindow(_hwnd);
            float scale = (dpi > 0 ? dpi : 96) / 96.0f;

            int width = (int)Math.Round(430 * scale);
            int height = (int)Math.Round(580 * scale);

            _appWindow.Resize(new SizeInt32(width, height));

            // 设置为无边框无最大化工具窗口风格
            if (_appWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.IsResizable = false;
                presenter.IsMaximizable = false;
                presenter.IsMinimizable = false;
                presenter.SetBorderAndTitleBar(true, false);
            }
        }
    }

    public void ShowNearTray()
    {
        // 定位在屏幕右下角（任务栏托盘附近）
        uint dpi = GetDpiForWindow(_hwnd);
        float scale = (dpi > 0 ? dpi : 96) / 96.0f;

        int winWidth = (int)Math.Round(430 * scale);
        int winHeight = (int)Math.Round(580 * scale);

        int screenWidth = GetSystemMetrics(0);
        int screenHeight = GetSystemMetrics(1);

        int posX = Math.Max(0, screenWidth - winWidth - (int)(16 * scale));
        int posY = Math.Max(0, screenHeight - winHeight - (int)(54 * scale));

        _appWindow?.Move(new PointInt32(posX, posY));
        Activate();
        IsPanelVisible = true;
    }

    public void Hide()
    {
        ShowWindow(_hwnd, 0); // SW_HIDE
        IsPanelVisible = false;
        App.TrimWorkingSet();
    }

    public void UpdateReadings(Dictionary<string, Reading> readings)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            var list = readings.Values.ToList();
            DeviceList.ItemsSource = list;
            EmptyPanel.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        });
    }

    private async void OnRefreshClicked(object sender, RoutedEventArgs e)
    {
        RefreshBtn.IsEnabled = false;
        await App.Instance.RefreshAsync();
        RefreshBtn.IsEnabled = true;
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        Hide();
    }

    private void OnLowBatteryToggled(object sender, RoutedEventArgs e)
    {
        if (_syncingToggle)
        {
            return;
        }

        App.Instance.SetLowBatteryAlert(LowBatteryToggle.IsOn);
    }

    /// <summary>由托盘菜单切换后回填面板开关，保持两处状态一致。</summary>
    public void SyncLowBatteryToggle(bool enabled)
    {
        if (DispatcherQueue.HasThreadAccess == false)
        {
            DispatcherQueue.TryEnqueue(() => SyncLowBatteryToggle(enabled));
            return;
        }

        if (LowBatteryToggle.IsOn == enabled)
        {
            return;
        }

        _syncingToggle = true;
        LowBatteryToggle.IsOn = enabled;
        _syncingToggle = false;
    }

    private async void OnRenameDeviceClicked(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem item && item.DataContext is Reading r)
        {
            var input = new TextBox { Text = r.Name };
            var dialog = new ContentDialog
            {
                Title = "重命名设备",
                Content = input,
                PrimaryButtonText = "保存",
                CloseButtonText = "取消",
                XamlRoot = Content.XamlRoot
            };

            if (await dialog.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(input.Text))
            {
                string key = $"x{r.Vid:X4}{r.Pid:X4}";
                _deviceManager.RenameDevice(key, input.Text.Trim());
                await App.Instance.RefreshAsync();
            }
        }
    }

    private async void OnRemoveDeviceClicked(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem item && item.DataContext is Reading r)
        {
            var dialog = new ContentDialog
            {
                Title = "确认移除",
                Content = $"确定要移除设备 [{r.Name}] 吗？",
                PrimaryButtonText = "移除",
                CloseButtonText = "取消",
                XamlRoot = Content.XamlRoot
            };

            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                string key = $"x{r.Vid:X4}{r.Pid:X4}";
                _deviceManager.RemoveDevice(key);
                await App.Instance.RefreshAsync();
            }
        }
    }

    private async void OnManualAddClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new ManualProtocolDialog(_deviceManager)
        {
            XamlRoot = Content.XamlRoot
        };
        await dialog.ShowAsync();
        await App.Instance.RefreshAsync();
    }

    private async void OnCaptureWizardClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new CaptureDialog(_deviceManager)
        {
            XamlRoot = Content.XamlRoot
        };
        await dialog.ShowAsync();
        await App.Instance.RefreshAsync();
    }

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int nIndex);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hWnd, int nCmdShow);
}
