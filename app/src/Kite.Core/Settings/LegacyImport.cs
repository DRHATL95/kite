using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;

namespace Kite.Core.Settings;

/// <summary>Maps a Kite 1.x tauri-plugin-store file (flat object of string values) to 2.0 settings.</summary>
public static class LegacyImport
{
    static readonly string[] Qualities = ["auto", "high", "medium", "low"];
    static readonly string[] ClipQualities = ["low", "med", "high"];
    static readonly int[] ClipLengths = [15, 30, 60];

    /// <summary>True when the text is a 1.x store: a JSON object with a "kite…" key (2.0's own keys are PascalCase).</summary>
    public static bool IsTauriStore(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.EnumerateObject().Any(p => p.Name.StartsWith("kite", StringComparison.Ordinal));
        }
        catch (JsonException) { return false; }
    }

    /// <summary>False when the text is not a JSON object (corrupt or half-written); bad values inside a valid object fall back per key.</summary>
    public static bool TryFromTauriStore(string json, [NotNullWhen(true)] out KiteSettings? settings)
    {
        settings = null;
        var map = new Dictionary<string, string>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            foreach (var p in doc.RootElement.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String)
                    map[p.Name] = p.Value.GetString()!;
        }
        catch (JsonException) { return false; }

        string? Get(string k) => map.GetValueOrDefault(k);
        var d = new KiteSettings();

        var channel = Get("kite:update-channel") is "nightly" ? "nightly" : "stable";
        var hud = Get("kite:show-diagnostics-hud") switch
        {
            "true" => true,
            "false" => false,
            _ => channel == "nightly",
        };

        var volume = d.Volume;
        if (double.TryParse(Get("kite-volume"), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            && double.IsFinite(v))
            volume = Math.Clamp(v, 0, 1);

        var (clipEnabled, clipSeconds, clipQuality) = (d.ClipEnabled, d.ClipSeconds, d.ClipQuality);
        if (Get("kite-clip-settings") is { } clip)
        {
            try
            {
                using var c = JsonDocument.Parse(clip);
                var r = c.RootElement;
                if (r.ValueKind == JsonValueKind.Object)
                {
                    clipEnabled = r.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.True;
                    if (r.TryGetProperty("lengthSec", out var l) && l.TryGetInt32(out var n) && ClipLengths.Contains(n))
                        clipSeconds = n;
                    if (r.TryGetProperty("quality", out var q) && q.ValueKind == JsonValueKind.String
                        && ClipQualities.Contains(q.GetString()))
                        clipQuality = q.GetString()!;
                }
            }
            catch (JsonException) { }
        }

        settings = new KiteSettings
        {
            UpdateChannel = channel,
            Theme = Get("kite-theme") is { } t && SettingsRules.ThemeIds.Contains(t) ? t : d.Theme,
            Volume = volume,
            StreamQuality = Get("kite:stream-quality") is { } sq && Qualities.Contains(sq) ? sq : d.StreamQuality,
            AudioOnly = Get("kite:audio-only") == "true",
            ShowDiagnosticsHud = hud,
            MinimizeToTray = Get("kite:minimize-to-tray") == "true",
            LogVerbose = Get("kite:log-verbose") == "true",
            ClipEnabled = clipEnabled,
            ClipSeconds = clipSeconds,
            ClipQuality = clipQuality,
            AudioDevice = Get("kite-audio-output-label") ?? d.AudioDevice,
            ControllerMappingJson = Get("kite:controller-mapping"),
        };
        return true;
    }
}
