namespace Kite.Core.Settings;

public sealed record KiteSettings
{
    public string UpdateChannel { get; init; } = "stable";
    public string Theme { get; init; } = "midnight";
    public double Volume { get; init; } = 0.8;
    public string StreamQuality { get; init; } = "auto";
    public bool AudioOnly { get; init; }
    public bool ShowDiagnosticsHud { get; init; }
    public bool MinimizeToTray { get; init; }
    public bool LogVerbose { get; init; }
    public bool ClipEnabled { get; init; }
    public int ClipSeconds { get; init; } = 30;
    public string ClipQuality { get; init; } = "med";
    public string AudioDevice { get; init; } = "";
    public string? ControllerMappingJson { get; init; }
}
