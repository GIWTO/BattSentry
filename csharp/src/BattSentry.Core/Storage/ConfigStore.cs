using System.Text.Json;
using System.Text.Json.Serialization;
using BattSentry.Core.Models;

namespace BattSentry.Core.Storage;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AppConfig))]
[JsonSerializable(typeof(DeviceConfig))]
[JsonSerializable(typeof(ProtocolConfig))]
[JsonSerializable(typeof(LastKnownReading))]
[JsonSerializable(typeof(List<DeviceConfig>))]
[JsonSerializable(typeof(Dictionary<string, ProtocolConfig>))]
[JsonSerializable(typeof(Dictionary<string, LastKnownReading>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
public partial class ConfigContext : JsonSerializerContext;

public sealed class ConfigRepository
{
    private readonly string _configPath;
    private readonly object _lock = new();
    private string? _lastSavedJson;

    public string ConfigPath => _configPath;

    public ConfigRepository(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            _configPath = customPath;
            return;
        }

        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string dir = Path.Combine(appData, "BattSentry");
        Directory.CreateDirectory(dir);
        _configPath = Path.Combine(dir, "config.json");

        // 兼容旧版 BatteryTray 目录：首次迁移只复制不删旧
        try
        {
            if (!File.Exists(_configPath))
            {
                string legacy = Path.Combine(appData, "BatteryTray", "config.json");
                if (File.Exists(legacy)) File.Copy(legacy, _configPath, overwrite: false);
            }
        }
        catch { }
    }

    public AppConfig Load()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_configPath)) return new AppConfig();
                string json = File.ReadAllText(_configPath);
                _lastSavedJson = json;
                return JsonSerializer.Deserialize(json, ConfigContext.Default.AppConfig) ?? new AppConfig();
            }
            catch { return new AppConfig(); }
        }
    }

    public void Save(AppConfig config)
    {
        lock (_lock)
        {
            try
            {
                string json = JsonSerializer.Serialize(config, ConfigContext.Default.AppConfig);
                if (json == _lastSavedJson) return; // 无实质变更跳过落盘

                string? dir = Path.GetDirectoryName(_configPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                string tmp = _configPath + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, _configPath, overwrite: true);
                _lastSavedJson = json;
            }
            catch { }
        }
    }
}
