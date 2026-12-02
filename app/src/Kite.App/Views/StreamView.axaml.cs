using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Kite.App.Theming;
using Kite.App.ViewModels;

namespace Kite.App.Views;

/// <summary>View-only behaviour: auto-hiding the controls pill, the immersive cursor, the HUD entrance, saving the volume on release.</summary>
public partial class StreamView : UserControl
{
    private static readonly Cursor NoCursor = new(StandardCursorType.None);
    private readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromMilliseconds(2500) };
    private StreamViewModel? _vm;

    public StreamView()
    {
        InitializeComponent();
        _hide.Tick += (_, _) =>
        {
            _hide.Stop();
            if (_vm is { AutoHide: true }) _vm.ControlsVisible = false;
        };
        AddHandler(PointerMovedEvent, (_, _) => ShowControls(), RoutingStrategies.Tunnel, handledEventsToo: true);
        Volume.AddHandler(PointerReleasedEvent, (_, _) => _vm?.SaveVolume(), RoutingStrategies.Tunnel, handledEventsToo: true);
        Entrance.WhenShown(HudPanel, () => Entrance.Run(HudPanel, 0, 260));
        foreach (var panel in new Control[] { SplashPanel, AudioPanel, HudPanel }) Loops.WhileVisible(panel); // their loops run only while shown
        // The HUD pill sits beside the controls pill; in a window too narrow for both it rides above it.
        Bar.SizeChanged += (_, _) => PlaceHud();
        HudButton.SizeChanged += (_, _) => PlaceHud();
        SizeChanged += (_, _) => PlaceHud();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.PropertyChanged -= OnVmChanged;
        _vm = DataContext as StreamViewModel;
        if (_vm is not null) _vm.PropertyChanged += OnVmChanged;
        _hide.Stop();
        Apply();
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is "" or nameof(StreamViewModel.IsImmersive) or nameof(StreamViewModel.AutoHide)) Apply();
    }

    private void PlaceHud()
    {
        if (Bar.Bounds.Width == 0 || HudButton.Bounds.Width == 0) return;
        var fits = (Bounds.Width - Bar.Bounds.Width) / 2 >= 16 + HudButton.Bounds.Width + 8;
        HudButton.Margin = new Thickness(0, 0, 16, fits ? 24 : 18 + Bar.Bounds.Height + 8);
    }

    private void ShowControls()
    {
        if (_vm is null) return;
        _vm.ControlsVisible = true;
        _hide.Stop();
        if (_vm.AutoHide) _hide.Start();
    }

    private void Apply()
    {
        var immersive = _vm?.IsImmersive ?? false;
        Video.Cursor = immersive ? NoCursor : null;
        if (_vm is null) return;
        if (!_vm.AutoHide)
        {
            _hide.Stop();
            _vm.ControlsVisible = true;
        }
        else if (_vm.ControlsVisible && !_hide.IsEnabled) _hide.Start();
    }
}
