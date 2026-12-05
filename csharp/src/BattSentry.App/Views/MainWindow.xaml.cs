using System.Runtime.InteropServices;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using BattSentry.Core;
using BattSentry.Core.Models;

namespace BattSentry.App.Views;

public partial class MainWindow : Window
{
    private readonly DeviceManager _deviceManager;
    private readonly AppWindow? _appWindow;
    private bool _syncingToggle;

    public nint Hwnd { get; }
    public bool IsPanelVisible { get; private set; }

    public MainWindow(DeviceManager deviceManager)
    {
        InitializeComponent();
        _deviceManager = deviceManager;
        Hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);

        _syncingToggle = true;
        LowBatteryToggle.IsOn = deviceManager.Config.LowBatteryAlert;
        _syncingToggle = false;

        if (MicaController.IsSupported())
            SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };

        _appWindow = AppWindow.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(Hwnd));
        if (_appWindow != null)
        {
            float scale = GetDpiScale();
            _appWindow.Resize(new SizeInt32((int)Math.Round(430 * scale), (int)Math.Round(580 * scale)));
            if (_appWindow.Presenter is OverlappedPresenter p)
            {
                p.IsResizable = p.IsMaximizable = p.IsMinimizable = false;
                p.SetBorderAndTitleBar(true, false);
            }
        }
    }

    private float GetDpiScale()
    {
        uint dpi = GetDpiForWindow(Hwnd);
        return (dpi > 0 ? dpi : 96) / 96.0f;
    }

    public void ShowNearTray()
    {
        float scale = GetDpiScale();
        int w = (int)Math.Round(430 * scale), h = (int)Math.Round(580 * scale);
        int x = Math.Max(0, GetSystemMetrics(0) - w - (int)(16 * scale));
        int y = Math.Max(0, GetSystemMetrics(1) - h - (int)(54 * scale));
        _appWindow?.Move(new PointInt32(x, y));
        Activate();
        IsPanelVisible = true;
    }

    public void Hide()
    {
        ShowWindow(Hwnd, 0);
        IsPanelVisible = false;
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
        await App.Instance.RefreshAsync(forceEnumerate: true);
        RefreshBtn.IsEnabled = true;
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e) => Hide();

    private void OnLowBatteryToggled(object sender, RoutedEventArgs e)
    {
        if (!_syncingToggle) App.Instance.SetLowBatteryAlert(LowBatteryToggle.IsOn);
    }

    public void SyncLowBatteryToggle(bool enabled)
    {
        if (!DispatcherQueue.HasThreadAccess) { DispatcherQueue.TryEnqueue(() => SyncLowBatteryToggle(enabled)); return; }
        if (LowBatteryToggle.IsOn == enabled) return;
        _syncingToggle = true;
        LowBatteryToggle.IsOn = enabled;
        _syncingToggle = false;
    }

    private async void OnRenameDeviceClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { DataContext: Reading r }) return;
        var input = new TextBox { Text = r.Name };
        var dlg = new ContentDialog { Title = "重命名设备", Content = input, PrimaryButtonText = "保存", CloseButtonText = "取消", XamlRoot = Content.XamlRoot };
        if (await dlg.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(input.Text))
        {
            _deviceManager.RenameDevice(r.DeviceKey, input.Text.Trim());
            App.Instance.SyncUi();
        }
    }

    private async void OnRemoveDeviceClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { DataContext: Reading r }) return;
        var dlg = new ContentDialog { Title = "确认移除", Content = $"确定要移除设备 [{r.Name}] 吗？", PrimaryButtonText = "移除", CloseButtonText = "取消", XamlRoot = Content.XamlRoot };
        if (await dlg.ShowAsync() == ContentDialogResult.Primary)
        {
            _deviceManager.RemoveDevice(r.DeviceKey);
            App.Instance.SyncUi();
        }
    }

    private async void OnManualAddClicked(object sender, RoutedEventArgs e)
    {
        await new ManualProtocolDialog(_deviceManager) { XamlRoot = Content.XamlRoot }.ShowAsync();
        await App.Instance.RefreshAsync(forceEnumerate: true);
    }

    private async void OnCaptureWizardClicked(object sender, RoutedEventArgs e)
    {
        await new CaptureDialog(_deviceManager) { XamlRoot = Content.XamlRoot }.ShowAsync();
        await App.Instance.RefreshAsync(forceEnumerate: true);
    }

    [LibraryImport("user32.dll")] private static partial int GetSystemMetrics(int nIndex);
    [LibraryImport("user32.dll")] private static partial uint GetDpiForWindow(nint hWnd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint hWnd, int nCmdShow);
}
