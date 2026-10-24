using BattSentry.Core.Models;

namespace BattSentry.Core.Devices;

/// <summary>
/// 外设型号名解析器。
/// 2.4G 接收器的 HID 产品串几乎都是 "USB Receiver" / "USB 输入设备" / "USB Composite Device"
/// 这类通用名，直接显示到托盘提示里毫无意义。本类负责把这类通用名过滤掉，
/// 并按「用户自定义 > 已探测型号 > HID 产品串 > 厂商名 > 兜底型号」的优先级给出可读型号。
/// </summary>
public static class DeviceNameResolver
{
    /// <summary>命中即判定为「通用占位名」的关键字（不区分大小写）。</summary>
    private static readonly string[] GenericTokens =
    [
        "receiver",
        "接收器",
        "接收端",
        "dongle",
        "composite",
        "复合设备",
        "输入设备",
        "input device",
        "hid-compliant",
        "hid compliant",
        "bootloader",
        "vendor-defined",
        "vendor defined",
        "generic",
        "unknown",
        "未知",
        "未识别"
    ];

    /// <summary>整体就是通用名的精确匹配项。</summary>
    private static readonly string[] GenericExact =
    [
        "usb",
        "usb device",
        "usb 设备",
        "usb hid",
        "hid",
        "hid device",
        "keyboard",
        "mouse",
        "键盘",
        "鼠标",
        "2.4g",
        "wireless",
        "无线"
    ];

    public static bool IsGeneric(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return true;
        }

        string trimmed = name.Trim();
        if (trimmed.Length == 0)
        {
            return true;
        }

        // 纯 VID:PID 十六进制串也算没有型号信息
        if (trimmed.Length is >= 5 and <= 11 && trimmed.Contains(':')
            && trimmed.All(c => char.IsAsciiHexDigit(c) || c == ':' || c == ' '))
        {
            return true;
        }

        string lower = trimmed.ToLowerInvariant();

        foreach (string token in GenericExact)
        {
            if (lower == token)
            {
                return true;
            }
        }

        foreach (string token in GenericTokens)
        {
            if (lower.Contains(token, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 解析出最终用于显示的型号名。除了用户自己命名的名字以外，绝不会返回 "USB xxx" 这类通用串。
    /// </summary>
    /// <param name="userName">用户手动重命名过的名字，最高优先级，原样使用。</param>
    /// <param name="cachedModel">之前从设备协议里探测到并缓存的型号。</param>
    /// <param name="product">HID 产品字符串（iProduct）。</param>
    /// <param name="manufacturer">HID 厂商字符串（iManufacturer）。</param>
    public static string Resolve(string? userName, string? cachedModel, string? product, string? manufacturer, int vid, int pid)
    {
        if (!string.IsNullOrWhiteSpace(userName))
        {
            return userName.Trim();
        }

        if (!IsGeneric(cachedModel))
        {
            return cachedModel!.Trim();
        }

        if (!IsGeneric(product))
        {
            return product!.Trim();
        }

        // 含品牌/速率等可辨识信息的接收器串（如 "VXE Mouse 1K Dongle"）比兜底名更有用
        if (LooksInformative(product))
        {
            return product!.Trim();
        }

        // 厂商名往往比产品串靠谱（例如 VXE / ATK / Logitech）
        if (!IsGeneric(manufacturer))
        {
            string maker = manufacturer!.Trim();
            if (!maker.EndsWith("外设", StringComparison.Ordinal))
            {
                return $"{maker} 无线外设";
            }
            return maker;
        }

        return BuildFallback(vid, pid);
    }

    /// <summary>去噪后仍留可辨识信息的产品串（如 "VXE Mouse 1K Dongle"），交给厂商名之前先用它。</summary>
    private static readonly string[] NoiseWords =
    [
        "receiver", "接收器", "接收端", "dongle", "composite", "复合设备",
        "输入设备", "input device", "wireless", "无线", "2.4g",
        "optical", "光电", "mouse", "鼠标", "keyboard", "键盘", "device", "设备"
    ];

    /// <summary>
    /// 产品串是否比「厂商兜底名」更有信息量。
    /// "USB Receiver" / "USB 输入设备" 这类含 usb/hid 的接收器串一律不算，
    /// 但 "VXE Mouse 1K Dongle" 这种带品牌/速率的串要保留，别被降级掉。
    /// </summary>
    public static bool LooksInformative(string? product)
    {
        if (string.IsNullOrWhiteSpace(product))
        {
            return false;
        }

        string s = product.ToLowerInvariant();
        if (s.Contains("usb") || s.Contains("hid"))
        {
            return false;
        }

        foreach (string word in NoiseWords)
        {
            s = s.Replace(word, " ", StringComparison.Ordinal);
        }

        return s.Any(char.IsLetterOrDigit);
    }

    /// <summary>厂商级兜底名，带上 PID 便于多接收器场景区分。</summary>
    public static string BuildFallback(int vid, int pid)
    {
        string family = vid switch
        {
            0x046D => "罗技无线外设",
            0x373B or 0x258A or 0x248A => "VXE/ATK 无线鼠标",
            0x1532 or 0x1E7D => "雷蛇无线外设",
            0x05AC => "苹果无线外设",
            0x0B05 => "华硕无线外设",
            _ => "2.4G 无线外设"
        };

        return $"{family} {pid:X4}";
    }

    /// <summary>所有静态名字来源都不可用时，才需要向设备协议本身索取型号。</summary>
    public static bool NeedsProtocolProbe(string? userName, string? cachedModel, string? product)
    {
        return string.IsNullOrWhiteSpace(userName) && IsGeneric(cachedModel) && IsGeneric(product);
    }

    /// <summary>根据外设型号/名称智能推断设备类型分类。</summary>
    public static DeviceCategory InferCategory(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return DeviceCategory.Generic;
        }

        string s = name.ToLowerInvariant();
        if (s.Contains("mouse") || s.Contains("鼠标") || s.Contains("superlight") ||
            s.Contains("dragonfly") || s.Contains("蜻蜓") || s.Contains("optical") ||
            s.Contains("光电") || s.Contains("viper") || s.Contains("deathadder") ||
            s.Contains("g304") || s.Contains("g502") || s.Contains("g903") ||
            s.Contains("g703") || s.Contains("g102") || s.Contains("atk") ||
            s.Contains("vxe") || s.Contains("vgn") || s.Contains("f1") || s.Contains("r1"))
        {
            return DeviceCategory.Mouse;
        }

        if (s.Contains("keyboard") || s.Contains("键盘") || s.Contains("keychron") ||
            s.Contains("nuphy") || s.Contains("rainy") || s.Contains("wk") ||
            s.Contains("iqunix") || s.Contains("filco") || s.Contains("ducky") ||
            s.Contains("lofree") || s.Contains("洛斐"))
        {
            return DeviceCategory.Keyboard;
        }

        if (s.Contains("headset") || s.Contains("headphone") || s.Contains("earphone") ||
            s.Contains("耳机") || s.Contains("耳麦") || s.Contains("audio"))
        {
            return DeviceCategory.Headset;
        }

        return DeviceCategory.Generic;
    }
}
