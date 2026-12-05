namespace BattSentry.Core.Hid;

public sealed record HidIface(
    string Path,
    int Vid,
    int Pid,
    ushort UsagePage,
    ushort Usage,
    ushort InputLength,
    ushort OutputLength,
    ushort FeatureLength,
    string Product = "",
    string Manufacturer = "")
{
    public string Label => $"{Vid:X4}:{Pid:X4} UP={UsagePage:X4} U={Usage:X4} in={InputLength} out={OutputLength} feat={FeatureLength}";
}
