namespace Kite.Core.Settings;

public static class SettingsRules
{
    static readonly string[] Themes = ["midnight", "carbon", "synth", "ember", "paper"];
    static readonly string[] Qualities = ["auto", "high", "medium", "low"];
    static readonly string[] ClipQualities = ["low", "med", "high"];
    static readonly int[] ClipLengths = [15, 30, 60];
    static readonly string[] Channels = ["stable", "nightly"];

    /// <summary>Every theme id <see cref="Normalize"/> keeps, in 1.x's picker order.</summary>
    public static IReadOnlyList<string> ThemeIds { get; } = Array.AsReadOnly(Themes);

    static string Pick(string? v, string[] allowed, string fallback) => v is not null && allowed.Contains(v) ? v : fallback;

    /// <summary>Repairs every out-of-range or null field to its default.</summary>
    public static KiteSettings Normalize(KiteSettings s) => s with
    {
        Volume = double.IsNaN(s.Volume) ? 0.8 : Math.Clamp(s.Volume, 0, 1),
        ClipSeconds = ClipLengths.Contains(s.ClipSeconds) ? s.ClipSeconds : 30,
        ClipQuality = Pick(s.ClipQuality, ClipQualities, "med"),
        StreamQuality = Pick(s.StreamQuality, Qualities, "auto"),
        Theme = Pick(s.Theme, Themes, "midnight"),
        UpdateChannel = Pick(s.UpdateChannel, Channels, "stable"),
        AudioDevice = s.AudioDevice ?? "",
    };
}
