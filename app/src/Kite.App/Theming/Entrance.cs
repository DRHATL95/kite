using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace Kite.App.Theming;

/// <summary>The README's entrance: opacity 0 to 1 and translateY 6 to 0 over <c>ms</c> (380 by default) ease-out, <c>index</c> x 40 ms late (at most 10 steps). Reduced motion: the fade alone.</summary>
internal static class Entrance
{
    public static void Run(Control target, int index, int ms = 380)
    {
        var rise = !Motion.Reduced;
        if (rise) target.RenderTransform = new TranslateTransform();
        KeyFrame Frame(double cue, double opacity, double y)
        {
            var frame = new KeyFrame { Cue = new Cue(cue), Setters = { new Setter(Visual.OpacityProperty, opacity) } };
            if (rise) frame.Setters.Add(new Setter(TranslateTransform.YProperty, y));
            return frame;
        }
        var animation = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(ms),
            Delay = TimeSpan.FromMilliseconds(Math.Min(index, 10) * 40),
            Easing = new CubicEaseOut(),
            FillMode = FillMode.Backward,
            Children = { Frame(0, 0, 6), Frame(1, 1, 0) },
        };
        _ = animation.RunAsync(target);
    }

    /// <summary>Runs <paramref name="play"/> each time <paramref name="screen"/> comes into view: when it is attached to a window already visible, and when its IsVisible turns on (MainWindow keeps every screen in the tree).</summary>
    public static void WhenShown(Control screen, Action play)
    {
        screen.AttachedToVisualTree += (_, _) => { if (screen.IsVisible) play(); };
        screen.PropertyChanged += (_, e) => { if (e.Property == Visual.IsVisibleProperty && screen.IsVisible) play(); };
    }
}
