using Avalonia;
using Avalonia.Controls;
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
