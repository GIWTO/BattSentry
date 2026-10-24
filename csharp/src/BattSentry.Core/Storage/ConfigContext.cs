using System.Text.Json.Serialization;
using BattSentry.Core.Models;

namespace BattSentry.Core.Storage;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AppConfig))]
[JsonSerializable(typeof(DeviceConfig))]
[JsonSerializable(typeof(ProtocolConfig))]
[JsonSerializable(typeof(LastKnownReading))]
[JsonSerializable(typeof(List<DeviceConfig>))]
[JsonSerializable(typeof(Dictionary<string, ProtocolConfig>))]
[JsonSerializable(typeof(Dictionary<string, LastKnownReading>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
public partial class ConfigContext : JsonSerializerContext
{
}
