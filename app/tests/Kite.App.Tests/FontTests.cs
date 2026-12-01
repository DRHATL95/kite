using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Kite.App.Tests.Render;

namespace Kite.App.Tests;

[Collection(AvaloniaCollection.Name)]
public sealed class FontTests
{
    private static GlyphTypeface Resolve(FontFamily family, FontWeight weight)
    {
        Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(family, FontStyle.Normal, weight), out var glyph));
        return glyph;
    }

    private static double Width(FontFamily family, FontWeight weight) =>
        new FormattedText("Kite", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(family, FontStyle.Normal, weight), 40, Brushes.White).Width;

    [Fact]
    public void Instrument_Sans_weights_resolve_to_distinct_faces()
    {
        RenderHost.Run(() =>
        {
            var family = (FontFamily)Application.Current!.FindResource("FontSans")!;
            foreach (var (weight, expected) in new[] { (FontWeight.Normal, 400), (FontWeight.Medium, 500), (FontWeight.SemiBold, 600), (FontWeight.Bold, 700) })
            {
                var glyph = Resolve(family, weight);
                // Medium and SemiBold name their RIBBI family "Instrument Sans Medium"; the shared family is the typographic one.
                Assert.Equal("Instrument Sans", glyph.TypographicFamilyName.Length > 0 ? glyph.TypographicFamilyName : glyph.FamilyName);
                Assert.Equal(expected, (int)glyph.Weight);
                Assert.Equal(FontSimulations.None, glyph.FontSimulations);
            }

            Assert.NotEqual(Width(family, FontWeight.Normal), Width(family, FontWeight.SemiBold));
        });
    }
}
