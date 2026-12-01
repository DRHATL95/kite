using Kite.Core.Settings;

namespace Kite.Core.Tests;

public sealed class SettingsRulesTests
{
    [Theory]
    [InlineData(-1.0, 0.0)]
    [InlineData(2.0, 1.0)]
    [InlineData(0.4, 0.4)]
    [InlineData(double.NaN, 0.8)]
    public void Normalize_repairs_every_field_volume(double input, double expected) =>
        Assert.Equal(expected, SettingsRules.Normalize(new KiteSettings { Volume = input }).Volume);

    [Theory]
    [InlineData(7, 30)]
    [InlineData(15, 15)]
    [InlineData(60, 60)]
    public void Normalize_repairs_every_field_clip_seconds(int input, int expected) =>
        Assert.Equal(expected, SettingsRules.Normalize(new KiteSettings { ClipSeconds = input }).ClipSeconds);

    [Theory]
    [InlineData("bogus", "med")]
    [InlineData(null, "med")]
    [InlineData("high", "high")]
    public void Normalize_repairs_every_field_clip_quality(string? input, string expected) =>
        Assert.Equal(expected, SettingsRules.Normalize(new KiteSettings { ClipQuality = input! }).ClipQuality);

    [Theory]
    [InlineData("bogus", "auto")]
    [InlineData(null, "auto")]
    [InlineData("low", "low")]
    public void Normalize_repairs_every_field_stream_quality(string? input, string expected) =>
        Assert.Equal(expected, SettingsRules.Normalize(new KiteSettings { StreamQuality = input! }).StreamQuality);

    [Theory]
    [InlineData("bogus", "midnight")]
    [InlineData(null, "midnight")]
    [InlineData("paper", "paper")]
    public void Normalize_repairs_every_field_theme(string? input, string expected) =>
        Assert.Equal(expected, SettingsRules.Normalize(new KiteSettings { Theme = input! }).Theme);

    [Theory]
    [InlineData("beta", "stable")]
    [InlineData(null, "stable")]
    [InlineData("nightly", "nightly")]
    public void Normalize_repairs_every_field_channel(string? input, string expected) =>
        Assert.Equal(expected, SettingsRules.Normalize(new KiteSettings { UpdateChannel = input! }).UpdateChannel);

    [Fact]
    public void Normalize_nulls_other_strings_to_defaults() =>
        Assert.Equal("", SettingsRules.Normalize(new KiteSettings { AudioDevice = null! }).AudioDevice);

    [Fact]
    public void Unknown_theme_id_is_ignored() =>
        Assert.Equal("midnight", SettingsRules.Normalize(new KiteSettings { Theme = "neon" }).Theme);
}
