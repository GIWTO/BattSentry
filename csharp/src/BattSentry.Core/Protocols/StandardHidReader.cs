using BattSentry.Core.Hid;
using BattSentry.Core.Hid.Interop;
using BattSentry.Core.Models;

namespace BattSentry.Core.Protocols;

public static class StandardHidReader
{
    private static readonly (ushort Page, ushort Usage)[] StandardBatteryUsages =
    [
        (0x0006, 0x0020), // Generic Device: Battery Strength
        (0x000D, 0x003B), // Digitizer: Battery Strength
        (0x0085, 0x0065)  // Battery System
    ];

    public static Reading? TryRead(HidIface iface)
    {
        if (iface.FeatureLength == 0)
        {
            return null;
        }

        using var dev = new HidDevice(iface.Path, write: false);
        var capsList = dev.GetValueCaps(Win32Hid.HIDP_FEATURE);

        foreach (var cap in capsList)
        {
            ushort usage = cap.IsRange != 0 ? cap.UsageMin : cap.Usage;
            bool isBattery = StandardBatteryUsages.Any(u => u.Page == cap.UsagePage && u.Usage == usage);
            if (!isBattery)
            {
                continue;
            }

            // 读取 Feature Report
            int readLen = cap.ReportID != 0 ? iface.FeatureLength : iface.FeatureLength;
            byte[]? rep = dev.GetFeatureReport(cap.ReportID, readLen);
            if (rep == null || rep.Length == 0)
            {
                continue;
            }

            uint? val = dev.GetUsageValue(
                Win32Hid.HIDP_FEATURE,
                cap.UsagePage,
                cap.LinkCollection,
                usage,
                rep);

            if (val.HasValue)
            {
                int level = Math.Clamp((int)val.Value, 0, 100);
                return Reading.Success(
                    name: iface.Product,
                    level: level,
                    source: "标准 HID 电量字段",
                    detail: $"UsagePage=0x{cap.UsagePage:X4} Usage=0x{usage:X4} 原值={val.Value}",
                    raw: rep);
            }
        }

        return null;
    }
}
