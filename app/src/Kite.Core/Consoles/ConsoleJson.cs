using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kite.Core.Consoles;

/// <summary>Parses libkite's <c>Consoles</c> event text: one JSON array of xHome consoles.</summary>
public static class ConsoleJson
{
    /// <summary>
    /// False on malformed JSON or a non-array root. Elements that are not objects, or whose
    /// fields have the wrong JSON type, are skipped; missing or null fields default
    /// (<c>""</c> / <c>false</c>). Never throws.
    /// </summary>
    public static bool TryParse(string json, out IReadOnlyList<XboxConsole> consoles)
    {
        consoles = [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return false;

            var list = new List<XboxConsole>();
            foreach (var element in doc.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object) continue;
                Raw? raw;
                try { raw = element.Deserialize(ConsoleJsonContext.Default.Raw); }
                catch (JsonException) { continue; }
                if (raw is null) continue;
                list.Add(new XboxConsole(
                    raw.ServerId ?? "", raw.DeviceName ?? "", raw.ConsoleType ?? "",
                    raw.PowerState ?? "", raw.IsDevKit ?? false, raw.PlayPath ?? ""));
            }
            consoles = list;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (ArgumentNullException)
        {
            return false;
        }
    }

    internal sealed record Raw(
        string? ServerId, string? DeviceName, string? ConsoleType,
        string? PowerState, bool? IsDevKit, string? PlayPath);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ConsoleJson.Raw))]
internal sealed partial class ConsoleJsonContext : JsonSerializerContext;
