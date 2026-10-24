namespace BattSentry.Core.Models;

public enum DeviceCategory
{
    Generic = 0,
    Mouse = 1,
    Keyboard = 2,
    Headset = 3
}

public sealed class Reading
{
    public bool Ok { get; set; }
    public int? Level { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string Status { get; set; } = "unknown";
    public double Timestamp { get; set; }
    public bool Stale { get; set; }
    public string Detail { get; set; } = string.Empty;
    public bool Present { get; set; } = true;
    public bool Charging { get; set; }
    public int Vid { get; set; }
    public int Pid { get; set; }
    public ushort UsagePage { get; set; }
    public bool HidKnown { get; set; }
    public byte[]? RawData { get; set; }
    public string DeviceKey => $"x{Vid:X4}{Pid:X4}";
    public DeviceCategory Category { get; set; } = DeviceCategory.Generic;

    public static Reading Failed(string name, string source, string detail, string status = "unknown")
    {
        return new Reading
        {
            Ok = false,
            Name = name,
            Source = source,
            Detail = detail,
            Status = status,
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        };
    }

    public static Reading Success(string name, int level, string source, string detail = "", byte[]? raw = null)
    {
        return new Reading
        {
            Ok = true,
            Level = Math.Clamp(level, 0, 100),
            Name = name,
            Source = source,
            Status = "ok",
            Detail = detail,
            RawData = raw,
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        };
    }
}
