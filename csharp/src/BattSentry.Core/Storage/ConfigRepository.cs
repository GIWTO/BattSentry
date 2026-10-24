using System.Text.Json;
using BattSentry.Core.Models;

namespace BattSentry.Core.Storage;

public sealed class ConfigRepository
{
    private readonly string _configPath;
    private readonly object _lock = new();

    public ConfigRepository(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            _configPath = customPath;
        }
        else
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string dir = Path.Combine(appData, "BattSentry");
            Directory.CreateDirectory(dir);
            _configPath = Path.Combine(dir, "config.json");

            MigrateLegacyConfig(appData, _configPath);
        }
    }

    /// <summary>
    /// 从旧版 "BatteryTray" 目录迁移配置。
    /// 改名后老用户重新运行不应丢掉已录入的设备、重命名和开关状态。
    /// </summary>
    private static void MigrateLegacyConfig(string appData, string newConfigPath)
    {
        try
        {
            if (File.Exists(newConfigPath)) return;

            string legacyPath = Path.Combine(appData, "BatteryTray", "config.json");
            if (!File.Exists(legacyPath)) return;

            // 只复制不删除，旧目录留作用户自己的备份
            File.Copy(legacyPath, newConfigPath, overwrite: false);
        }
        catch
        {
            // 迁移失败退回默认配置，不能影响启动
        }
    }

    public string ConfigPath => _configPath;

    public AppConfig Load()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_configPath))
                {
                    return new AppConfig();
                }

                string json = File.ReadAllText(_configPath);
                var config = JsonSerializer.Deserialize(json, ConfigContext.Default.AppConfig);
                return config ?? new AppConfig();
            }
            catch
            {
                return new AppConfig();
            }
        }
    }

    public void Save(AppConfig config)
    {
        lock (_lock)
        {
            try
            {
                string dir = Path.GetDirectoryName(_configPath)!;
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string json = JsonSerializer.Serialize(config, ConfigContext.Default.AppConfig);
                string tempPath = _configPath + ".tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, _configPath, overwrite: true);
            }
            catch
            {
                // 忽略配置写入时的临时失败，防止崩溃
            }
        }
    }
}
