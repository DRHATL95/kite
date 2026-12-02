using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Kite.App.Tests.Render;
using Kite.App.Views;
using Kite.App.ViewModels;

namespace Kite.App.Tests;

[Collection(AvaloniaCollection.Name)]
public sealed class ConsoleListLayoutTests
{
    // Shows the list at a size and returns the hero card's left/right gap to the view's edges and its width.
    private static (double Left, double Right, double Width) Hero(MainViewModel vm, int width, int height) => RenderHost.Run(() =>
    {
        var view = new ConsoleListView();
        var window = new Window { Width = width, Height = height, Content = view, DataContext = vm };
        try
        {
            window.Show();
            for (var i = 0; i < 10; i++) { Thread.Sleep(20); Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
            var card = view.FindControl<Control>("HeroCard")!;
            var left = card.TranslatePoint(new Point(0, 0), view)!.Value.X;
            return (left, view.Bounds.Width - left - card.Bounds.Width, card.Bounds.Width);
        }
        finally
        {
            window.Close();
        }
    });

    // One console: the hero card sits in the middle of the window, at the width the 1.3:1 split gives at 1024 (534 px), not in a left column beside an empty right half.
    [Theory]
    [InlineData(1024, 680)]
    [InlineData(1920, 1080)]
    [InlineData(900, 600)]
    public void A_single_console_is_centred_and_no_wider_than_534(int width, int height)
    {
        var (left, right, w) = Hero(Fixtures.ConsoleListOne(), width, height);
        Assert.InRange(Math.Abs(left - right), 0, 1);
        Assert.True(w <= 534 + 0.5, $"hero is {w} px wide");
        if (width >= 1024) Assert.Equal(534, w, 1);
    }

    // With other consoles the 1.3:1 grid is as before: the hero hugs the left margin and takes 1.3 of 2.3 of the width.
    [Fact]
    public void Several_consoles_keep_the_1_3_to_1_grid()
    {
        var (left, _, w) = Hero(Fixtures.ConsoleListDefault(), 1024, 680);
        Assert.Equal(32, left, 1);
        Assert.Equal((1024 - 64 - 16) * 1.3 / 2.3, w, 0); // layout rounds to whole pixels
    }
}
