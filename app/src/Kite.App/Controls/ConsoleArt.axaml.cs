using Avalonia;
using Avalonia.Controls;
using Kite.Core.Consoles;

namespace Kite.App.Controls;

/// <summary>The console illustration for <see cref="Model"/>; size it with Width/Height.</summary>
public partial class ConsoleArt : UserControl
{
    public static readonly StyledProperty<ConsoleModel> ModelProperty =
        AvaloniaProperty.Register<ConsoleArt, ConsoleModel>(nameof(Model));

    public ConsoleModel Model
    {
        get => GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    public ConsoleArt()
    {
        InitializeComponent();
        Show();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ModelProperty) Show();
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
}
