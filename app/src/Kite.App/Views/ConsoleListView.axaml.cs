using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Kite.App.Theming;
using Kite.App.ViewModels;

namespace Kite.App.Views;

public partial class ConsoleListView : UserControl
{
    private MainViewModel? _vm;
    private bool _refreshing, _moving;

    public ConsoleListView()
    {
        InitializeComponent();
        Loops.WhileVisible(this);
        // The README's entrance: the hero at once, each row 40 ms later by index (capped at 10 steps).
        HeroCard.DataContextChanged += (_, _) => { if (HeroCard.DataContext is not null) Entrance.Run(HeroCard, 0); };
        OtherList.ContainerPrepared += (_, e) => Entrance.Run(e.Container, e.Index);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.PropertyChanged -= OnVmChanged;
        _vm = DataContext as MainViewModel;
        _refreshing = false;
        if (_vm is not null) _vm.PropertyChanged += OnVmChanged;
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null || _vm.IsRefreshing == _refreshing) return;
        _refreshing = _vm.IsRefreshing;
        if (_refreshing) Dispatcher.UIThread.Post(() => _ = RefreshMotion(), DispatcherPriority.Background); // after layout: the list may only just have become visible
    }

    /// <summary>
    /// The refresh motion, both over 1.1 s and each run to its end even if the refresh finishes sooner: the icon turns once,
    /// and an Accent 8% band, 30% of the body wide, crosses the body left to right. Not under reduced motion.
    /// A failure is logged, never thrown: this runs from a posted callback.
    /// </summary>
    private async Task RefreshMotion()
    {
        if (Motion.Reduced || _moving || Body.Bounds.Width <= 0) return;
        _moving = true;
        try
        {
            var width = Body.Bounds.Width;
            SweepBand.Width = width * 0.3;
            SweepHost.IsVisible = true;
            await Task.WhenAll(
                Turn(RefreshIcon, new Setter(RotateTransform.AngleProperty, 0.0), new Setter(RotateTransform.AngleProperty, 360.0)),
                Turn(SweepBand, new Setter(TranslateTransform.XProperty, -width * 0.3), new Setter(TranslateTransform.XProperty, width)));
        }
        catch (Exception e)
        {
            Program.Log.Error("console list refresh motion failed", e);
        }
        finally
        {
            SweepHost.IsVisible = false;
            _moving = false;
        }
    }

    private static Task Turn(Animatable target, Setter from, Setter to) => new Animation
    {
        Duration = TimeSpan.FromMilliseconds(1100),
        Easing = new CubicEaseInOut(),
        FillMode = FillMode.Forward,
        Children =
        {
            new KeyFrame { Cue = new Cue(0), Setters = { from } },
            new KeyFrame { Cue = new Cue(1), Setters = { to } },
        },
    }.RunAsync(target);
}
