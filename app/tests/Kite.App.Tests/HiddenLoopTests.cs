using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Kite.App.Controls;
using Kite.App.Tests.Render;
using Kite.App.Views;
using Kite.Core.Consoles;

namespace Kite.App.Tests;

/// <summary>MainWindow keeps every screen in the tree and toggles IsVisible: a looping animation on a hidden screen must not tick (it would cost frames for nothing), and must resume when the screen comes back.</summary>
[Collection(AvaloniaCollection.Name)]
public sealed class HiddenLoopTests
{
    private sealed record Phases(double[] Shown, double[] Hidden, double[] Back, double[] NeverShown);

    // One screen is shown, hidden, then shown again, ~15 render ticks (~0.3 s) each; a second copy sits in a hidden parent throughout.
    // A visible WaitingView keeps the render clock running: with nothing visibly animating the headless clock stops, and "held still" would prove nothing.
    private static Phases Sample(Func<Control> screen, Func<Control, Control> probe) => RenderHost.Run(() =>
    {
        var toggled = screen();
        var never = screen();
        var host = new Border { Child = toggled };
        var hiddenParent = new Border { IsVisible = false, Child = never };
        var window = new Window { Width = 1024, Height = 680, Content = new StackPanel { Children = { new WaitingView(), host, hiddenParent } }, DataContext = Fixtures.Waiting() };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var (a, b) = (probe(toggled), probe(never));
            double[][] Run()
            {
                var (va, vb) = (new List<double>(), new List<double>());
                for (var i = 0; i < 15; i++)
                {
                    Thread.Sleep(20);
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    va.Add(a.Opacity);
                    vb.Add(b.Opacity);
                }
                return [va.ToArray(), vb.ToArray()];
            }
            var shown = Run();
            host.IsVisible = false;
            Dispatcher.UIThread.RunJobs();
            var hidden = Run();
            host.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            var back = Run();
            return new Phases(shown[0], hidden[0], back[0], hidden[1]);
        }
        finally
        {
            window.Close();
        }
    });

    private static void AssertGated(Phases p)
    {
        string Show(double[] v) => string.Join(", ", v.Select(o => o.ToString("0.000")));
        Assert.True(p.Shown.Distinct().Count() > 1, $"the visible loop never moved: {Show(p.Shown)}");
        Assert.True(p.Hidden.Distinct().Count() == 1, $"the loop ticked while its screen was hidden: {Show(p.Hidden)}");
        Assert.True(p.Back.Distinct().Count() > 1, $"the loop did not resume when its screen came back: {Show(p.Back)}");
        Assert.True(p.NeverShown.Distinct().Count() == 1, $"a loop ticked on a screen that was never shown: {Show(p.NeverShown)}");
    }

    // The probes are found in the logical tree: a screen that was never shown has no visual tree yet.
    [Fact]
    public void A_waiting_dot_loops_only_while_its_screen_is_visible() =>
        AssertGated(Sample(() => new WaitingView(), v => v.GetLogicalDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().First(e => e.Classes.Contains("d2"))));

    [Fact]
    public void A_console_LED_glow_loops_only_while_visible() =>
        AssertGated(Sample(() => new ConsoleArt { Model = ConsoleModel.SeriesX, Tone = PowerTone.Success }, v => v.GetLogicalDescendants().OfType<Avalonia.Controls.Shapes.Path>().First(p => p.Classes.Contains("glow"))));

    // The scope class is "loops", so it can't meet the HUD's `Border.tile.live` value colouring if a loop ever sits in a tile.
    [Fact]
    public void The_loop_scope_class_is_loops_not_live() => RenderHost.Run(() =>
    {
        var art = new ConsoleArt { Model = ConsoleModel.SeriesX, Tone = PowerTone.Success };
        var window = new Window { Width = 400, Height = 400, Content = art };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("loops", art.Classes);
            Assert.DoesNotContain("live", art.Classes);
        }
        finally
        {
            window.Close();
        }
    });
}
