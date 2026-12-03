using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Kite.App.ViewModels;
using Kite.Core;
using Kite.Core.Stream;

namespace Kite.App;

public partial class MainWindow : Window
{
    private WindowState _beforeFullscreen = WindowState.Normal;
    private MainViewModel? _vm;
    // KeyEventArgs has no repeat flag in 12.2.0: a held app key would re-fire, so track which are down.
    private readonly HashSet<PhysicalKey> _appKeysDown = [];

    public bool QuitRequested { get; set; }

    public MainWindow()
    {
        InitializeComponent();
        // Tunnel, so a key the console takes never also clicks a focused button or moves a slider.
        AddHandler(KeyDownEvent, (_, e) => OnKey(e, true), RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) => OnKey(e, false), RoutingStrategies.Tunnel);
        Deactivated += (_, _) =>
        {
            _appKeysDown.Clear();
            StreamShown()?.ReleaseKeys();
        };
    }

    /// <summary>Fullscreen, or back to the state it was entered from.</summary>
    public void ToggleFullscreen()
    {
        if (WindowState == WindowState.FullScreen) WindowState = _beforeFullscreen;
        else
        {
            _beforeFullscreen = WindowState;
            WindowState = WindowState.FullScreen;
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.PropertyChanged -= OnVmChanged;
        _vm = DataContext as MainViewModel;
        if (_vm is not null) _vm.PropertyChanged += OnVmChanged;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && _vm?.Stream is { } stream)
            stream.IsFullscreen = WindowState == WindowState.FullScreen;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (ClosePolicy.HideToTray(Program.Settings.MinimizeToTray, QuitRequested, e.CloseReason == WindowCloseReason.WindowClosing))
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }

    // The stream screen closed: never leave the window fullscreen behind it.
    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is { IsStream: false } && WindowState == WindowState.FullScreen) WindowState = _beforeFullscreen;
    }

    private StreamViewModel? StreamShown() => _vm is { IsStream: true, Stream: { } stream } ? stream : null;

    private void OnKey(KeyEventArgs e, bool down)
    {
        try
        {
            if (!down) _appKeysDown.Remove(e.PhysicalKey);
            // Settings is never open over a stream; its Esc only closes it, or first an open dropdown
            // (left unhandled so the ComboBox closes it).
            if (down && e.Key == Key.Escape && _vm is { SettingsOpen: true })
            {
                if (e.Source is ILogical source && source.FindLogicalAncestorOfType<ComboBox>(includeSelf: true) is { IsDropDownOpen: true })
                    return;
                _vm.CloseSettings();
                e.Handled = true;
                return;
            }
            if (StreamShown() is not { } stream) return;
            var key = e.PhysicalKey.ToString();
            if (KeyMap.IsAppKey(key)) // never forwarded
            {
                if (!down) return;
                if (!_appKeysDown.Add(e.PhysicalKey)) return; // auto-repeat
                if (key == "Escape")
                {
                    if (stream.IsImmersive) stream.IsImmersive = false;
                    else if (WindowState == WindowState.FullScreen) ToggleFullscreen();
                }
                else if (key == "F11") ToggleFullscreen();
                else stream.ToggleHud();
                return;
            }
            if (stream.Key(key, down)) e.Handled = true;
        }
        catch (Exception ex)
        {
            Program.Log.Error("key handling failed", ex);
        }
    }
}
