using Kite.Core.Settings;

namespace Kite.Core.Tests;

public class LegacyImportTests
{
    static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    [Fact]
    public void Import_real_v1_file()
    {
        var s = LegacyImport.FromTauriStore(Fixture("v1-real.json"));
        Assert.Equal(new KiteSettings
        {
            UpdateChannel = "nightly",
            ClipEnabled = true,
            ClipSeconds = 30,
            ClipQuality = "med",
            Volume = 0.37,
            ShowDiagnosticsHud = true,
            Theme = "carbon",
        }, s);
    }

    [Fact]
    public void Import_all_keys()
    {
        var s = LegacyImport.FromTauriStore(Fixture("v1-all-keys.json"));
        Assert.Equal(new KiteSettings
        {
            UpdateChannel = "nightly",
            Theme = "synth",
            Volume = 0.55,
            StreamQuality = "high",
            AudioOnly = true,
            ShowDiagnosticsHud = false,
            MinimizeToTray = true,
            LogVerbose = true,
            ClipEnabled = true,
            ClipSeconds = 60,
            ClipQuality = "high",
            AudioDevice = "Speakers (Realtek)",
            ControllerMappingJson = "{\"version\":1,\"buttons\":{\"a\":\"B\",\"b\":\"A\"}}",
        }, s);
    }

    [Fact]
    public void Import_invalid_values_fall_back()
    {
        Assert.Equal("midnight", LegacyImport.FromTauriStore("""{"kite-theme":"neon"}""").Theme);
        Assert.Equal(0.8, LegacyImport.FromTauriStore("""{"kite-volume":"abc"}""").Volume);
        Assert.Equal(1.0, LegacyImport.FromTauriStore("""{"kite-volume":"7"}""").Volume);
        Assert.Equal(0.0, LegacyImport.FromTauriStore("""{"kite-volume":"-3"}""").Volume);
        Assert.Equal(30, LegacyImport.FromTauriStore("""{"kite-clip-settings":"{\"lengthSec\":45}"}""").ClipSeconds);
        Assert.Equal("auto", LegacyImport.FromTauriStore("""{"kite:stream-quality":"ultra"}""").StreamQuality);
        Assert.Equal("stable", LegacyImport.FromTauriStore("""{"kite:update-channel":"beta"}""").UpdateChannel);
    }

    [Fact]
    public void Hud_follows_channel_when_unset_or_invalid()
    {
        Assert.True(LegacyImport.FromTauriStore("""{"kite:update-channel":"nightly"}""").ShowDiagnosticsHud);
        Assert.False(LegacyImport.FromTauriStore("""{"kite:update-channel":"stable","kite:show-diagnostics-hud":"maybe"}""").ShowDiagnosticsHud);
    }

    [Fact]
    public void Import_survives_corrupt_json() =>
        Assert.Equal(new KiteSettings(), LegacyImport.FromTauriStore("""{"kite-theme":"car"""));

    [Fact]
    public void Import_ignores_non_string_values() =>
        Assert.Equal(0.8, LegacyImport.FromTauriStore("""{"kite-volume":0.5}""").Volume);
}
