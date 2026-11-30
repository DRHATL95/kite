using Kite.Core.Settings;

namespace Kite.Core.Tests;

public class LegacyImportTests
{
    static KiteSettings Import(string json) =>
        LegacyImport.TryFromTauriStore(json, out var s) ? s : throw new InvalidOperationException("unparseable");

    static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    [Fact]
    public void Import_real_v1_file()
    {
        var s = Import(Fixture("v1-real.json"));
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
        var s = Import(Fixture("v1-all-keys.json"));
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
        Assert.Equal("midnight", Import("""{"kite-theme":"neon"}""").Theme);
        Assert.Equal(0.8, Import("""{"kite-volume":"abc"}""").Volume);
        Assert.Equal(1.0, Import("""{"kite-volume":"7"}""").Volume);
        Assert.Equal(0.0, Import("""{"kite-volume":"-3"}""").Volume);
        Assert.Equal(30, Import("""{"kite-clip-settings":"{\"lengthSec\":45}"}""").ClipSeconds);
        Assert.Equal("auto", Import("""{"kite:stream-quality":"ultra"}""").StreamQuality);
        Assert.Equal("stable", Import("""{"kite:update-channel":"beta"}""").UpdateChannel);
    }

    [Fact]
    public void Hud_follows_channel_when_unset_or_invalid()
    {
        Assert.True(Import("""{"kite:update-channel":"nightly"}""").ShowDiagnosticsHud);
        Assert.False(Import("""{"kite:update-channel":"stable","kite:show-diagnostics-hud":"maybe"}""").ShowDiagnosticsHud);
    }

    [Fact]
    public void Corrupt_or_non_object_json_is_a_parse_failure()
    {
        Assert.False(LegacyImport.TryFromTauriStore("""{"kite-theme":"car""", out _));
        Assert.False(LegacyImport.TryFromTauriStore("[1,2]", out _));
        Assert.False(LegacyImport.TryFromTauriStore("", out _));
    }

    [Fact]
    public void Import_ignores_non_string_values() =>
        Assert.Equal(0.8, Import("""{"kite-volume":0.5}""").Volume);
}
