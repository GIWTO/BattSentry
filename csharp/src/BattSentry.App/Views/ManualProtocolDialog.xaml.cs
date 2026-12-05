using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using BattSentry.Core;
using BattSentry.Core.Models;
using BattSentry.Core.Protocols;

namespace BattSentry.App.Views;

public partial class ManualProtocolDialog : ContentDialog
{
    private readonly DeviceManager _deviceManager;

    public ManualProtocolDialog(DeviceManager deviceManager)
    {
        InitializeComponent();
        _deviceManager = deviceManager;
        PrimaryButtonClick += OnPrimaryButtonClick;
    }

    private async void OnTestClicked(object sender, RoutedEventArgs e)
    {
        if (!TryParseInputs(out int vid, out int pid, out string reqHex, out int offset)) return;
        TestBtn.IsEnabled = false;
        ResultText.Text = "正在测试回读...";
        var proto = new ProtocolConfig { Kind = "captured", Requests = [reqHex], Offset = offset };
        var (_, msg) = await Task.Run(() => CapturedProtocolExecutor.ValidateProtocol(proto, vid, pid, 0));
        ResultText.Text = msg;
        TestBtn.IsEnabled = true;
    }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (!TryParseInputs(out int vid, out int pid, out string reqHex, out int offset)) { args.Cancel = true; return; }
        string name = string.IsNullOrWhiteSpace(NameBox.Text) ? $"{vid:X4}:{pid:X4}" : NameBox.Text.Trim();
        _deviceManager.AddDevice(vid, pid, name);
        _deviceManager.SaveUserProtocol(vid, pid, new ProtocolConfig { Kind = "captured", Requests = [reqHex], Offset = offset });
    }

    private bool TryParseInputs(out int vid, out int pid, out string reqHex, out int offset)
    {
        vid = pid = offset = 0; reqHex = "";
        var parts = VidPidBox.Text.Trim().Split([':', ' ', '-']);
        if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.HexNumber, null, out vid) || !int.TryParse(parts[1], NumberStyles.HexNumber, null, out pid))
        {
            ResultText.Text = "错误：VID:PID 格式不正确，应形如 373B:1278";
            return false;
        }
        reqHex = RequestHexBox.Text.Replace(" ", "").Trim();
        if (reqHex.Length < 2) { ResultText.Text = "错误：请求帧 Hex 不能为空"; return false; }
        offset = (int)OffsetBox.Value;
        return true;
    }
}
