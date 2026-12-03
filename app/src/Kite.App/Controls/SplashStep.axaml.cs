using Avalonia;
using Avalonia.Controls;
using Kite.App.Theming;
using Kite.Core.Stream;

namespace Kite.App.Controls;

public partial class SplashStep : UserControl
{
    public static readonly StyledProperty<string> LabelProperty = AvaloniaProperty.Register<SplashStep, string>(nameof(Label), "");
    public static readonly StyledProperty<StepState> StateProperty = AvaloniaProperty.Register<SplashStep, StepState>(nameof(State));

    public SplashStep()
    {
        InitializeComponent();
        Loops.WhileVisible(this);
        Apply(State);
    }

    public string Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public StepState State { get => GetValue(StateProperty); set => SetValue(StateProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == StateProperty) Apply(State);
    }

    private void Apply(StepState s)
    {
        PseudoClasses.Set(":done", s == StepState.Done);
        PseudoClasses.Set(":active", s == StepState.Active);
        PseudoClasses.Set(":pending", s == StepState.Pending);
        PseudoClasses.Set(":na", s == StepState.NotApplicable);
        StepIcon.Glyph = s switch { StepState.Done => "check-bold", StepState.Active => "circle-notch-bold", _ => "circle-regular" };
    }
}
