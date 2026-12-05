using BattSentry.Core.Hid;
using BattSentry.Core.Models;

namespace BattSentry.Core.Protocols;

public static class StandardHidReader
{
    private static readonly (ushort Page, ushort Usage)[] BatteryUsages = [(0x0006, 0x0020), (0x000D, 0x003B), (0x0085, 0x0065)];

    public static Reading? TryRead(HidIface iface)
    {
        if (iface.FeatureLength == 0) return null;
        using var dev = new HidDevice(iface.Path, write: false, openAsyncRead: false);
        return dev.ReadFeatureBattery(iface.FeatureLength, BatteryUsages) is { } hit
            ? Reading.Success(iface.Product, hit.Level, "标准 HID 电量字段", $"UsagePage=0x{hit.Page:X4} Usage=0x{hit.Usage:X4} 原值={hit.RawVal}", hit.Raw, channelHint: "std")
            : null;
    }
}
