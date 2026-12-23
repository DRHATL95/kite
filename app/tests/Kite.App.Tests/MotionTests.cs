using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kite.App;
using Kite.App.Tests.Render;
using Kite.App.ViewModels;
using Kite.App.Views;

namespace Kite.App.Tests;

[Collection(AvaloniaCollection.Name)]
public sealed class MotionTests
{
    // Each loop's animated value, read six times over ~1.2 s of wall-clock time in a Window with or without reduced motion.
    // A loop that runs gives more than one distinct value; one that is not attached leaves a single, still value.
    private static Dictionary<string, double[]> Loops(Func<StreamViewModel> vm, bool reduced, Func<StreamView, Dictionary<string, Func<double>>> probes) => RenderHost.Run(() =>
    {
        var view = new StreamView();
        var window = new Window { Width = 1024, Height = 680, Content = view, DataContext = vm() };
        if (reduced) window.Classes.Add("reduced-motion");
        try
        {
            window.Show();
            var read = probes(view);
            var seen = read.Keys.ToDictionary(k => k, _ => new List<double>());
            for (var i = 0; i < 60; i++)
            {
                Thread.Sleep(20);
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                if (i % 10 == 9) foreach (var (k, f) in read) seen[k].Add(f());
            }
            return seen.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray());
        }
        finally
        {
            window.Close();
        }
    });

    // glow: the 240 px disc behind the art; led: the console art's LED glow; bar: the sweeping segment; eq1..eq5: the audio meter's bars.
    private static Dictionary<string, Func<double>> ConnectingProbes(StreamView v)
    {
        var glow = v.FindControl<Control>("GlowDisc")!;
        var led = v.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().First(p => p.Classes.Contains("glow") && p.IsEffectivelyVisible);
        var bar = v.FindControl<Control>("BarSweep")!;
        return new()
        {
            ["glow"] = () => glow.Opacity,
            ["glow scale"] = () => ((ScaleTransform)glow.RenderTransform!).ScaleX,
            ["led"] = () => led.Opacity,
            ["bar"] = () => ((TranslateTransform)bar.RenderTransform!).X,
        };
    }

    private static Dictionary<string, Func<double>> MeterProbes(StreamView v) =>
        v.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("eq")).Select((b, i) => (b, i))
            .ToDictionary(x => $"eq{x.i + 1}", x => (Func<double>)(() => ((ScaleTransform)x.b.RenderTransform!).ScaleY));

    [Fact]
    public void Reduced_motion_attaches_no_loops()
    {
        Assert.All(Loops(Fixtures.Connecting, true, ConnectingProbes), kv => Assert.True(kv.Value.Distinct().Count() == 1, $"{kv.Key} moved under reduced motion: {string.Join(", ", kv.Value)}"));
        var meter = Loops(Fixtures.AudioOnly, true, MeterProbes);
        Assert.Equal(5, meter.Count);
        Assert.All(meter, kv => Assert.True(kv.Value.Distinct().Count() == 1, $"{kv.Key} moved under reduced motion: {string.Join(", ", kv.Value)}"));
    }

    [Fact]
    public void Normal_motion_runs_the_connecting_loops()
    {
        Assert.All(Loops(Fixtures.Connecting, false, ConnectingProbes), kv => Assert.True(kv.Value.Distinct().Count() > 1, $"{kv.Key} never moved: {string.Join(", ", kv.Value)}"));
    }

    [Fact]
    public void Audio_panel_led_and_meter_stay_still_during_playback()
    {
        var values = Loops(Fixtures.AudioOnly, false, view =>
        {
            var probes = MeterProbes(view);
            var led = view.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>()
                .First(p => p.Classes.Contains("glow") && p.IsEffectivelyVisible);
            probes.Add("led", () => led.Opacity);
            return probes;
        });
        Assert.Equal(6, values.Count);
        Assert.All(values, kv => Assert.Single(kv.Value.Distinct()));
    }

    [Theory]
    [InlineData("[KDE]\nAnimationDurationFactor=0\n", true)]
    [InlineData("[General]\nColorScheme=Breeze\n\n[KDE]\r\nAnimationDurationFactor=0\r\nwidgetStyle=Breeze\n", true)]
    [InlineData("[KDE]\nAnimationDurationFactor=0.0\n", true)]
    [InlineData("[KDE]\nAnimationDurationFactor=0.5\n", false)]
    [InlineData("[KDE]\nAnimationDurationFactor=1\n", false)]
    [InlineData("[KDE]\nwidgetStyle=Breeze\n", false)]
    [InlineData("[Other]\nAnimationDurationFactor=0\n", false)]
    [InlineData("[KDE]\nSomething=1\n[Other]\nAnimationDurationFactor=0\n", false)]
    [InlineData("", false)]
    public void Kde_reduced_only_for_a_zero_factor_in_the_KDE_section(string text, bool expected) =>
        Assert.Equal(expected, Motion.KdeReduced(text));

    [Theory]
    [InlineData("false\n", true)]
    [InlineData("false", true)]
    [InlineData("true\n", false)]
    [InlineData("", false)]
    [InlineData("\n", false)]
    public void Gnome_reduced_only_when_animations_are_disabled(string output, bool expected) =>
        Assert.Equal(expected, Motion.GnomeReduced(output));

    [Fact]
    public void Kdeglobals_is_under_XDG_CONFIG_HOME_when_it_is_absolute_else_under_home_dot_config()
    {
        Assert.Equal(Path.Combine("/xdg", "kdeglobals"), Motion.KdeGlobalsPath("/xdg", "/home/me"));
        Assert.Equal(Path.Combine("/home/me", ".config", "kdeglobals"), Motion.KdeGlobalsPath(null, "/home/me"));
        Assert.Equal(Path.Combine("/home/me", ".config", "kdeglobals"), Motion.KdeGlobalsPath("", "/home/me"));
        Assert.Equal(Path.Combine("/home/me", ".config", "kdeglobals"), Motion.KdeGlobalsPath("relative/dir", "/home/me")); // the XDG spec: a relative value is ignored
        Assert.Null(Motion.KdeGlobalsPath(null, null));
        Assert.Null(Motion.KdeGlobalsPath("", ""));
    }
}
