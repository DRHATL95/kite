using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Kite.App.Theming;

namespace Kite.App.Controls;

/// <summary>Live theme picker: a radio group named "Theme"; picking one applies it and saves it.</summary>
public partial class ThemeSwitcher : UserControl
{
    public static readonly StyledProperty<string> VariantProperty =
        AvaloniaProperty.Register<ThemeSwitcher, string>(nameof(Variant), "chips");

    /// <summary>"chips" (swatch + label) or "dots" (swatch only, left-aligned, 10 px between swatches as the README draws it).</summary>
    public string Variant
    {
        get => GetValue(VariantProperty);
        set => SetValue(VariantProperty, value);
    }

    public ThemeSwitcher() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Options.Children.Count == 0) Build();
        ThemeService.Changed += Sync;
        Sync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ThemeService.Changed -= Sync;
        base.OnDetachedFromVisualTree(e);
    }

    private void Build()
    {
        var dots = Variant == "dots";
        Options.ItemSpacing = Options.LineSpacing = dots ? 2 : 8; // dots: each cell carries the 4 px ring, so 2 + 2 x 4 leaves 10 between swatches
        Options.HorizontalAlignment = HorizontalAlignment.Left;
        foreach (var t in ThemeService.Themes)
        {
            var swatch = dots ? Swatch(t, 18, 2, true) : Swatch(t, 22, 0, false); // chips: the README's bare 22 px disc, no ring
            var option = new RadioButton
            {
                Tag = t.Id,
                Content = dots ? swatch : new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children = { swatch, new TextBlock { Text = t.Label } },
                },
            };
            option.Classes.Add("theme-opt");
            if (!dots) option.Classes.Add("chip");
            AutomationProperties.SetName(option, t.Label);
            ToolTip.SetTip(option, t.Label);
            option.Click += (_, _) => Pick(t.Id);
            Options.Children.Add(option);
        }
    }

    private static void Pick(string id)
    {
        ThemeService.Apply(id);
        Program.UpdateSettings(s => s with { Theme = id });
    }

    private void Sync()
    {
        foreach (var option in Options.Children.OfType<RadioButton>())
            option.IsChecked = (string?)option.Tag == ThemeService.Current;
    }

    // 1.x's conic disc: accent, surface, bg in thirds from 12 o'clock, inside the (inactive: clear) double ring.
    private static Control Swatch(ThemeDef t, double size, double ring, bool hairline) => new Border
    {
        Classes = { "ring-outer" },
        BorderThickness = new Thickness(ring),
        CornerRadius = new CornerRadius(999),
        Child = new Border
        {
            Classes = { "ring-inner" },
            BorderThickness = new Thickness(ring),
            CornerRadius = new CornerRadius(999),
            Child = new Ellipse
            {
                Width = size,
                Height = size,
                StrokeThickness = hairline ? 1 : 0,
                Stroke = hairline ? new SolidColorBrush(Color.FromArgb(0x66, 0x80, 0x8D, 0xA3)) : null, // rgba(128,141,163,.4)
                Fill = new ConicGradientBrush
                {
                    GradientStops =
                    {
                        new GradientStop(t.Accent, 0), new GradientStop(t.Accent, 1 / 3.0),
                        new GradientStop(t.Surface, 1 / 3.0), new GradientStop(t.Surface, 2 / 3.0),
                        new GradientStop(t.Bg, 2 / 3.0), new GradientStop(t.Bg, 1),
                    },
                },
            },
        },
    };
}
