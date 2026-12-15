using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Kite.App.Theming;
using Kite.Core.Consoles;

namespace Kite.App.Controls;

/// <summary>The console illustration for <see cref="Model"/> with its power LED shown for <see cref="Tone"/>; size it with Width/Height.</summary>
public partial class ConsoleArt : UserControl
{
    public static readonly StyledProperty<ConsoleModel> ModelProperty =
        AvaloniaProperty.Register<ConsoleArt, ConsoleModel>(nameof(Model));

    public static readonly StyledProperty<PowerTone> ToneProperty =
        AvaloniaProperty.Register<ConsoleArt, PowerTone>(nameof(Tone), PowerTone.Success);

    public ConsoleModel Model
    {
        get => GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    /// <summary>Success is On (Accent LED, pulse), Warn is Standby (Warn LED, breathe), Danger is Off (unlit).</summary>
    public PowerTone Tone
    {
        get => GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    public ConsoleArt()
    {
        InitializeComponent();
        XDots.Data = Dots(new Rect(37.2, 6.8, 25.6, 4.6), 2.4, 0.6);
        SDots.Data = Dots(new Rect(23, 40, 30, 30), 2.6, 0.65); // the Series S vent's lighter dots
        Loops.WhileVisible(this);
        Show();
        ShowTone();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ModelProperty) Show();
        else if (change.Property == ToneProperty) ShowTone();
    }

    /// <summary>A grid of dots filling <paramref name="area"/> from its top-left corner: one of radius <paramref name="radius"/> at the centre of each <paramref name="cell"/> square.</summary>
    internal static GeometryGroup Dots(Rect area, double cell, double radius)
    {
        var dots = new GeometryGroup { FillRule = FillRule.NonZero };
        for (var y = area.Y + cell / 2; y - radius < area.Bottom; y += cell)
            for (var x = area.X + cell / 2; x - radius < area.Right; x += cell)
                dots.Children.Add(new EllipseGeometry { Center = new Point(x, y), RadiusX = radius, RadiusY = radius });
        return dots;
    }

    private void Show()
    {
        var m = Model;
        SeriesX.IsVisible = m == ConsoleModel.SeriesX;
        SeriesS.IsVisible = m == ConsoleModel.SeriesS;
        One.IsVisible = m == ConsoleModel.One;
        OneS.IsVisible = m == ConsoleModel.OneS;
        OneX.IsVisible = m == ConsoleModel.OneX;
        Generic.IsVisible = m == ConsoleModel.Generic;
    }

    // The styles in ConsoleArt.axaml key on this one class.
    private void ShowTone()
    {
        Stage.Classes.Clear();
        Stage.Classes.Add(Tone switch { PowerTone.Success => "on", PowerTone.Warn => "standby", _ => "off" });
    }
}
