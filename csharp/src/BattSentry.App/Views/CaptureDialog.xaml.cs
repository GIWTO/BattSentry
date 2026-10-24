using Microsoft.UI.Xaml.Controls;
using BattSentry.Core;
using BattSentry.Core.Hid;
using BattSentry.Core.Models;
using BattSentry.Core.Protocols;
using Windows.Storage.Pickers;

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

        LoadDevices();
    }

    private void LoadDevices()
    {
        var ifaces = HidEnumerator.Enumerate().Where(d => d.UsagePage >= 0xFF00 || d.OutputLength >= 2).ToList();
        DeviceCombo.ItemsSource = ifaces;
        if (ifaces.Count > 0)
        {
            DeviceCombo.SelectedIndex = 0;
        }
    }

    private async void OnBrowseFileClicked(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.Instance);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        picker.FileTypeFilter.Add(".pcap");
        picker.FileTypeFilter.Add(".cap");

        var file = await picker.PickSingleFileAsync();
        if (file != null)
        {
            PcapFileBox.Text = file.Path;
        }
    }

    private void OnAnalyzeClicked(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        string pcapPath = PcapFileBox.Text.Trim();
        if (!File.Exists(pcapPath))
        {
            StatusText.Text = "错误：PCAP 文件不存在，请先浏览选择有效的抓包文件";
            return;
        }

        _selectedDevice = DeviceCombo.SelectedItem as HidIface;
        int vid = _selectedDevice?.Vid ?? 0;
        int pid = _selectedDevice?.Pid ?? 0;
        int level = (int)CurrentLevelBox.Value;

        StatusText.Text = "正在解析 PCAP 报文并过滤噪声...";
        var frames = PcapParser.ExtractReports(pcapPath, vid, pid);

        if (frames.Count == 0)
        {
            StatusText.Text = "抓包中没有找到该设备的有效报文，请确认接收器已正确插好";
            return;
        }

        var res = ProtocolInferer.InferSingle(level, frames);
        StatusText.Text = res.Message;

        if (res.Status == InferStatus.Success && res.Protocol != null)
        {
            _inferredProto = res.Protocol;
            StatusText.Text = $"推断成功！电量位于第 {res.Protocol.Offset} 字节，点击「保存并启用」完成添加。";
        }
    }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_inferredProto == null || _selectedDevice == null)
        {
            args.Cancel = true;
            StatusText.Text = "请先选择设备并成功分析推断协议后再保存";
            return;
        }

        string name = !string.IsNullOrWhiteSpace(_selectedDevice.Product) ? _selectedDevice.Product : $"{_selectedDevice.Vid:X4}:{_selectedDevice.Pid:X4}";
        _deviceManager.AddDevice(_selectedDevice.Vid, _selectedDevice.Pid, name);
        _deviceManager.SaveUserProtocol(_selectedDevice.Vid, _selectedDevice.Pid, _inferredProto);
    }
}
