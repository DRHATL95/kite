using System.Text.Json.Serialization;

namespace Kite.Core.Settings;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(KiteSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;
