using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Kite.App.Controls;

/// <summary>
/// 1.x's glyph set (ui/src/lib/design/Icon.svelte), same 20px grid and geometry. Stroked parts use
/// a 1.75 round-cap mitre-join pen; filled parts are solid at their opacity. Colour is the inherited
/// text foreground, so an icon follows its button's foreground, hover and theme with no binding.
/// </summary>
public sealed class Icon : Control
{
    // (path data, filled, fill opacity)
    private static readonly Dictionary<string, (Geometry G, bool Fill, double Opacity)[]> Glyphs = Build();

    public static readonly StyledProperty<string> GlyphProperty =
        AvaloniaProperty.Register<Icon, string>(nameof(Glyph), "");
    public static readonly StyledProperty<double> SizeProperty =
        AvaloniaProperty.Register<Icon, double>(nameof(Size), 16);

    static Icon()
    {
        AffectsRender<Icon>(GlyphProperty, SizeProperty, TextElement.ForegroundProperty);
        AffectsMeasure<Icon>(SizeProperty);
    }

    public string Glyph
    {
        get => GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    public double Size
    {
        get => GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    public override void Render(DrawingContext context)
    {
        if (!Glyphs.TryGetValue(Glyph, out var parts)) return;
        var brush = GetValue(TextElement.ForegroundProperty);
        if (brush is null) return;
        var s = Size / 20;
        var pen = new Pen(brush, 1.75, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Miter);
        using (context.PushTransform(Matrix.CreateScale(s, s)))
        {
            foreach (var (g, fill, opacity) in parts)
            {
                if (!fill) { context.DrawGeometry(null, pen, g); continue; }
                using (context.PushOpacity(opacity)) context.DrawGeometry(brush, null, g);
            }
        }
    }

    private static Dictionary<string, (Geometry, bool, double)[]> Build()
    {
        static (Geometry, bool, double) S(string d) => (Geometry.Parse(d), false, 1);
        static (Geometry, bool, double) F(string d, double o = 1) => (Geometry.Parse(d), true, o);
        const string Speaker = "M3 7.5 H6 L10.5 4 V16 L6 12.5 H3 Z";
        return new()
        {
            ["volume-off"] = [S(Speaker), S("M13.5 7.5 L18 12 M18 7.5 L13.5 12")],
            ["volume-low"] = [S(Speaker), S("M13.5 7.5 L15.5 10 L13.5 12.5")],
            ["volume-high"] = [S(Speaker), S("M13.5 7.5 L15.5 10 L13.5 12.5"), S("M16 5 L19 10 L16 15")],
            ["eye"] = [S("M1.5 10 L10 4.5 L18.5 10 L10 15.5 Z"), S("M12.25 10 A2.25 2.25 0 1 1 7.75 10 A2.25 2.25 0 1 1 12.25 10")],
            ["eye-off"] = [S("M1.5 10 L10 4.5 L18.5 10 L10 15.5 Z"), S("M3 17 L17 3")],
            ["immersive"] = [S("M2.5 4.5 H17.5 V15.5 H2.5 Z"), F("M10 7.5 L12.5 10 L10 12.5 L7.5 10 Z")],
            ["fullscreen"] = [S("M3 7.5 V3 H7.5 M12.5 3 H17 V7.5 M17 12.5 V17 H12.5 M7.5 17 H3 V12.5")],
            ["fullscreen-exit"] = [S("M7.5 3 V7.5 H3 M17 7.5 H12.5 V3 M12.5 17 V12.5 H17 M3 12.5 H7.5 V17")],
            ["clip"] = [S("M2.5 4.5 H17.5 V15.5 H2.5 Z"), F("M12.5 10 A2.5 2.5 0 1 1 7.5 10 A2.5 2.5 0 1 1 12.5 10")],
            ["power"] = [S("M10 2.5 V9"), S("M6 5 A6.5 6.5 0 1 0 14 5")],
        };
    }
}
