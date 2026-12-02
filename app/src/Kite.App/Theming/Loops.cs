using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Kite.App.Theming;

/// <summary>
/// Looping animations run only while they can be seen. MainWindow keeps every screen in the tree and StreamView keeps its
/// splash, audio and HUD panels, so an infinite style animation would tick on all of them for ever. Each loop's selector is
/// scoped to a <c>.loops</c> ancestor, and this puts that class on a root while it and all its ancestors are visible
/// (Avalonia's own IsEffectivelyVisibleChanged is internal, so it follows IsVisible up the chain).
/// </summary>
internal static class Loops
{
    public static void WhileVisible(Control root)
    {
        var chain = new List<Visual>();
        void Sync() => root.Classes.Set("loops", root.IsAttachedToVisualTree() && root.GetSelfAndVisualAncestors().All(v => v.IsVisible));
        void OnChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Visual.IsVisibleProperty) Sync();
        }
        root.AttachedToVisualTree += (_, _) =>
        {
            chain.AddRange(root.GetSelfAndVisualAncestors());
            foreach (var v in chain) v.PropertyChanged += OnChanged;
            Sync();
        };
        root.DetachedFromVisualTree += (_, _) =>
        {
            foreach (var v in chain) v.PropertyChanged -= OnChanged;
            chain.Clear();
            root.Classes.Set("loops", false);
        };
    }
}
