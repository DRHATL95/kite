using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Kite.Core.Settings;

namespace Kite.App.Theming;

/// <summary>Themes.axaml: the five palettes, compiled (no asset loader needed, so tests can load it).</summary>
public sealed partial class Themes : ResourceDictionary
{
    public Themes() => AvaloniaXamlLoader.Load(this);
}

/// <summary>A theme as the picker shows it; the swatch is 1.x's <c>themes.ts</c> [bg, surface, accent].</summary>
public sealed record ThemeDef(string Id, string Label, Color Bg, Color Surface, Color Accent);

/// <summary>Swaps the live theme: one merged dictionary of 1.x's tokens plus the Fluent keys they drive.</summary>
public static class ThemeService
{
    public static IReadOnlyList<ThemeDef> Themes { get; } =
    [
        new("midnight", "Midnight", Color.Parse("#080b12"), Color.Parse("#161e2b"), Color.Parse("#36cfe8")),
        new("carbon", "Carbon", Color.Parse("#0c0e0c"), Color.Parse("#1d211d"), Color.Parse("#46cf68")),
        new("synth", "Synthwave", Color.Parse("#120a1f"), Color.Parse("#271843"), Color.Parse("#ff48c4")),
        new("ember", "Ember", Color.Parse("#0d0a07"), Color.Parse("#1f1710"), Color.Parse("#ffa53a")),
        new("paper", "Paper", Color.Parse("#f3efe7"), Color.Parse("#e0d8c8"), Color.Parse("#c1452c")),
    ];

    /// <summary>The themed tokens; each is a <c>{name}Color</c> and a <c>{name}</c> brush.</summary>
    public static IReadOnlyList<string> Tokens { get; } =
        [
            "Bg", "Bg2", "Surface", "Surface2", "SurfaceHover", "Border", "Divider", "Text", "TextBody", "TextDim", "TextFaint",
            "Accent", "AccentLight", "OnAccent", "AccentPress", "Warn", "Bad", "ConsoleLedOff", "Glow", "StageA", "StageB", "MetaSeparator",
        ];

    // Fluent's own keys, so stock controls take the theme instead of Fluent's blue / white.
    static readonly (string Key, string Token)[] FluentColors =
    [
        ("SystemAccentColor", "Accent"),
        ("SystemAccentColorLight1", "Accent"), ("SystemAccentColorLight2", "Accent"), ("SystemAccentColorLight3", "Accent"),
        ("SystemAccentColorDark1", "AccentPress"), ("SystemAccentColorDark2", "AccentPress"), ("SystemAccentColorDark3", "AccentPress"),
    ];

    static readonly (string Key, string Token)[] FluentBrushes =
    [
        ("ButtonBackground", "Surface2"), ("ButtonBackgroundPointerOver", "Border"), ("ButtonBackgroundPressed", "Surface"), ("ButtonBackgroundDisabled", "Surface"),
        ("ButtonForeground", "Text"), ("ButtonForegroundPointerOver", "Text"), ("ButtonForegroundPressed", "TextDim"), ("ButtonForegroundDisabled", "TextDim"),
        ("ButtonBorderBrush", "Border"), ("ButtonBorderBrushPointerOver", "TextDim"), ("ButtonBorderBrushPressed", "Border"), ("ButtonBorderBrushDisabled", "Border"),

        ("TextControlBackground", "Surface"), ("TextControlBackgroundPointerOver", "Surface2"), ("TextControlBackgroundFocused", "Bg"), ("TextControlBackgroundDisabled", "Surface"),
        ("TextControlForeground", "Text"), ("TextControlForegroundPointerOver", "Text"), ("TextControlForegroundFocused", "Text"), ("TextControlForegroundDisabled", "TextDim"),
        ("TextControlBorderBrush", "Border"), ("TextControlBorderBrushPointerOver", "TextDim"), ("TextControlBorderBrushFocused", "Accent"), ("TextControlBorderBrushDisabled", "Border"),
        ("TextControlPlaceholderForeground", "TextDim"), ("TextControlPlaceholderForegroundPointerOver", "TextDim"), ("TextControlPlaceholderForegroundFocused", "TextDim"),
        ("TextControlSelectionHighlightColor", "Accent"),

        ("ComboBoxBackground", "Surface2"), ("ComboBoxBackgroundPointerOver", "Border"), ("ComboBoxBackgroundPressed", "Surface"), ("ComboBoxBackgroundDisabled", "Surface"),
        ("ComboBoxForeground", "Text"), ("ComboBoxForegroundDisabled", "TextDim"), ("ComboBoxPlaceHolderForeground", "TextDim"),
        ("ComboBoxBorderBrush", "Border"), ("ComboBoxBorderBrushPointerOver", "TextDim"), ("ComboBoxBorderBrushPressed", "Border"),
        ("ComboBoxDropDownBackground", "Surface"), ("ComboBoxDropDownBorderBrush", "Border"), ("ComboBoxDropDownGlyphForeground", "TextDim"),
        ("ComboBoxItemForeground", "Text"), ("ComboBoxItemBackgroundPointerOver", "Surface2"), ("ComboBoxItemBackgroundPressed", "Border"),
        ("ComboBoxItemBackgroundSelected", "Surface2"), ("ComboBoxItemBackgroundSelectedPointerOver", "Border"),

        ("ToggleSwitchFillOn", "Accent"), ("ToggleSwitchFillOnPointerOver", "Accent"), ("ToggleSwitchFillOnPressed", "AccentPress"),
        ("ToggleSwitchKnobFillOn", "OnAccent"), ("ToggleSwitchKnobFillOnPointerOver", "OnAccent"), ("ToggleSwitchKnobFillOnPressed", "OnAccent"),
        ("ToggleSwitchFillOff", "Surface"), ("ToggleSwitchFillOffPointerOver", "Surface2"), ("ToggleSwitchStrokeOff", "TextDim"), ("ToggleSwitchStrokeOffPointerOver", "Text"),
        ("ToggleSwitchKnobFillOff", "TextDim"), ("ToggleSwitchKnobFillOffPointerOver", "Text"), ("ToggleSwitchContentForeground", "Text"),

        ("SliderTrackValueFill", "Accent"), ("SliderTrackValueFillPointerOver", "Accent"), ("SliderTrackValueFillPressed", "AccentPress"),
        ("SliderTrackFill", "Border"), ("SliderTrackFillPointerOver", "Border"), ("SliderTrackFillPressed", "Border"),
        ("SliderThumbBackground", "Accent"), ("SliderThumbBackgroundPointerOver", "Accent"), ("SliderThumbBackgroundPressed", "AccentPress"),

        ("ProgressBarForeground", "Accent"), ("ProgressBarBackground", "Surface2"),
        ("ToolTipBackground", "Surface2"), ("ToolTipForeground", "Text"), ("ToolTipBorderBrush", "Border"),
        ("SystemControlFocusVisualPrimaryBrush", "Accent"), ("SystemControlFocusVisualSecondaryBrush", "Bg"),
    ];

    static ResourceDictionary? _palettes;
    static ResourceDictionary? _applied;

    /// <summary>The five palettes from Themes.axaml, keyed by theme id.</summary>
    public static ResourceDictionary Palettes => _palettes ??= new Themes();

    /// <summary>The applied theme id; null until the first <see cref="Apply"/>.</summary>
    public static string? Current { get; private set; }

    public static event Action? Changed;

    public static bool IsKnown(string? id) => id is not null && SettingsRules.ThemeIds.Contains(id);

    /// <summary>The full dictionary for a known theme: colours, brushes, atmosphere and Fluent keys.</summary>
    public static ResourceDictionary Build(string id)
    {
        var palette = (ResourceDictionary)Palettes[id]!;
        Color C(string token) => (Color)palette[token + "Color"]!;
        var d = new ResourceDictionary();
        foreach (var t in Tokens)
        {
            d[t + "Color"] = C(t);
            d[t] = new SolidColorBrush(C(t));
        }
        foreach (var (key, token) in FluentColors) d[key] = C(token);
        foreach (var (key, token) in FluentBrushes) d[key] = new SolidColorBrush(C(token));

        // 2.0's alpha fills (README "Alpha fills").
        foreach (var a in new[] { 6, 10, 12, 14, 20, 40 }) d[$"AccentTint{a:00}"] = new SolidColorBrush(C("Accent"), a / 100.0);
        foreach (var a in new[] { 8, 12, 22 }) d[$"BadTint{a:00}"] = new SolidColorBrush(C("Bad"), a / 100.0);
        d["ChromeStrip"] = new SolidColorBrush(C("Surface"), 0.78);
        d["ChromePill"] = new SolidColorBrush(C("Surface"), 0.85);
        d["ChromeHud"] = new SolidColorBrush(C("Surface"), 0.94);

        // Window backdrop: Bg→Bg2 wash and a top glow (no grid in 2.0).
        d["AtmosphereWash"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(C("Bg"), 0), new GradientStop(C("Bg2"), 1) },
        };
        d["AtmosphereGlow"] = TopGlow(C("Glow"));
        d["AtmosphereGlowBad"] = TopGlow(Color.FromArgb(0x12, C("Bad").R, C("Bad").G, C("Bad").B)); // rgba(Bad, .07)
        // Stream screens: the connecting splash's 240 px disc (Accent to clear, closest-side) and the audio-only screen's glow (60% x 50% at 50% 45%, Accent .07 to clear at 70%).
        d["AccentDisc"] = new RadialGradientBrush
        {
            RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
            GradientStops = { new GradientStop(C("Accent"), 0), new GradientStop(Color.FromArgb(0, C("Accent").R, C("Accent").G, C("Accent").B), 1) },
        };
        d["AtmosphereAudio"] = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.45, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.45, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.6, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.FromArgb(0x12, C("Accent").R, C("Accent").G, C("Accent").B), 0), new GradientStop(Color.FromArgb(0, C("Accent").R, C("Accent").G, C("Accent").B), 0.7) },
        };

        d["StageStripes"] = Stripes(C("StageA"), C("StageB"), 8);
        d["StageStripesSmall"] = Stripes(C("StageA"), C("StageB"), 6);
        d["StageHero"] = HeroStage(C("StageA"), C("StageB"), C("Bg"), C("Surface"), C("Accent"));
        // 3a list: a console row's thumbnail stage (StageB down to the hero stage's end colour) and the refresh sweep's band.
        d["StageThumb"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(C("StageB"), 0), new GradientStop(Lerp(C("Bg"), C("Surface"), 0.16), 1) },
        };
        // A row's Play label: AccentLight (the 3a design) where it reads on Surface2, else Accent (Paper's AccentLight is too pale there).
        d["RowPlayLabel"] = new SolidColorBrush(Contrast(C("AccentLight"), C("Surface2")) >= 4.5 ? C("AccentLight") : C("Accent"));
        // The header's round buttons: Surface2 on a dark theme; on a light one Surface2 is about Bg, so Surface with a Border hairline (a dark theme has no border at all, so its circle is unchanged).
        var light = Luminance(C("Bg")) > 0.5;
        d["RoundFill"] = new SolidColorBrush(C(light ? "Surface" : "Surface2"));
        d["RoundBorder"] = new SolidColorBrush(C("Border"));
        d["RoundBorderThickness"] = new Thickness(light ? 1 : 0);
        // The on-state toggle thumb: Text (the README's) on a dark theme; on a light one near-black Text is heavy on the Accent track, so the light OnAccent.
        d["SwitchThumbOn"] = new SolidColorBrush(C(light ? "OnAccent" : "Text"));
        d["SweepBand"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0, C("Accent").R, C("Accent").G, C("Accent").B), 0),
                new GradientStop(Color.FromArgb(0x14, C("Accent").R, C("Accent").G, C("Accent").B), 0.5), // Accent 8%
                new GradientStop(Color.FromArgb(0, C("Accent").R, C("Accent").G, C("Accent").B), 1),
            },
        };
        return d;
    }

    static RadialGradientBrush TopGlow(Color glow) => new()
    {
        Center = new RelativePoint(0.5, -0.12, RelativeUnit.Relative),
        GradientOrigin = new RelativePoint(0.5, -0.12, RelativeUnit.Relative),
        RadiusX = new RelativeScalar(1.25, RelativeUnit.Relative),
        RadiusY = new RelativeScalar(0.85, RelativeUnit.Relative),
        GradientStops = { new GradientStop(glow, 0), new GradientStop(Color.FromArgb(0, glow.R, glow.G, glow.B), 0.58) },
    };

    /// <summary>CSS repeating-linear-gradient(135deg, a 0 w, b w 2w): bands of <paramref name="band"/> px along the diagonal, repeating.</summary>
    static LinearGradientBrush Stripes(Color a, Color b, double band)
    {
        var step = 2 * band / Math.Sqrt(2); // the gradient vector's x and y, so its length is 2 * band
        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Absolute),
            EndPoint = new RelativePoint(step, step, RelativeUnit.Absolute),
            SpreadMethod = GradientSpreadMethod.Repeat,
            GradientStops = { new GradientStop(a, 0), new GradientStop(a, 0.5), new GradientStop(b, 0.5), new GradientStop(b, 1) },
        };
    }

    static Color Lerp(Color x, Color y, double t) => Color.FromRgb((byte)Math.Round(x.R + (y.R - x.R) * t), (byte)Math.Round(x.G + (y.G - x.G) * t), (byte)Math.Round(x.B + (y.B - x.B) * t));

    static double Luminance(Color c)
    {
        static double Channel(byte v) { var s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    /// <summary>WCAG contrast ratio.</summary>
    static double Contrast(Color a, Color b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    /// <summary>The 3a hero stage as one brush: vertical StageB→StageA (70%)→a darker end, a faint accent glow and a floor band over the bottom 34%.</summary>
    static DrawingBrush HeroStage(Color stageA, Color stageB, Color bg, Color surface, Color accent)
    {
        var end = Lerp(bg, surface, 0.16); // Midnight's #090d14 is Bg 16% toward Surface
        var white = Color.FromRgb(255, 255, 255);
        Color Clear(Color c) => Color.FromArgb(0, c.R, c.G, c.B);
        Color Alpha(Color c, double a) => Color.FromArgb((byte)Math.Round(a * 255), c.R, c.G, c.B);
        GeometryDrawing Layer(Rect r, IBrush brush) => new() { Brush = brush, Geometry = new RectangleGeometry(r) };
        var floor = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Alpha(white, 0.015), 0), new GradientStop(Clear(white), 1) },
        };
        return new DrawingBrush(new DrawingGroup
        {
            Children =
            {
                Layer(new Rect(0, 0, 1, 1), new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(stageB, 0), new GradientStop(stageA, 0.7), new GradientStop(end, 1) },
                }),
                Layer(new Rect(0, 0, 1, 1), new RadialGradientBrush
                {
                    Center = new RelativePoint(0.5, 0.45, RelativeUnit.Relative),
                    GradientOrigin = new RelativePoint(0.5, 0.45, RelativeUnit.Relative),
                    RadiusX = new RelativeScalar(0.4, RelativeUnit.Relative),
                    RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(Alpha(accent, 0.06), 0), new GradientStop(Clear(accent), 1) },
                }),
                Layer(new Rect(0, 0.66, 1, 0.34), floor),
                Layer(new Rect(0, 0.66, 1, 0.003), new SolidColorBrush(white, 0.03)),
            },
        })
        {
            Stretch = Stretch.Fill,
        };
    }

    /// <summary>Makes <paramref name="id"/> the live theme; unknown ids are ignored.</summary>
    public static void Apply(string? id)
    {
        if (!IsKnown(id) || Application.Current is not { } app) return;
        var next = Build(id!);
        if (_applied is not null) app.Resources.MergedDictionaries.Remove(_applied);
        app.Resources.MergedDictionaries.Add(next);
        _applied = next;
        app.RequestedThemeVariant = id == "paper" ? ThemeVariant.Light : ThemeVariant.Dark;
        Current = id;
        Changed?.Invoke();
    }
}
