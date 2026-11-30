namespace Kite.Core.Consoles;

public enum PowerTone { Success, Danger, Warn }

/// <summary>Console display rules, ported from the 1.x consoleArt.ts / ConsoleList.svelte.</summary>
public static class ConsolePresentation
{
    public static string TypeLabel(string consoleType) => consoleType switch
    {
        "XboxSeriesX" => "Xbox Series X",
        "XboxSeriesS" => "Xbox Series S",
        "XboxOne" => "Xbox One",
        "XboxOneS" => "Xbox One S",
        "XboxOneX" => "Xbox One X",
        _ => consoleType,
    };

    public static string PowerBadge(string powerState) =>
        IsOn(powerState) ? "ON" : IsOff(powerState) ? "OFFLINE" : "STANDBY";

    public static string StatusLine(string powerState) =>
        IsOn(powerState) ? "ready to stream" : IsOff(powerState) ? "offline" : "asleep — wakes on connect";

    public static PowerTone Tone(string powerState) =>
        IsOn(powerState) ? PowerTone.Success : IsOff(powerState) ? PowerTone.Danger : PowerTone.Warn;

    /// <summary>Only a fully Off console is unreachable; unknown states fail open.</summary>
    public static bool IsConnectable(string powerState) => !IsOff(powerState);

    private static bool IsOn(string s) => s.Equals("on", StringComparison.OrdinalIgnoreCase);
    private static bool IsOff(string s) => s.Equals("off", StringComparison.OrdinalIgnoreCase);
}
