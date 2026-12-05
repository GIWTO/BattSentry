namespace BattSentry.Core.Models;

public enum DeviceCategory { Generic = 0, Mouse = 1, Keyboard = 2, Headset = 3 }

public sealed class DeviceConfig
{
    public int Vid { get; set; }
    public int Pid { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool NameIsCustom { get; set; }
    public string DeviceKey => $"x{Vid:X4}{Pid:X4}";
    public string ProtocolKey => $"{Vid:X4}:{Pid:X4}";
}

public sealed class ProtocolConfig
{
    public string Kind { get; set; } = "standard";
    public List<string>? Requests { get; set; }
    public int Offset { get; set; } = 2;
}

public sealed class LastKnownReading
{
    public int Level { get; set; }
    public double Ts { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int Vid { get; set; }
    public int Pid { get; set; }
    public ushort UsagePage { get; set; }
    public bool HidKnown { get; set; }
    // 持久化协议快速通道提示（如 "logi20:1:4097:6:0"），冷启动直达免全量盲扫
    public string? ChannelHint { get; set; }
}

public sealed class AppConfig
{
    public List<DeviceConfig> Devices { get; set; } = [];
    public Dictionary<string, ProtocolConfig> Protocols { get; set; } = [];
    public Dictionary<string, LastKnownReading> Last { get; set; } = [];
    public Dictionary<string, string> Names { get; set; } = [];
    public int Interval { get; set; } = 60;
    public string? UsbPcap { get; set; }
    public bool LowBatteryAlert { get; set; } = true;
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
    public DeviceCategory Category { get; set; } = DeviceCategory.Generic;
    public string? ChannelHint { get; set; }
    public string DeviceKey => $"x{Vid:X4}{Pid:X4}";

    public static Reading Success(string name, int level, string source, string detail = "", byte[]? raw = null, bool charging = false, string? channelHint = null) => new()
    {
        Ok = true,
        Level = Math.Clamp(level, 0, 100),
        Name = name,
        Source = source,
        Status = "ok",
        Detail = detail,
        RawData = raw,
        Charging = charging,
        ChannelHint = channelHint,
        Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
    };
}
