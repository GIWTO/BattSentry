using System.Buffers;
using BattSentry.Core.Models;

namespace BattSentry.Core.Devices;

/// <summary>外设型号名解析器（使用 .NET SIMD SearchValues 零分配匹配）。</summary>
public static class DeviceNameResolver
{
    private static readonly SearchValues<string> GenericTokens = SearchValues.Create(
        ["receiver", "接收器", "接收端", "dongle", "composite", "复合设备", "输入设备", "input device",
         "hid-compliant", "hid compliant", "bootloader", "vendor-defined", "vendor defined", "generic", "unknown", "未知", "未识别"],
        StringComparison.OrdinalIgnoreCase);

    private static readonly HashSet<string> GenericExact = new(StringComparer.OrdinalIgnoreCase)
    {
        "usb", "usb device", "usb 设备", "usb hid", "hid", "hid device",
        "keyboard", "mouse", "键盘", "鼠标", "2.4g", "wireless", "无线"
    };

    private static readonly string[] NoiseWords =
    [
        "receiver", "接收器", "接收端", "dongle", "composite", "复合设备", "输入设备", "input device",
        "wireless", "无线", "2.4g", "optical", "光电", "mouse", "鼠标", "keyboard", "键盘", "device", "设备"
    ];

    private static readonly SearchValues<string> MouseTokens = SearchValues.Create(
        ["mouse", "鼠标", "superlight", "dragonfly", "蜻蜓", "optical", "光电", "viper", "deathadder",
         "g304", "g502", "g903", "g703", "g102", "atk", "vxe", "vgn", "f1", "r1"],
        StringComparison.OrdinalIgnoreCase);

    private static readonly SearchValues<string> KeyboardTokens = SearchValues.Create(
        ["keyboard", "键盘", "keychron", "nuphy", "rainy", "wk", "iqunix", "filco", "ducky", "lofree", "洛斐"],
        StringComparison.OrdinalIgnoreCase);

    private static readonly SearchValues<string> HeadsetTokens = SearchValues.Create(
        ["headset", "headphone", "earphone", "耳机", "耳麦", "audio"],
        StringComparison.OrdinalIgnoreCase);

    public static bool IsGeneric(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        var span = name.AsSpan().Trim();
        if (span.Length is >= 5 and <= 11 && span.Contains(':'))
        {
            bool hexOnly = true;
            foreach (char c in span)
                if (!char.IsAsciiHexDigit(c) && c != ':' && c != ' ') { hexOnly = false; break; }
            if (hexOnly) return true;
        }
        return GenericExact.Contains(span.ToString()) || span.ContainsAny(GenericTokens);
    }

    public static string Resolve(string? userName, string? cachedModel, string? product, string? manufacturer, int vid, int pid)
    {
        if (!string.IsNullOrWhiteSpace(userName)) return userName.Trim();
        if (!IsGeneric(cachedModel)) return cachedModel!.Trim();
        if (!IsGeneric(product) || LooksInformative(product)) return product!.Trim();
        if (!IsGeneric(manufacturer))
        {
            string maker = manufacturer!.Trim();
            return maker.EndsWith("外设", StringComparison.Ordinal) ? maker : $"{maker} 无线外设";
        }
        return BuildFallback(vid, pid);
    }

    public static bool LooksInformative(string? product)
    {
        if (string.IsNullOrWhiteSpace(product)) return false;
        if (product.Contains("usb", StringComparison.OrdinalIgnoreCase) || product.Contains("hid", StringComparison.OrdinalIgnoreCase))
            return false;

        string s = product.ToLowerInvariant();
        foreach (string w in NoiseWords) s = s.Replace(w, " ", StringComparison.Ordinal);
        return s.Any(char.IsLetterOrDigit);
    }

    public static string BuildFallback(int vid, int pid) => (vid switch
    {
        0x046D => "罗技无线外设",
        0x373B or 0x258A or 0x248A or 0x3554 => "VXE/ATK 无线鼠标",
        0x1532 or 0x1E7D => "雷蛇无线外设",
        0x05AC => "苹果无线外设",
        0x0B05 => "华硕无线外设",
        _ => "2.4G 无线外设"
    }) + $" {pid:X4}";

    public static bool NeedsProtocolProbe(string? userName, string? cachedModel, string? product) =>
        string.IsNullOrWhiteSpace(userName) && IsGeneric(cachedModel) && IsGeneric(product);

    public static DeviceCategory InferCategory(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return DeviceCategory.Generic;
        var span = name.AsSpan();
        if (span.ContainsAny(MouseTokens)) return DeviceCategory.Mouse;
        if (span.ContainsAny(KeyboardTokens)) return DeviceCategory.Keyboard;
        if (span.ContainsAny(HeadsetTokens)) return DeviceCategory.Headset;
        return DeviceCategory.Generic;
    }
}
