using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using BattSentry.Core;
using BattSentry.Core.Hid;
using BattSentry.Core.Models;
using BattSentry.Core.Protocols;

namespace BattSentry.App.Views;

public partial class CaptureDialog : ContentDialog
{
    private readonly DeviceManager _deviceManager;
    private ProtocolConfig? _inferredProto;
    private HidIface? _selectedDevice;

    public CaptureDialog(DeviceManager deviceManager)
    {
        InitializeComponent();
        _deviceManager = deviceManager;
        PrimaryButtonClick += OnPrimaryButtonClick;

        var ifaces = HidEnumerator.Enumerate().Where(d => d.UsagePage >= 0xFF00 || d.OutputLength >= 2).ToList();
        DeviceCombo.ItemsSource = ifaces;
        if (ifaces.Count > 0) DeviceCombo.SelectedIndex = 0;
    }

    private async void OnBrowseFileClicked(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        // 修复原代码误传 App.Instance 导致句柄获取失败的 Bug
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.Instance.MainWindowHwnd);
        picker.FileTypeFilter.Add(".pcap");
        picker.FileTypeFilter.Add(".cap");
        if (await picker.PickSingleFileAsync() is { } file) PcapFileBox.Text = file.Path;
    }

    private async void OnAnalyzeClicked(object sender, RoutedEventArgs e)
    {
        string path = PcapFileBox.Text.Trim();
        if (!File.Exists(path)) { StatusText.Text = "错误：PCAP 文件不存在，请先浏览选择有效的抓包文件"; return; }

        _selectedDevice = DeviceCombo.SelectedItem as HidIface;
        int vid = _selectedDevice?.Vid ?? 0, pid = _selectedDevice?.Pid ?? 0, level = (int)CurrentLevelBox.Value;

        AnalyzeBtn.IsEnabled = false;
        StatusText.Text = "正在解析 PCAP 报文并过滤噪声...";
        var res = await Task.Run(() =>
        {
            var frames = PcapParser.ExtractReports(path, vid, pid);
            return frames.Count == 0
                ? new InferResult(InferStatus.NotFound, null, "抓包中没有找到该设备的有效报文，请确认接收器已正确插好")
                : ProtocolInferer.InferSingle(level, frames);
        });
        AnalyzeBtn.IsEnabled = true;

        _inferredProto = res.Status == InferStatus.Success ? res.Protocol : null;
        StatusText.Text = _inferredProto != null
            ? $"推断成功！电量位于第 {_inferredProto.Offset} 字节，点击「保存并启用」完成添加。"
            : res.Message;
    }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_inferredProto == null || _selectedDevice == null)
        {
            args.Cancel = true;
            StatusText.Text = "请先选择设备并成功分析推断协议后再保存";
            return;
        }

        string name = string.IsNullOrWhiteSpace(_selectedDevice.Product) ? $"{_selectedDevice.Vid:X4}:{_selectedDevice.Pid:X4}" : _selectedDevice.Product;
        _deviceManager.AddDevice(_selectedDevice.Vid, _selectedDevice.Pid, name);
        _deviceManager.SaveUserProtocol(_selectedDevice.Vid, _selectedDevice.Pid, _inferredProto);
    }
}
