using System.Runtime.InteropServices;
using Kite.Core;

namespace Kite.Core.Tests;

public class LegacySettingsPathTests
{
    [Fact]
    public void Legacy_path_windows_is_roaming_appdata()
    {
        var p = AppPaths.LegacySettingsFile(OSPlatform.Windows,
            f => f == Environment.SpecialFolder.ApplicationData ? @"C:\R" : "wrong");
        Assert.Equal(Path.Combine(@"C:\R", "io.github.drhatl95.kite", "settings.json"), p);
    }

    [Fact]
    public void Legacy_path_linux_is_local_share()
    {
        var p = AppPaths.LegacySettingsFile(OSPlatform.Linux,
            f => f == Environment.SpecialFolder.LocalApplicationData ? "/h/.local/share" : "wrong");
        Assert.Equal(Path.Combine("/h/.local/share", "io.github.drhatl95.kite", "settings.json"), p);
    }

    // At general release 2.0 takes over the 1.x identifier: same settings file, so LegacyImport imports in place.
    [Fact]
    public void Settings_file_is_the_1x_store()
    {
        Assert.Equal(AppPaths.LegacyFile, AppPaths.SettingsFile);
        Assert.Equal("Kite", AppPaths.DisplayName);
    }
}
