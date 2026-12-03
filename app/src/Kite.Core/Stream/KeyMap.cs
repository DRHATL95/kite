namespace Kite.Core.Stream;

/// <summary>Maps Avalonia <c>PhysicalKey</c> names to the W3C codes libkite expects.</summary>
public static class KeyMap
{
    /// <summary>Letters become <c>KeyA</c>..<c>KeyZ</c>, <c>None</c> becomes null, the rest already match W3C.</summary>
    public static string? ToW3c(string avaloniaPhysicalKey) => avaloniaPhysicalKey switch
    {
        "None" => null,
        [>= 'A' and <= 'Z'] => "Key" + avaloniaPhysicalKey,
        _ => avaloniaPhysicalKey,
    };

    /// <summary>Keys the app handles itself instead of forwarding to the console.</summary>
    public static bool IsAppKey(string avaloniaPhysicalKey) => avaloniaPhysicalKey is "Escape" or "Backquote" or "F11";
}
