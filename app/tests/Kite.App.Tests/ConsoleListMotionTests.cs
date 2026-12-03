using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kite.App.Tests.Render;
using Kite.App.Views;

namespace Kite.App.Tests;

[Collection(AvaloniaCollection.Name)]
public sealed class ConsoleListMotionTests
{
    private static double Effective(Control c) => c.GetVisualAncestors().OfType<Visual>().Aggregate(c.Opacity, (o, a) => o * a.Opacity);

    // The entrance fades the hero card in 0 to 1; an Off console's 0.6 dim must cap that fade, not be overwritten by it.
    [Fact]
    public void An_off_hero_enters_up_to_its_dim_and_never_past_it() => RenderHost.Run(() =>
    {
        var view = new ConsoleListView();
        var window = new Window { Width = 1024, Height = 680, Content = view, DataContext = Fixtures.ConsoleListAllOff() };
        try
        {
            window.Show();
            var card = view.FindControl<Control>("HeroCard")!;
            var seen = new List<double>();
            for (var i = 0; i < 40; i++)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                seen.Add(Effective(card));
                Thread.Sleep(20);
            }
            Assert.True(seen.Min() < 0.6, $"the hero never faded in: {string.Join(", ", seen.Select(o => o.ToString("0.00")))}");
            Assert.True(seen.Max() <= 0.6 + 1e-9, $"the hero went past its dim: {string.Join(", ", seen.Select(o => o.ToString("0.00")))}");
            Assert.Equal(0.6, seen[^1], 3);
        }
        finally
        {
            window.Close();
        }
    });
}
