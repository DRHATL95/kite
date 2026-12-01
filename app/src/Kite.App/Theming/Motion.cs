using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Kite.App;

/// <summary>
/// Whether the user wants reduced motion, read once at startup. When it is on, no looping animation runs
/// (they are declared under <c>:not(.reduced-motion)</c> or attached in code only when <c>!Motion.Reduced</c>)
/// and entrances are plain fades. Reading the OS setting never fails startup: any error counts as "not reduced".
/// </summary>
public static class Motion
{
    public static bool Reduced { get; } = Read();

    private static bool Read()
    {
        if (Environment.GetEnvironmentVariable("KITE_REDUCED_MOTION") == "1") return true;
        try
        {
            if (OperatingSystem.IsWindows()) return ClientAreaAnimationOff();
            if (OperatingSystem.IsLinux()) return LinuxReduced();
        }
        catch (Exception)
        {
            // an unreadable setting is "not reduced"
        }
        return false;
    }

    private static bool LinuxReduced()
    {
        var home = Environment.GetEnvironmentVariable("HOME");
        var kde = home is null ? null : Path.Combine(home, ".config", "kdeglobals");
        if (kde is not null && File.Exists(kde) && KdeReduced(File.ReadAllText(kde))) return true;
        return GnomeReduced(GSettings("get org.gnome.desktop.interface enable-animations"));
    }

    /// <summary><c>gsettings</c>'s stdout, or "" when it is not on PATH, fails or takes over a second.</summary>
    private static string GSettings(string args)
    {
        var onPath = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Any(dir => dir.Length > 0 && File.Exists(Path.Combine(dir, "gsettings")));
        if (!onPath) return "";
        using var p = Process.Start(new ProcessStartInfo("gsettings", args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        });
        if (p is null) return "";
        var output = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(1000))
        {
            p.Kill();
            return "";
        }
        return p.ExitCode == 0 ? output.GetAwaiter().GetResult() : "";
    }

    /// <summary><c>[KDE] AnimationDurationFactor=0</c> in kdeglobals (the Plasma animation-speed slider at its far end).</summary>
    internal static bool KdeReduced(string kdeglobalsText)
    {
        var inKde = false;
        foreach (var raw in kdeglobalsText.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('[')) inKde = line == "[KDE]";
            else if (inKde && line.IndexOf('=') is > 0 and var eq && line[..eq].TrimEnd() == "AnimationDurationFactor")
                return double.TryParse(line[(eq + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var factor) && factor == 0;
        }
        return false;
    }

    /// <summary>The output of <c>gsettings get org.gnome.desktop.interface enable-animations</c>.</summary>
    internal static bool GnomeReduced(string gsettingsOutput) => gsettingsOutput.Trim() == "false";

    private const uint SpiGetClientAreaAnimation = 0x1042;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint param, ref int value, uint winIni);

    /// <summary>SPI_GETCLIENTAREAANIMATION false: "Show animations in Windows" is off.</summary>
    private static bool ClientAreaAnimationOff()
    {
        var on = 1;
        return SystemParametersInfo(SpiGetClientAreaAnimation, 0, ref on, 0) && on == 0;
    }
}
