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
        ["Bg", "Bg2", "Surface", "Surface2", "Border", "Text", "TextDim", "Accent", "Accent2", "OnAccent", "AccentPress", "Warn", "Bad", "Glow", "GridLine"];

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
        d["AccentTint"] = new SolidColorBrush(C("Accent"), 0.16); // 1.x's color-mix(accent 16%, transparent): the on chip

        // 1.x's body::before: Bg→Bg2 wash, a top Glow and the 34 px GridLine grid (no grain).
        d["AtmosphereWash"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(C("Bg"), 0), new GradientStop(C("Bg2"), 1) },
        };
        var glow = C("Glow");
        d["AtmosphereGlow"] = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, -0.12, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, -0.12, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(1.25, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.85, RelativeUnit.Relative),
            GradientStops = { new GradientStop(glow, 0), new GradientStop(Color.FromArgb(0, glow.R, glow.G, glow.B), 0.58) },
        };
        var line = new SolidColorBrush(C("GridLine"));
        d["AtmosphereGrid"] = new DrawingBrush(new DrawingGroup
        {
            Children =
            {
                new GeometryDrawing { Brush = Brushes.Transparent, Geometry = new RectangleGeometry(new Rect(0, 0, 34, 34)) },
                new GeometryDrawing { Brush = line, Geometry = new RectangleGeometry(new Rect(0, 0, 34, 1)) },
                new GeometryDrawing { Brush = line, Geometry = new RectangleGeometry(new Rect(0, 0, 1, 34)) },
            },
        })
        {
            TileMode = TileMode.Tile,
            Stretch = Stretch.None,
            AlignmentX = AlignmentX.Left,
            AlignmentY = AlignmentY.Top,
            DestinationRect = new RelativeRect(0, 0, 34, 34, RelativeUnit.Absolute),
        };
        return d;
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
