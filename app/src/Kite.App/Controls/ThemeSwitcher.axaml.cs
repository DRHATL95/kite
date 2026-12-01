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

    /// <summary>"chips" (swatch + label) or "dots" (swatch only).</summary>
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
        Options.ItemSpacing = Options.LineSpacing = dots ? 12 : 8;
        Options.HorizontalAlignment = dots ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        foreach (var t in ThemeService.Themes)
        {
            var swatch = Swatch(t, dots ? 22 : 18);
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
    private static Control Swatch(ThemeDef t, double size) => new Border
    {
        Classes = { "ring-outer" },
        BorderThickness = new Thickness(2),
        CornerRadius = new CornerRadius(999),
        Child = new Border
        {
            Classes = { "ring-inner" },
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(999),
            Child = new Ellipse
            {
                Width = size,
                Height = size,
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
