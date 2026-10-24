namespace BattSentry.Core.Hid;

public sealed class HidIface
{
    public required string Path { get; init; }
    public required int Vid { get; init; }
    public required int Pid { get; init; }
    public required ushort UsagePage { get; init; }
    public required ushort Usage { get; init; }
    public required ushort InputLength { get; init; }
    public required ushort OutputLength { get; init; }
    public required ushort FeatureLength { get; init; }
    public string Product { get; init; } = string.Empty;
    public string Manufacturer { get; init; } = string.Empty;
    public string InstanceId { get; init; } = string.Empty;

    public string Label => $"{Vid:X4}:{Pid:X4} UP={UsagePage:X4} U={Usage:X4} in={InputLength} out={OutputLength} feat={FeatureLength}";
}
