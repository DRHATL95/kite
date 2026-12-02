using System.Runtime.InteropServices;

namespace Kite.Core;

public static class AppPaths
{
    const string LegacyFolder = "io.github.drhatl95.kite";
    // Preview phase: keeps 2.0 data apart from 1.x. Drop the suffix at general release.
    const string DataFolder = "io.github.drhatl95.kite.preview";
    /// <summary>Names the single-instance mutex and pipe (see <see cref="SingleInstance"/>).</summary>
    public const string InstanceName = DataFolder;

    static string BaseDir(OSPlatform os, Func<Environment.SpecialFolder, string> folder) =>
        folder(os == OSPlatform.Windows
            ? Environment.SpecialFolder.ApplicationData
            : Environment.SpecialFolder.LocalApplicationData);

    /// <summary>Where Kite 1.x (Tauri) kept its settings store.</summary>
    public static string LegacySettingsFile(OSPlatform os, Func<Environment.SpecialFolder, string> folder) =>
        Path.Combine(BaseDir(os, folder), LegacyFolder, "settings.json");

    static OSPlatform Current => OperatingSystem.IsWindows() ? OSPlatform.Windows
        : OperatingSystem.IsMacOS() ? OSPlatform.OSX : OSPlatform.Linux;

    public static string DataDir { get; } =
        Path.Combine(BaseDir(Current, f => Environment.GetFolderPath(f, Environment.SpecialFolderOption.DoNotVerify)), DataFolder);

    /// <summary>Window title and tray tooltip. Drop " Preview" with <see cref="DataFolder"/>'s suffix at general release.</summary>
    public const string DisplayName = "Kite Preview";

    /// <summary>Preview builds follow nightly until general release; an explicit "stable" saved in the Preview's own settings is kept.</summary>
    public const string DefaultUpdateChannel = "nightly";

    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string LogDir => Path.Combine(DataDir, "logs");

    public static string LegacyFile =>
        LegacySettingsFile(Current, f => Environment.GetFolderPath(f, Environment.SpecialFolderOption.DoNotVerify));
}
