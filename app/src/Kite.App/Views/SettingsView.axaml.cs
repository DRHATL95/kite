using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kite.App.Theming;

namespace Kite.App.Views;

public partial class SettingsView : UserControl
{
    /// <summary>The nav item's Phosphor glyph, by its label (README "Icons").</summary>
    public static readonly FuncValueConverter<string?, string> NavIcon = new(label => label switch
    {
        "General" => "sliders-horizontal-duotone",
        "Stream" => "monitor-play-duotone",
        "Controller" => "game-controller-duotone",
        "About" => "info-duotone",
        _ => "pulse-duotone",
    });

    /// <summary>A remap group's Phosphor glyph, by its name (README "Icons").</summary>
    public static readonly FuncValueConverter<string?, string> GroupIcon = new(name => name switch
    {
        "Face Buttons" => "circles-four-duotone",
        "Bumpers & Triggers" => "arrows-in-line-vertical-duotone",
        "D-Pad" => "plus-duotone",
        "System" => "list-duotone",
        _ => "joystick-duotone", // Left Stick, Right Stick
    });

    private readonly List<Visual> _watched = [];
    private bool _pending;

    public SettingsView()
    {
        InitializeComponent();
        // README "Motion": settings rows rise 300 ms, 40 ms apart, each time a page comes into view and when Settings itself opens.
        foreach (var page in Pages) page.PropertyChanged += OnVisibleChanged;
        // The first time the groups are built (their containers don't exist yet when the page appears).
        RemapList.ContainerPrepared += (_, e) => Entrance.Run(e.Container, e.Index + 1, 300);
    }

    private Panel[] Pages => [GeneralPage, StreamPage, ControllerPage, AboutPage, DiagnosticsPage];

    // MainWindow keeps this view in the tree and hides it by an ancestor's IsVisible: watch every ancestor, not just the view.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        foreach (var v in this.GetSelfAndVisualAncestors()) { v.PropertyChanged += OnVisibleChanged; _watched.Add(v); }
        Schedule();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        foreach (var v in _watched) v.PropertyChanged -= OnVisibleChanged;
        _watched.Clear();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnVisibleChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty) Schedule();
    }

    // One play per burst of visibility changes, after layout.
    private void Schedule()
    {
        if (_pending) return;
        _pending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _pending = false;
            foreach (var page in Pages.Where(p => p.IsEffectivelyVisible)) Play(page);
        }, DispatcherPriority.Loaded);
    }

    private void Play(Panel page)
    {
        if (page == ControllerPage)
        {
            Entrance.Run(RemapHeader, 0, 300);
            for (var i = 0; i < RemapList.ItemCount; i++)
                if (RemapList.ContainerFromIndex(i) is { } group) Entrance.Run(group, i + 1, 300);
            return;
        }
        var n = 0;
        foreach (var row in page.Children)
            if (row.IsVisible) Entrance.Run(row, n++, 300);
    }
}
