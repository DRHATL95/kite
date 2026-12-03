namespace Kite.Core.Consoles;

public enum PowerTone { Success, Danger, Warn }

/// <summary>Which console illustration to draw (1.x's ConsoleModelKey).</summary>
public enum ConsoleModel { Generic, SeriesX, SeriesS, One, OneS, OneX }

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

    /// <summary>xHome sends no image, only the type: pick the art from it, generic for anything unknown.</summary>
    public static ConsoleModel Model(string consoleType) => consoleType switch
    {
        "XboxSeriesX" => ConsoleModel.SeriesX,
        "XboxSeriesS" => ConsoleModel.SeriesS,
        "XboxOne" => ConsoleModel.One,
        "XboxOneS" => ConsoleModel.OneS,
        "XboxOneX" => ConsoleModel.OneX,
        _ => ConsoleModel.Generic,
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
