using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Kite.App.ViewModels;

namespace Kite.App.Views;

/// <summary>View-only behaviour: auto-hiding the controls bar, immersive layout and cursor, saving the volume on release.</summary>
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
        Grid.SetRow(Bar, immersive ? 1 : 2);
        Bar.HorizontalAlignment = immersive ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        Bar.VerticalAlignment = immersive ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
        Bar.Margin = immersive ? new(0, 0, 0, 16) : default;
        Bar.CornerRadius = immersive ? new(8) : default;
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
