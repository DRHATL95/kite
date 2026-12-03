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

    static readonly string[] Tokens22 =
    [
        "Bg", "Bg2", "Surface", "Surface2", "SurfaceHover", "Border", "Divider", "Text", "TextBody", "TextDim", "TextFaint",
        "Accent", "AccentLight", "OnAccent", "AccentPress", "Warn", "Bad", "ConsoleLedOff", "Glow", "StageA", "StageB", "MetaSeparator",
    ];

    static Color Token(string theme, string token) => (Color)((ResourceDictionary)ThemeService.Palettes[theme]!)[token + "Color"]!;

    static double Lum(Color c)
    {
        static double F(byte v) { var x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        return 0.2126 * F(c.R) + 0.7152 * F(c.G) + 0.0722 * F(c.B);
    }

    static double Contrast(Color a, Color b)
    {
        var (hi, lo) = (Math.Max(Lum(a), Lum(b)), Math.Min(Lum(a), Lum(b)));
        return (hi + 0.05) / (lo + 0.05);
    }

    static bool Near(Color a, Color b, int tol = 2) =>
        Math.Abs(a.R - b.R) <= tol && Math.Abs(a.G - b.G) <= tol && Math.Abs(a.B - b.B) <= tol;

    static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    [Fact]
    public void Every_theme_palette_defines_the_21_tokens_as_colours() => RenderHost.Run(() =>
    {
        Assert.Equal(Tokens22.Order(), ThemeService.Tokens.Order());
        var expected = Tokens22.Select(t => t + "Color").Order().ToArray();
        Assert.Equal(22, expected.Length);
        foreach (var t in ThemeService.Themes)
        {
            var palette = (ResourceDictionary)ThemeService.Palettes[t.Id]!;
            Assert.Equal(expected, palette.Keys.Cast<string>().Order());
            Assert.All(palette.Values, v => Assert.IsType<Color>(v));
        }
    });

    [Fact]
    public void Midnight_uses_the_handoff_values() => RenderHost.Run(() =>
    {
        Assert.Equal(Color.Parse("#1d2738"), Token("midnight", "SurfaceHover"));
        Assert.Equal(Color.Parse("#1d2738"), Token("midnight", "Divider"));
        Assert.Equal(Color.Parse("#c3ccd9"), Token("midnight", "TextBody"));
        Assert.Equal(Color.Parse("#5d6a80"), Token("midnight", "TextFaint"));
        Assert.Equal(Color.Parse("#86e2f1"), Token("midnight", "AccentLight"));
        Assert.Equal(Color.Parse("#3a4150"), Token("midnight", "ConsoleLedOff"));
        Assert.Equal(Color.Parse("#0b1018"), Token("midnight", "StageA"));
        Assert.Equal(Color.Parse("#0e141e"), Token("midnight", "StageB"));
        Assert.Equal(Color.Parse("#3a4558"), Token("midnight", "MetaSeparator")); // the " / " between a row's state and type
    });

    [Fact]
    public void Derived_tokens_follow_the_handoff_rules() => RenderHost.Run(() =>
    {
        // README: AccentLight is Accent mixed 55% with white (CSS color-mix: 55% accent, 45% white); faint sits between TextDim and Border,
        // at the midpoint or nudged toward TextDim in 0.05 steps until it reads (see Paper_faint_text_is_readable and Themes.axaml).
        foreach (var t in ThemeService.Themes.Where(t => t.Id != "midnight"))
        {
            Assert.True(Near(Token(t.Id, "AccentLight"), Mix(Token(t.Id, "Accent"), Colors.White, 0.45)), $"{t.Id} AccentLight");
            var dim = Token(t.Id, "TextDim");
            var border = Token(t.Id, "Border");
            var faint = Token(t.Id, "TextFaint");
            Assert.True(new[] { 0.5, 0.45, 0.4, 0.35, 0.3 }.Any(k => Near(faint, Mix(dim, border, k))), $"{t.Id} TextFaint");
            Assert.True(Near(Token(t.Id, "MetaSeparator"), Mix(border, dim, 0.22)), $"{t.Id} MetaSeparator"); // Border mixed 22% toward TextDim (Midnight's #3a4558 is ~22.5%)
        }
    });

    [Fact]
    public void Paper_faint_text_is_readable() => RenderHost.Run(() =>
    {
        foreach (var t in ThemeService.Themes)
            Assert.True(Contrast(Token(t.Id, "TextFaint"), Token(t.Id, "Surface")) >= 3.0, $"{t.Id} TextFaint on Surface");
    });

    [Fact]
    public void Built_themes_carry_the_derived_brushes_and_no_grid() => RenderHost.Run(() =>
    {
        foreach (var t in ThemeService.Themes)
        {
            var d = ThemeService.Build(t.Id);
            Assert.False(d.ContainsKey("AtmosphereGrid"));
            Assert.False(d.ContainsKey("GridLine"));
            foreach (var k in new[] { "AccentTint06", "AccentTint10", "AccentTint12", "AccentTint14", "AccentTint20", "AccentTint40", "BadTint08", "BadTint12", "BadTint22", "ChromeStrip", "ChromePill", "ChromeHud", "StageStripes", "StageStripesSmall", "StageHero", "StageThumb", "SweepBand", "RowPlayLabel", "AtmosphereGlowBad", "RoundFill", "RoundBorder", "RoundBorderThickness", "SwitchThumbOn" })
                Assert.True(d.ContainsKey(k), $"{t.Id} {k}");
            Assert.Equal(0.78, ((ISolidColorBrush)d["ChromeStrip"]!).Opacity, 2);
            Assert.Equal(Token(t.Id, "Surface"), ((ISolidColorBrush)d["ChromeStrip"]!).Color);
            Assert.Equal(Token(t.Id, "Bad"), ((ISolidColorBrush)d["BadTint22"]!).Color);
            Assert.Equal(0.22, ((ISolidColorBrush)d["BadTint22"]!).Opacity, 2);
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
