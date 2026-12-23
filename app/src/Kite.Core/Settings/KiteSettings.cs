namespace Kite.Core.Settings;

// set, not init: the JSON source generator passes init-only properties like constructor arguments, so a key
// missing from the file loaded as 0, null or false instead of the default below (Volume 0 is muted). Change values with `with`.
public sealed record KiteSettings
{
    public string UpdateChannel { get; set; } = "stable";
    public string Theme { get; set; } = "midnight";
    public double Volume { get; set; } = 0.8;
    public string StreamQuality { get; set; } = "auto";
    public bool AudioOnly { get; set; }
    public bool ShowDiagnosticsHud { get; set; }
    public bool MinimizeToTray { get; set; }
    public bool LogVerbose { get; set; }
    public bool ClipEnabled { get; set; }
    public bool ClipWhileHidden { get; set; }
    public int ClipSeconds { get; set; } = 30;
    public string ClipQuality { get; set; } = "med";
    public string AudioDevice { get; set; } = "";
    public string? ControllerMappingJson { get; set; }
}
