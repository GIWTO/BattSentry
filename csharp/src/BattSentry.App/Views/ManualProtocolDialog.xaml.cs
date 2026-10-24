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

    private void OnTestClicked(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        ResultText.Text = "正在测试回读...";
        if (!TryParseInputs(out int vid, out int pid, out string reqHex, out int offset))
        {
            return;
        }

        var proto = new ProtocolConfig
        {
            Kind = "captured",
            Requests = [reqHex],
            Offset = offset
        };

        var (ok, msg) = CapturedProtocolExecutor.ValidateProtocol(proto, vid, pid, 0);
        ResultText.Text = msg;
    }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (!TryParseInputs(out int vid, out int pid, out string reqHex, out int offset))
        {
            args.Cancel = true;
            return;
        }

        string name = string.IsNullOrWhiteSpace(NameBox.Text) ? $"{vid:X4}:{pid:X4}" : NameBox.Text.Trim();
        var proto = new ProtocolConfig
        {
            Kind = "captured",
            Requests = [reqHex],
            Offset = offset
        };

        _deviceManager.AddDevice(vid, pid, name);
        _deviceManager.SaveUserProtocol(vid, pid, proto);
    }

    private bool TryParseInputs(out int vid, out int pid, out string reqHex, out int offset)
    {
        vid = pid = offset = 0;
        reqHex = string.Empty;

        string vidPid = VidPidBox.Text.Trim();
        var parts = vidPid.Split([':', ' ', '-']);
        if (parts.Length != 2 ||
            !int.TryParse(parts[0], System.Globalization.NumberStyles.HexNumber, null, out vid) ||
            !int.TryParse(parts[1], System.Globalization.NumberStyles.HexNumber, null, out pid))
        {
            ResultText.Text = "错误：VID:PID 格式不正确，应形如 373B:1278";
            return false;
        }

        reqHex = RequestHexBox.Text.Replace(" ", "").Trim();
        if (reqHex.Length < 2)
        {
            ResultText.Text = "错误：请求帧 Hex 不能为空";
            return false;
        }

        offset = (int)OffsetBox.Value;
        return true;
    }
}
