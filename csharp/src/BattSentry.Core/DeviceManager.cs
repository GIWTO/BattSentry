using System.Collections.Concurrent;
using BattSentry.Core.Devices;
using BattSentry.Core.Hid;
using BattSentry.Core.Models;
using BattSentry.Core.Protocols;
using BattSentry.Core.Storage;

namespace BattSentry.Core;

public sealed class DeviceManager
{
    private readonly ConfigRepository _configRepo;
    private readonly AppConfig _config;
    private readonly object _lock = new();
    private readonly ConcurrentDictionary<string, DateTime> _modelProbeAt = new();
    private readonly ConcurrentDictionary<string, List<HidIface>> _fastIfaces = new();
    private Dictionary<string, Reading> _readings = [];
    private static readonly TimeSpan ModelProbeCooldown = TimeSpan.FromMinutes(3);

    public event Action<Dictionary<string, Reading>>? OnReadingsUpdated;
    public AppConfig Config { get { lock (_lock) return _config; } }
    public Dictionary<string, Reading> GetCurrentReadings() { lock (_lock) return new(_readings); }

    public DeviceManager(ConfigRepository? configRepo = null)
    {
        _configRepo = configRepo ?? new ConfigRepository();
        _config = _configRepo.Load();
    }

    public Dictionary<string, Reading> RefreshAll(bool forceEnumerate = true)
    {
        List<DeviceConfig> devicesCopy;
        lock (_lock) devicesCopy = [.. _config.Devices];

        // 热轮询直达：已知设备路径均有效时直接跳过 SetupDi 全系统枚举
        if (!forceEnumerate && devicesCopy.Count > 0 && devicesCopy.All(d => _fastIfaces.ContainsKey(d.DeviceKey)))
        {
            var fastList = new List<HidIface>();
            bool allOpen = true;
            foreach (var d in devicesCopy)
            {
                var ifaces = _fastIfaces[d.DeviceKey];
                using var probe = new HidDevice(ifaces[0].Path, write: false, openAsyncRead: false);
                if (!probe.IsOpen) { allOpen = false; break; }
                fastList.AddRange(ifaces);
            }
            if (allOpen) return ExecuteReadAll(devicesCopy, fastList, false);
        }

        List<HidIface> allIfaces;
        try { allIfaces = HidEnumerator.Enumerate(readStrings: false); } catch { allIfaces = []; }

        bool discovered;
        lock (_lock) { discovered = AutoDiscoverDevices(allIfaces); devicesCopy = [.. _config.Devices]; }
        return ExecuteReadAll(devicesCopy, allIfaces, discovered);
    }

    private Dictionary<string, Reading> ExecuteReadAll(List<DeviceConfig> devices, List<HidIface> ifaces, bool configChanged)
    {
        var results = new ConcurrentDictionary<string, Reading>();
        int changedFlag = configChanged ? 1 : 0;

        Parallel.ForEach(devices, dev =>
        {
            bool c = false;
            results[dev.DeviceKey] = ReadDevice(dev, ifaces, ref c);
            if (c) Interlocked.Exchange(ref changedFlag, 1);
        });

        var map = new Dictionary<string, Reading>(results);
        lock (_lock) { _readings = map; if (changedFlag != 0) _configRepo.Save(_config); }
        OnReadingsUpdated?.Invoke(map);
        return map;
    }

    public Reading ReadDevice(DeviceConfig dev, List<HidIface>? allIfaces, ref bool configChanged)
    {
        allIfaces ??= HidEnumerator.Enumerate(readStrings: false);
        var cands = allIfaces.Where(d => d.Vid == dev.Vid && d.Pid == dev.Pid).ToList();
        string protoKey = dev.ProtocolKey, devKey = dev.DeviceKey;

        ProtocolConfig? proto; LastKnownReading? last; string? cachedModel;
        lock (_lock)
        {
            _config.Protocols.TryGetValue(protoKey, out proto);
            _config.Last.TryGetValue(devKey, out last);
            _config.Names.TryGetValue(devKey, out cachedModel);
        }

        string? userName = dev.NameIsCustom ? dev.Name : null;
        string product = cands.FirstOrDefault(d => !string.IsNullOrWhiteSpace(d.Product))?.Product ?? "";
        string maker = cands.FirstOrDefault(d => !string.IsNullOrWhiteSpace(d.Manufacturer))?.Manufacturer ?? "";
        if (cands.Count > 0 && product.Length == 0 && userName == null && DeviceNameResolver.IsGeneric(cachedModel) && DeviceNameResolver.IsGeneric(dev.Name))
            (product, maker) = HidEnumerator.ReadStrings(cands[0].Path);

        string productGuess = !string.IsNullOrWhiteSpace(product) ? product : (dev.NameIsCustom ? "" : dev.Name);
        string name = DeviceNameResolver.Resolve(userName, cachedModel, productGuess, maker, dev.Vid, dev.Pid);

        if (cands.Count == 0)
        {
            _fastIfaces.TryRemove(devKey, out _);
            return MakeStatus(dev, name, false, false, proto != null ? "unplugged" : "unknown_proto", "", "未连接");
        }

        var (r, matchedIface) = ProbeBattery(dev, cands, proto, last?.ChannelHint, name);
        if (r is { Ok: true } && proto == null)
            lock (_lock) { _config.Protocols[protoKey] = new ProtocolConfig { Kind = "standard" }; configChanged = true; }

        if (r is { Ok: true } && dev.Vid == LogitechHidppReader.LogitechVid && DeviceNameResolver.NeedsProtocolProbe(userName, cachedModel, productGuess) && ShouldProbeModel(devKey))
        {
            foreach (var iface in cands)
            {
                if (LogitechHidppReader.TryGetDeviceName(iface) is not { Length: > 0 } model) continue;
                lock (_lock) { _config.Names[devKey] = model; }
                name = model; configChanged = true; break;
            }
        }

        var cacheList = dev.Vid == LogitechHidppReader.LogitechVid
            ? cands.Where(LogitechHidppReader.IsHidppInterface).ToList()
            : (matchedIface != null ? [matchedIface] : cands.Where(AtkDragonflyReader.IsCandidate).Take(1).ToList());
        if (cacheList.Count > 0) _fastIfaces[devKey] = cacheList;

        if (r is { Ok: true, Level: int lv })
        {
            r.Name = name; r.Vid = dev.Vid; r.Pid = dev.Pid; r.Present = true;
            r.Category = DeviceNameResolver.InferCategory(name);
            lock (_lock)
            {
                _config.Last[devKey] = new LastKnownReading
                {
                    Level = lv, Ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Name = name, Source = r.Source, Status = r.Status,
                    Vid = dev.Vid, Pid = dev.Pid, UsagePage = (matchedIface ?? cands.FirstOrDefault(d => d.UsagePage >= 0xFF00) ?? cands[0]).UsagePage,
                    HidKnown = true, ChannelHint = r.ChannelHint ?? last?.ChannelHint
                };
                configChanged = true;
            }
            return r;
        }

        if (proto == null) return MakeStatus(dev, name, false, true, "unknown_proto", "HID 通用", "协议未知，无法读取电量");

        if (last != null)
        {
            var stale = MakeStatus(dev, name, true, true, "asleep", last.Source, $"上次更新 {DateTimeOffset.FromUnixTimeSeconds((long)last.Ts).ToLocalTime():HH:mm} · 设备休眠");
            stale.Level = last.Level; stale.Timestamp = last.Ts; stale.Stale = true;
            return stale;
        }

        bool isLogi = dev.Vid == LogitechHidppReader.LogitechVid;
        return MakeStatus(dev, name, false, true, "asleep",
            isLogi ? "罗技 Lightspeed" : (proto.Kind == "standard" ? "标准 HID 电量" : "抓包协议"),
            isLogi ? "休眠中，请晃动鼠标" : "设备休眠");
    }

    private static (Reading? Reading, HidIface? Matched) ProbeBattery(DeviceConfig dev, List<HidIface> cands, ProtocolConfig? proto, string? hint, string name)
    {
        if (dev.Vid == LogitechHidppReader.LogitechVid) return LogitechHidppReader.TryReadDevice(cands, hint);

        foreach (var iface in cands.Where(AtkDragonflyReader.IsCandidate))
            if (AtkDragonflyReader.TryRead(iface, hint) is { Ok: true, Level: not null } r) return (r, iface);

        foreach (var iface in cands)
            if (iface.FeatureLength > 0)
                try { if (StandardHidReader.TryRead(iface) is { Ok: true, Level: not null } r) return (r, iface); } catch { }

        if (proto is { Kind: not "standard" })
            try { return (CapturedProtocolExecutor.Execute(cands, proto, name) ?? CapturedProtocolExecutor.Listen(cands, proto, 1000, name), null); } catch { }

        return (null, null);
    }

    private static Reading MakeStatus(DeviceConfig dev, string name, bool ok, bool present, string status, string source, string detail) => new()
    {
        Ok = ok, Present = present, Name = name, Status = status, Source = source, Detail = detail,
        Vid = dev.Vid, Pid = dev.Pid, Category = DeviceNameResolver.InferCategory(name)
    };

    public void AddDevice(int vid, int pid, string name)
    {
        lock (_lock)
        {
            if (_config.Devices.Any(d => d.Vid == vid && d.Pid == pid)) return;
            _config.Devices.Add(new DeviceConfig { Vid = vid, Pid = pid, Name = name, NameIsCustom = !DeviceNameResolver.IsGeneric(name) });
            _configRepo.Save(_config);
        }
        RefreshAll(true);
    }

    public void RenameDevice(string deviceKey, string newName)
    {
        lock (_lock)
        {
            var dev = _config.Devices.FirstOrDefault(d => d.DeviceKey == deviceKey);
            if (dev == null) return;
            dev.Name = newName; dev.NameIsCustom = true;
            if (_readings.TryGetValue(deviceKey, out var cur)) { cur.Name = newName; cur.Category = DeviceNameResolver.InferCategory(newName); }
            _configRepo.Save(_config);
        }
    }

    public void RemoveDevice(string deviceKey)
    {
        lock (_lock)
        {
            var dev = _config.Devices.FirstOrDefault(d => d.DeviceKey == deviceKey);
            if (dev == null) return;
            _config.Devices.Remove(dev); _config.Protocols.Remove(dev.ProtocolKey);
            _config.Last.Remove(deviceKey); _config.Names.Remove(deviceKey); _readings.Remove(deviceKey);
            _fastIfaces.TryRemove(deviceKey, out _);
            _configRepo.Save(_config);
        }
    }

    public void SetLowBatteryAlert(bool enabled)
    {
        lock (_lock) { if (_config.LowBatteryAlert == enabled) return; _config.LowBatteryAlert = enabled; _configRepo.Save(_config); }
    }

    public void SaveUserProtocol(int vid, int pid, ProtocolConfig proto)
    {
        lock (_lock) { _config.Protocols[$"{vid:X4}:{pid:X4}"] = proto; _configRepo.Save(_config); }
        RefreshAll(true);
    }

    private bool ShouldProbeModel(string key)
    {
        var now = DateTime.UtcNow;
        if (_modelProbeAt.TryGetValue(key, out var last) && now - last < ModelProbeCooldown) return false;
        _modelProbeAt[key] = now;
        return true;
    }

    private bool AutoDiscoverDevices(List<HidIface> allIfaces)
    {
        bool added = false;
        foreach (var g in allIfaces.Where(d => d.Vid == LogitechHidppReader.LogitechVid).GroupBy(d => d.Pid))
            if (!_config.Devices.Any(d => d.Vid == LogitechHidppReader.LogitechVid && d.Pid == g.Key))
            {
                string prod = HidEnumerator.ReadStrings(g.First().Path).Product;
                _config.Devices.Add(new DeviceConfig { Vid = LogitechHidppReader.LogitechVid, Pid = g.Key, Name = string.IsNullOrWhiteSpace(prod) ? "罗技无线鼠标" : prod });
                _config.Protocols[$"{LogitechHidppReader.LogitechVid:X4}:{g.Key:X4}"] = new ProtocolConfig { Kind = "standard" };
                added = true;
            }

        foreach (var g in allIfaces.Where(d => d.Vid is not (LogitechHidppReader.LogitechVid or 0x045E or 0x06CB or 0x8087) && d.UsagePage >= 0xFF00 && d.OutputLength >= 17).GroupBy(d => (d.Vid, d.Pid)))
            if (!_config.Devices.Any(d => d.Vid == g.Key.Vid && d.Pid == g.Key.Pid))
            {
                var first = g.First();
                string prod = string.IsNullOrWhiteSpace(first.Product) ? HidEnumerator.ReadStrings(first.Path).Product : first.Product;
                if (!AtkDragonflyReader.IsCandidate(first with { Product = prod })) continue;
                _config.Devices.Add(new DeviceConfig { Vid = g.Key.Vid, Pid = g.Key.Pid, Name = string.IsNullOrWhiteSpace(prod) ? "VXE 蜻蜓无线鼠标" : prod });
                _config.Protocols[$"{g.Key.Vid:X4}:{g.Key.Pid:X4}"] = new ProtocolConfig { Kind = "standard" };
                added = true;
            }

        return added;
    }
}
