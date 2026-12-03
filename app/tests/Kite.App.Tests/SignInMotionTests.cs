using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kite.App.Tests.Render;
using Kite.App.Views;

namespace Kite.App.Tests;

[Collection(AvaloniaCollection.Name)]
public sealed class SignInMotionTests
{
    // The five dots of the waiting band, d1 to d5, at each of 45 render ticks over ~0.9 s of wall-clock time on a Window with or without reduced motion.
    // Every tick is kept: the pulse is symmetric, so at some instants two dots are equal, and one sample can land on one (it did on the Linux runner).
    private static double[][] DotOpacities(bool reduced) => RenderHost.Run(() =>
    {
        var window = new Window { Width = 1024, Height = 680, Content = new WaitingView(), DataContext = Fixtures.Waiting() };
        if (reduced) window.Classes.Add("reduced-motion");
        try
        {
            window.Show();
            var samples = new List<double[]>();
            for (var i = 0; i < 45; i++)
            {
                Thread.Sleep(20);
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                samples.Add(Enumerable.Range(1, 5)
                    .Select(n => window.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().Single(e => e.Classes.Contains($"d{n}")).Opacity)
                    .ToArray());
            }
            return samples.ToArray();
        }
        finally
        {
            window.Close();
        }
    });

    // The entrance: right after the screen shows, the last parts are still invisible (they start 40 ms apart); a second later all are in.
    [Fact]
    public void Login_parts_enter_in_turn() => RenderHost.Run(() =>
    {
        var view = new LoginView();
        var window = new Window { Width = 1024, Height = 680, Content = view, DataContext = Fixtures.Login() };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var card = view.FindControl<Control>("SignInCard")!;
            var theme = view.FindControl<Control>("ThemeRow")!;
            Assert.True(theme.Opacity < 1, $"the theme row should still be entering, opacity {theme.Opacity}");
            for (var i = 0; i < 60; i++)
            {
                Thread.Sleep(20);
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
            Assert.Equal(1, card.Opacity);
            Assert.Equal(1, theme.Opacity);
        }
        finally
        {
            window.Close();
        }
    });

    // MainWindow keeps every screen in the tree and toggles IsVisible: the entrance must run then too.
    [Fact]
    public void Waiting_card_enters_when_the_screen_is_switched_on() => RenderHost.Run(() =>
    {
        var view = new WaitingView { IsVisible = false };
        var window = new Window { Width = 1024, Height = 680, Content = view, DataContext = Fixtures.Waiting() };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var card = view.FindControl<Control>("Card")!;
            Assert.Null(card.RenderTransform);
            view.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            // The fade runs in both modes; the rise (a transform) only without reduced motion, which the host's OS setting can turn on.
            Assert.True(card.Opacity < 1, $"the card should be entering, opacity {card.Opacity}");
            Assert.Equal(!Motion.Reduced, card.RenderTransform is not null);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void Waiting_dots_pulse_out_of_step()
    {
        // Dots pulsing in step would never show five different values; out of step they do on most ticks once the last has started.
        Assert.Contains(DotOpacities(reduced: false), o => o.Distinct().Count() == 5);
    }

    [Fact]
    public void Waiting_dots_hold_still_under_reduced_motion() => Assert.All(DotOpacities(reduced: true).SelectMany(o => o), v => Assert.Equal(1, v));
}
