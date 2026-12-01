using Avalonia.Controls;
using Avalonia.Media;
using Kite.App.Theming;
using Kite.App.Tests.Render;
using Kite.Core.Settings;

namespace Kite.App.Tests;

[Collection(AvaloniaCollection.Name)]
public sealed class ThemeServiceTests
{
    [Fact]
    public void The_switcher_offers_exactly_the_themes_settings_accept()
    {
        Assert.Equal(SettingsRules.ThemeIds, ThemeService.Themes.Select(t => t.Id));
    }

    [Theory]
    [InlineData("midnight", true)]
    [InlineData("paper", true)]
    [InlineData("Paper", false)]
    [InlineData("nope", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_known_ids_are_applied(string? id, bool known)
    {
        Assert.Equal(known, ThemeService.IsKnown(id));
    }

    [Fact]
    public void Every_theme_palette_defines_the_15_tokens_as_colours() => RenderHost.Run(() =>
    {
        var expected = ThemeService.Tokens.Select(t => t + "Color").Order().ToArray();
        Assert.Equal(15, expected.Length);
        foreach (var t in ThemeService.Themes)
        {
            var palette = (ResourceDictionary)ThemeService.Palettes[t.Id]!;
            Assert.Equal(expected, palette.Keys.Cast<string>().Order());
            Assert.All(palette.Values, v => Assert.IsType<Color>(v));
        }
    });

    [Fact]
    public void Every_built_theme_has_the_same_key_set() => RenderHost.Run(() =>
    {
        var keys = ThemeService.Themes.Select(t => ThemeService.Build(t.Id).Keys.Cast<string>().Order().ToArray()).ToList();
        Assert.All(keys, k => Assert.Equal(keys[0], k));
        Assert.Contains("Bg", keys[0]);
        Assert.Contains("BgColor", keys[0]);
        Assert.Contains("SystemAccentColor", keys[0]);
    });

    [Fact]
    public void Built_tokens_carry_the_1x_values() => RenderHost.Run(() =>
    {
        var paper = ThemeService.Build("paper");
        Assert.Equal(Color.Parse("#c1452c"), paper["AccentColor"]);
        Assert.Equal(Color.Parse("#c1452c"), ((ISolidColorBrush)paper["Accent"]!).Color);
        Assert.Equal(Color.Parse("#36cfe8"), ThemeService.Build("midnight")["SystemAccentColor"]);
    });
}
