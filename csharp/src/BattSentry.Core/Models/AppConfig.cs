namespace BattSentry.Core.Models;

public sealed class DeviceConfig
{
    public int Vid { get; set; }
    public int Pid { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>Name 是否由用户手动重命名过（用户命名优先于任何自动探测结果）。</summary>
    public bool NameIsCustom { get; set; }

    public string DeviceKey => $"x{Vid:X4}{Pid:X4}";
    public string ProtocolKey => $"{Vid:X4}:{Pid:X4}";
}

public sealed class ProtocolConfig
{
    public string Kind { get; set; } = "standard"; // "standard" or "captured"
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
}

public sealed class AppConfig
{
    public List<DeviceConfig> Devices { get; set; } = [];
    public Dictionary<string, ProtocolConfig> Protocols { get; set; } = [];
    public Dictionary<string, LastKnownReading> Last { get; set; } = [];
    public Dictionary<string, string> Names { get; set; } = [];
    public int Interval { get; set; } = 60;
    public string? UsbPcap { get; set; }

    /// <summary>低电量托盘图标闪烁 + 弹出提醒，用户可在面板里开关。</summary>
    public bool LowBatteryAlert { get; set; } = true;
}
