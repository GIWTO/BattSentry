using BattSentry.Core.Devices;
using BattSentry.Core.Hid;
using BattSentry.Core.Models;
using BattSentry.Core.Protocols;
using BattSentry.Core.Storage;

namespace BattSentry.Core;

public sealed class DeviceManager
{
    private readonly ConfigRepository _configRepo;
    private AppConfig _config;
    private readonly object _lock = new();

    private Dictionary<string, Reading> _readings = [];
    private HashSet<(int Vid, int Pid)>? _seenDevices;
    private readonly HashSet<(int Vid, int Pid)> _askedDevices = [];

    // 型号探测节流：鼠标休眠时 0x0005 特性会失败，避免每轮轮询都重撞一次
    private readonly Dictionary<string, DateTime> _modelProbeAt = [];
    private readonly object _probeLock = new();
    private static readonly TimeSpan ModelProbeCooldown = TimeSpan.FromMinutes(3);

    public event Action<Dictionary<string, Reading>>? OnReadingsUpdated;
    public event Action<int, int, string>? OnNewDeviceDiscovered;

    public DeviceManager(ConfigRepository? configRepo = null)
    {
        _configRepo = configRepo ?? new ConfigRepository();
        _config = _configRepo.Load();
    }

    public AppConfig Config
    {
        get
        {
            lock (_lock) return _config;
        }
    }

    public Dictionary<string, Reading> GetCurrentReadings()
    {
        lock (_lock)
        {
            return new Dictionary<string, Reading>(_readings);
        }
    }

    public Dictionary<string, Reading> RefreshAll()
    {
        List<HidIface> allIfaces;
        try
        {
            allIfaces = HidEnumerator.Enumerate();
        }
        catch
        {
            allIfaces = [];
        }

        var results = new Dictionary<string, Reading>();
        List<DeviceConfig> devicesCopy;

        lock (_lock)
        {
            // 始终自动扫描系统中所有已连接的已知无线接收器
            AutoDiscoverDevices(allIfaces);
            devicesCopy = [.. _config.Devices];
        }

        bool configChanged = false;

        foreach (var dev in devicesCopy)
        {
            var reading = ReadDevice(dev, allIfaces, ref configChanged);
            results[dev.DeviceKey] = reading;
        }

        lock (_lock)
        {
            _readings = results;
            if (configChanged)
            {
                _configRepo.Save(_config);
            }
        }

        OnReadingsUpdated?.Invoke(results);
        return results;
    }

    public Reading ReadDevice(DeviceConfig dev, List<HidIface>? allIfaces = null)
    {
        bool changed = false;
        var r = ReadDevice(dev, allIfaces, ref changed);
        if (changed)
        {
            lock (_lock)
            {
                _configRepo.Save(_config);
            }
        }
        return r;
    }

    public Reading ReadDevice(DeviceConfig dev, List<HidIface>? allIfaces, ref bool configChanged)
    {
        allIfaces ??= HidEnumerator.Enumerate();
        var cands = allIfaces.Where(d => d.Vid == dev.Vid && d.Pid == dev.Pid).ToList();

        string protoKey = dev.ProtocolKey;
        string devKey = dev.DeviceKey;

        // HID 产品串 / 厂商串：接收器通常只给出 "USB Receiver"、"USB 输入设备" 这类通用名
        string product = cands.FirstOrDefault(d => !string.IsNullOrWhiteSpace(d.Product))?.Product ?? "";
        string manufacturer = cands.FirstOrDefault(d => !string.IsNullOrWhiteSpace(d.Manufacturer))?.Manufacturer ?? "";

        ProtocolConfig? proto;
        LastKnownReading? last;
        string? cachedModel;
        lock (_lock)
        {
            _config.Protocols.TryGetValue(protoKey, out proto);
            _config.Last.TryGetValue(devKey, out last);
            _config.Names.TryGetValue(devKey, out cachedModel);
        }

        // 用户手动命名 > 已探测型号 > HID 产品串 > 厂商名 > 厂商兜底名
        // 自动发现时写进 Name 的其实是接收器产品串，这里当作 product 候选参与过滤
        string productGuess = !string.IsNullOrWhiteSpace(product)
            ? product
            : (dev.NameIsCustom ? string.Empty : dev.Name);
        string? userName = dev.NameIsCustom ? dev.Name : null;

        string name = DeviceNameResolver.Resolve(userName, cachedModel, productGuess, manufacturer, dev.Vid, dev.Pid);
        bool needsModelProbe = DeviceNameResolver.NeedsProtocolProbe(userName, cachedModel, productGuess);

        bool hasProtocol = proto != null;

        // 接收器未插入
        if (cands.Count == 0)
        {
            return new Reading
            {
                Ok = false,
                Present = false,
                Name = name,
                Status = hasProtocol ? "unplugged" : "unknown_proto",
                Detail = "未连接",
                Vid = dev.Vid,
                Pid = dev.Pid,
                Category = DeviceNameResolver.InferCategory(name)
            };
        }

        Reading? r = null;

        // 优先检查罗技 HID++ 2.0 协议 (Logitech VID = 0x046D)
        if (dev.Vid == LogitechHidppReader.LogitechVid)
        {
            foreach (var iface in cands)
            {
                r = LogitechHidppReader.TryRead(iface);
                if (r != null && r.Ok && r.Level.HasValue)
                {
                    break;
                }
            }
        }

        // 尝试国产 VXE / VGN / ATK 蜻蜓系列原生协议
        if (r == null || !r.Ok)
        {
            foreach (var iface in cands)
            {
                r = AtkDragonflyReader.TryRead(iface);
                if (r != null && r.Ok && r.Level.HasValue)
                {
                    break;
                }
            }
        }

        // 尝试标准 HID 电池读取
        if (r == null || !r.Ok)
        {
            foreach (var iface in cands)
            {
                try
                {
                    var std = StandardHidReader.TryRead(iface);
                    if (std != null && std.Ok && std.Level.HasValue)
                    {
                        r = std;
                        break;
                    }
                }
                catch
                {
                    // 继续尝试
                }
            }
        }

        // 标准 HID 读不到，尝试抓包保存的协议
        if (r == null || !r.Ok)
        {
            if (proto != null && proto.Kind != "standard")
            {
                try
                {
                    r = CapturedProtocolExecutor.Execute(cands, proto, name);
                    if (r == null || !r.Ok)
                    {
                        r = CapturedProtocolExecutor.Listen(cands, proto, 1200, name);
                    }
                }
                catch
                {
                    // 协议回放失败
                }
            }
        }
        else if (proto == null)
        {
            // 标准 HID 读到电量：自动记录为标准协议
            lock (_lock)
            {
                _config.Protocols[protoKey] = new ProtocolConfig { Kind = "standard" };
                configChanged = true;
            }
        }

        // 通用名无法满足「显示外设型号」的需求，向设备协议本身索取真实型号。
        // 注意：必须放在电量读取之后——HID++ 设备休眠时会丢掉第一帧请求，而读电量这几次交互
        // 恰好把接收器/鼠标唤醒，此时再问型号成功率才高。
        if (dev.Vid == LogitechHidppReader.LogitechVid)
        {
            string? model = TryProbeModelName(cands, devKey, needsModelProbe);
            if (model != null)
            {
                name = model;
                configChanged = true;
            }
        }

        // 设备成功上报电量 -> 更新 Last 快照
        if (r != null && r.Ok && r.Level.HasValue)
        {
            r.Name = name;
            r.Vid = dev.Vid;
            r.Pid = dev.Pid;
            r.Present = true;
            r.Category = DeviceNameResolver.InferCategory(name);

            lock (_lock)
            {
                _config.Last[devKey] = new LastKnownReading
                {
                    Level = r.Level.Value,
                    Ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    Name = name,
                    Source = r.Source,
                    Status = r.Status,
                    Vid = dev.Vid,
                    Pid = dev.Pid,
                    UsagePage = cands.FirstOrDefault(d => d.UsagePage >= 0xFF00)?.UsagePage ?? cands[0].UsagePage,
                    HidKnown = true
                };
                configChanged = true;
            }

            return r;
        }

        // 读数失败（休眠或协议未知）
        if (hasProtocol)
        {
            // 有协议但读不到：休眠状态
            if (last != null)
            {
                // 显示上次缓存电量并标记为休眠
                DateTime lastTime = DateTimeOffset.FromUnixTimeSeconds((long)last.Ts).ToLocalTime().DateTime;
                return new Reading
                {
                    Ok = true,
                    Level = last.Level,
                    Status = "asleep",
                    Source = last.Source,
                    Name = name,
                    Timestamp = last.Ts,
                    Stale = true,
                    Present = true,
                    Vid = dev.Vid,
                    Pid = dev.Pid,
                    Detail = $"上次更新 {lastTime:HH:mm} · 设备休眠",
                    Category = DeviceNameResolver.InferCategory(name)
                };
            }

            string asleepDetail = dev.Vid == LogitechHidppReader.LogitechVid
                ? "休眠中，请晃动鼠标"
                : "设备休眠";

            return new Reading
            {
                Ok = false,
                Level = null,
                Status = "asleep",
                Source = dev.Vid == LogitechHidppReader.LogitechVid ? "罗技 Lightspeed" : (proto!.Kind == "standard" ? "标准 HID 电量" : "抓包协议"),
                Name = name,
                Present = true,
                Vid = dev.Vid,
                Pid = dev.Pid,
                Detail = asleepDetail,
                Category = DeviceNameResolver.InferCategory(name)
            };
        }

        return new Reading
        {
            Ok = false,
            Level = null,
            Status = "unknown_proto",
            Source = "HID 通用",
            Name = name,
            Present = true,
            Vid = dev.Vid,
            Pid = dev.Pid,
            Detail = "协议未知，无法读取电量",
            Category = DeviceNameResolver.InferCategory(name)
        };
    }

    public void PollHotplug()
    {
        HashSet<(int Vid, int Pid)> present;
        try
        {
            present = HidEnumerator.Enumerate().Select(d => (d.Vid, d.Pid)).ToHashSet();
        }
        catch
        {
            return;
        }

        if (_seenDevices == null)
        {
            _seenDevices = present;
            _askedDevices.UnionWith(present);
            return;
        }

        var newDevs = present.Except(_seenDevices).ToList();
        _seenDevices = present;
        _askedDevices.IntersectWith(present);

        foreach (var (vid, pid) in newDevs)
        {
            if (_askedDevices.Contains((vid, pid))) continue;

            bool alreadySaved;
            lock (_lock)
            {
                alreadySaved = _config.Devices.Any(d => d.Vid == vid && d.Pid == pid);
            }

            if (alreadySaved) continue;

            _askedDevices.Add((vid, pid));

            // 获取该设备在 HID 上报的产品名称
            var ifaces = HidEnumerator.Enumerate().Where(d => d.Vid == vid && d.Pid == pid).ToList();
            string prodName = ifaces.FirstOrDefault(d => !string.IsNullOrEmpty(d.Product))?.Product ?? $"{vid:X4}:{pid:X4}";

            OnNewDeviceDiscovered?.Invoke(vid, pid, prodName);
            break;
        }
    }

    public void AddDevice(int vid, int pid, string name)
    {
        lock (_lock)
        {
            if (_config.Devices.Any(d => d.Vid == vid && d.Pid == pid)) return;
            _config.Devices.Add(new DeviceConfig
            {
                Vid = vid,
                Pid = pid,
                Name = name,
                // 手动添加时用户看到的名字若已是真实型号，就当作自定义名保留
                NameIsCustom = !DeviceNameResolver.IsGeneric(name)
            });
            _configRepo.Save(_config);
        }
        RefreshAll();
    }

    public void RenameDevice(string deviceKey, string newName)
    {
        lock (_lock)
        {
            var dev = _config.Devices.FirstOrDefault(d => d.DeviceKey == deviceKey);
            if (dev != null)
            {
                dev.Name = newName;
                dev.NameIsCustom = true;
                _configRepo.Save(_config);
            }
        }
        RefreshAll();
    }

    /// <summary>低电量托盘提醒（闪烁 + 通知）开关，持久化到配置文件。</summary>
    public void SetLowBatteryAlert(bool enabled)
    {
        lock (_lock)
        {
            if (_config.LowBatteryAlert == enabled) return;
            _config.LowBatteryAlert = enabled;
            _configRepo.Save(_config);
        }
    }

    /// <summary>
    /// 向设备协议索取真实型号（目前仅罗技 HID++ 2.0 支持），成功即写入 names 缓存。
    /// </summary>
    private string? TryProbeModelName(List<HidIface> cands, string deviceKey, bool needed)
    {
        if (!needed || !ShouldProbeModel(deviceKey))
        {
            return null;
        }

        foreach (var iface in cands)
        {
            string? model = LogitechHidppReader.TryGetDeviceName(iface);
            if (string.IsNullOrWhiteSpace(model))
            {
                continue;
            }

            lock (_lock)
            {
                _config.Names[deviceKey] = model!;
            }
            return model;
        }

        return null;
    }

    /// <summary>同一设备的型号探测冷却校验，避免休眠设备上反复空撞。</summary>
    private bool ShouldProbeModel(string deviceKey)
    {
        lock (_probeLock)
        {
            if (_modelProbeAt.TryGetValue(deviceKey, out DateTime lastAt)
                && DateTime.UtcNow - lastAt < ModelProbeCooldown)
            {
                return false;
            }

            _modelProbeAt[deviceKey] = DateTime.UtcNow;
            return true;
        }
    }

    public void RemoveDevice(string deviceKey)
    {
        lock (_lock)
        {
            var dev = _config.Devices.FirstOrDefault(d => d.DeviceKey == deviceKey);
            if (dev != null)
            {
                _config.Devices.Remove(dev);
                _config.Protocols.Remove(dev.ProtocolKey);
                _config.Last.Remove(deviceKey);
                _config.Names.Remove(deviceKey);
                _readings.Remove(deviceKey);
                _configRepo.Save(_config);
            }
        }
        RefreshAll();
    }

    public void SaveUserProtocol(int vid, int pid, ProtocolConfig proto)
    {
        lock (_lock)
        {
            _config.Protocols[$"{vid:X4}:{pid:X4}"] = proto;
            _configRepo.Save(_config);
        }
        RefreshAll();
    }

    private void AutoDiscoverDevices(List<HidIface> allIfaces)
    {
        // 自动发现罗技外设
        var logitechIfaces = allIfaces.Where(d => d.Vid == LogitechHidppReader.LogitechVid).ToList();
        if (logitechIfaces.Count > 0)
        {
            var pids = logitechIfaces.Select(d => d.Pid).Distinct();
            foreach (var pid in pids)
            {
                if (!_config.Devices.Any(d => d.Vid == LogitechHidppReader.LogitechVid && d.Pid == pid))
                {
                    var prod = logitechIfaces.FirstOrDefault(d => d.Pid == pid && !string.IsNullOrWhiteSpace(d.Product));
                    string name = prod?.Product ?? "罗技无线鼠标";
                    _config.Devices.Add(new DeviceConfig
                    {
                        Vid = LogitechHidppReader.LogitechVid,
                        Pid = pid,
                        Name = name
                    });

                    // 默认赋予罗技原生协议标记
                    _config.Protocols[$"{LogitechHidppReader.LogitechVid:X4}:{pid:X4}"] = new ProtocolConfig
                    {
                        Kind = "standard"
                    };
                }
            }
            _configRepo.Save(_config);
        }

        // 自动发现 VXE / VGN / ATK 蜻蜓外设
        var dragonflyIfaces = allIfaces.Where(d =>
            d.Product.Contains("Dragonfly", StringComparison.OrdinalIgnoreCase) ||
            d.Product.Contains("VGN", StringComparison.OrdinalIgnoreCase) ||
            d.Product.Contains("VXE", StringComparison.OrdinalIgnoreCase) ||
            d.Product.Contains("ATK", StringComparison.OrdinalIgnoreCase) ||
            ((d.UsagePage == 0xFF05 || d.UsagePage == 0xFF02) && d.OutputLength >= 17)).ToList();

        if (dragonflyIfaces.Count > 0)
        {
            var pids = dragonflyIfaces.Select(d => (d.Vid, d.Pid)).Distinct();
            foreach (var (vid, pid) in pids)
            {
                if (vid == LogitechHidppReader.LogitechVid) continue;
                if (!_config.Devices.Any(d => d.Vid == vid && d.Pid == pid))
                {
                    var prod = dragonflyIfaces.FirstOrDefault(d => d.Vid == vid && d.Pid == pid && !string.IsNullOrWhiteSpace(d.Product));
                    string name = prod?.Product ?? "VXE 蜻蜓无线鼠标";
                    _config.Devices.Add(new DeviceConfig
                    {
                        Vid = vid,
                        Pid = pid,
                        Name = name
                    });
                    _config.Protocols[$"{vid:X4}:{pid:X4}"] = new ProtocolConfig
                    {
                        Kind = "standard"
                    };
                }
            }
            _configRepo.Save(_config);
        }
    }
}
