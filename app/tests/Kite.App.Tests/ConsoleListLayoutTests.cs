using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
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

    // The right column keeps 380 px whatever the window does (the hero takes the squeeze), so rows stay readable even below the window minimum.
    [Theory]
    [InlineData(1024)]
    [InlineData(MinimumWindowTests.MinWidth)]
    [InlineData(800)]
    public void The_right_column_never_drops_below_380(int width)
    {
        var other = RenderHost.Run(() =>
        {
            var view = new ConsoleListView();
            var window = new Window { Width = width, Height = 680, Content = view, DataContext = Fixtures.ConsoleListDefault() };
            try
            {
                window.Show();
                for (var i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
                return view.FindControl<ItemsControl>("OtherList")!.Bounds.Width;
            }
            finally
            {
                window.Close();
            }
        });
        Assert.True(other >= 380 - 0.5, $"the right column is {other} px wide at {width}");
    }

    // At the window minimum no console name, state, type label or the hero's name is cut short: a TextBlock trimmed with an ellipsis is narrower than its text.
    [Fact]
    public void Names_and_labels_are_whole_at_the_window_minimum()
    {
        var cut = RenderHost.Run(() =>
        {
            var view = new ConsoleListView();
            var window = new Window { Width = MinimumWindowTests.MinWidth, Height = MinimumWindowTests.MinHeight, Content = view, DataContext = Fixtures.ConsoleListDefault() };
            try
            {
                window.Show();
                for (var i = 0; i < 12; i++) { Thread.Sleep(20); Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
                var trimmed = new List<string>();
                foreach (var tb in view.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text) && t.TextTrimming == Avalonia.Media.TextTrimming.CharacterEllipsis))
                {
                    var probe = new TextBlock { Text = tb.Text, FontFamily = tb.FontFamily, FontSize = tb.FontSize, FontWeight = tb.FontWeight, LetterSpacing = tb.LetterSpacing };
                    probe.Measure(Size.Infinity);
                    if (tb.Bounds.Width < probe.DesiredSize.Width - 0.5) trimmed.Add($"{tb.Text} ({tb.Bounds.Width:0} of {probe.DesiredSize.Width:0})");
                }
                return trimmed;
            }
            finally
            {
                window.Close();
            }
        });
        Assert.Empty(cut);
    }
}
