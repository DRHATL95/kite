using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kite.App.Tests.Render;
using Kite.App.ViewModels;
using Kite.App.Views;

namespace Kite.App.Tests;

[Collection(AvaloniaCollection.Name)]
public sealed class StreamChromeTests
{
    // Shows a StreamView in a window of the given size, lets the first frames and entrances run, and hands it to the check.
    private static T Show<T>(Func<StreamViewModel> vm, int width, int height, Func<StreamView, T> read) => RenderHost.Run(() =>
    {
        var view = new StreamView();
        var window = new Window { Width = width, Height = height, Content = view, DataContext = vm() };
        try
        {
            window.Show();
            for (var i = 0; i < 20; i++)
            {
                Thread.Sleep(20);
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
            return read(view);
        }
        finally
        {
            window.Close();
        }
    });

    public static TheoryData<string> Fixtures_() => new() { "stream-hud", "audio-only" }; // the pill is not shown on the connecting splash

    private static StreamViewModel Make(string name) => name switch
    {
        "connecting" => Render.Fixtures.Connecting(),
        "stream-hud" => Render.Fixtures.StreamHud(),
        _ => Render.Fixtures.AudioOnly(),
    };

    // README "04": the volume slider has a 12 px thumb, whichever screen the pill is on.
    [Theory]
    [MemberData(nameof(Fixtures_))]
    public void Volume_thumb_is_12_px(string fixture)
    {
        var size = Show(() => Make(fixture), 1024, 680, v => v.FindControl<Slider>("Volume")!.GetVisualDescendants().OfType<Thumb>().Single().Bounds.Size);
        Assert.Equal(new Size(12, 12), size);
    }

    // README "03": while the splash shows there is only the splash and Cancel: no status strip, no controls pill. Cancel stays on screen
    // (the splash reserves no room for the pill any more, so it shrinks to fit short windows).
    [Theory]
    [InlineData("connecting", 1024, 680)]
    [InlineData("connecting", MinimumWindowTests.MinWidth, MinimumWindowTests.MinHeight)]
    [InlineData("reconnecting", 1024, 680)]
    public void The_splash_shows_no_strip_or_pill_and_Cancel_stays_reachable(string fixture, int width, int height)
    {
        var (strip, pill, cancelVisible, cancelBottom, viewHeight) = Show(() => fixture == "connecting" ? Render.Fixtures.Connecting() : Render.Fixtures.Reconnecting(), width, height, v =>
        {
            var cancel = v.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("cancel"));
            return (v.FindControl<Control>("Strip")!.IsEffectivelyVisible, v.FindControl<Control>("Bar")!.IsEffectivelyVisible,
                    cancel.IsEffectivelyVisible, cancel.TranslatePoint(new Point(0, cancel.Bounds.Height), v)!.Value.Y, v.Bounds.Height);
        });
        Assert.False(strip, "the status strip shows over the splash");
        Assert.False(pill, "the controls pill shows over the splash");
        Assert.True(cancelVisible);
        Assert.True(cancelBottom <= viewHeight, $"Cancel ends at {cancelBottom}, below the {viewHeight} px window");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Hidden_video_discloses_clipping_and_keeps_the_button_reachable_when_opted_in(bool keep)
    {
        var (label, visible, fits) = Show(() => Render.Fixtures.HiddenVideo(keep),
            MinimumWindowTests.MinWidth, MinimumWindowTests.MinHeight, v =>
            {
                var text = v.FindControl<Control>("AudioPanel")!.GetVisualDescendants()
                    .OfType<TextBlock>().Single(t => t.Classes.Contains("kicker") && t.IsEffectivelyVisible);
                var clip = v.GetVisualDescendants().OfType<Button>().Single(b => b.Command == ((StreamViewModel)v.DataContext!).ClipCommand);
                return (text.Text, clip.IsEffectivelyVisible, !keep || clip.TranslatePoint(new Point(clip.Bounds.Width, 0), v)!.Value.X <= v.Bounds.Width);
            });
        Assert.Equal(keep ? "VIDEO HIDDEN · CLIPPING ON" : "VIDEO HIDDEN", label);
        Assert.Equal(keep, visible);
        Assert.True(fits);
    }

    // The strip carried "attempt n/3" while reconnecting; with the strip gone the splash's subtitle line carries it instead.
    [Fact]
    public void A_reconnecting_splash_shows_the_attempt_in_its_subtitle_line()
    {
        var (visible, attemptText, warn) = Show(Render.Fixtures.Reconnecting, 1024, 680, v =>
        {
            var t = v.FindControl<Control>("SplashPanel")!.GetVisualDescendants().OfType<TextBlock>().Single(b => b.Text == "attempt 2/3");
            return (t.IsEffectivelyVisible, t.Text, ((Avalonia.Media.ISolidColorBrush)t.Foreground!).Color == ((Avalonia.Media.ISolidColorBrush)t.FindResource("Warn")!).Color);
        });
        Assert.True(visible);
        Assert.Equal("attempt 2/3", attemptText);
        Assert.True(warn, "the attempt text is not Warn");
    }

    // The HUD (its pill and its panel) is chrome too: with the diagnostics HUD enabled it still stays off the splash, and is back once streaming.
    [Fact]
    public void The_HUD_pill_and_panel_hide_over_the_splash_and_return_once_streaming()
    {
        var (splashPill, splashPanel) = Show(Render.Fixtures.ConnectingHud, 1024, 680, v => (v.FindControl<Control>("HudButton")!.IsEffectivelyVisible, v.FindControl<Control>("HudPanel")!.IsEffectivelyVisible));
        Assert.False(splashPill, "the HUD pill shows over the splash");
        Assert.False(splashPanel, "the HUD panel shows over the splash");

        var (pill, panel) = Show(Render.Fixtures.StreamHud, 1024, 680, v => (v.FindControl<Control>("HudButton")!.IsEffectivelyVisible, v.FindControl<Control>("HudPanel")!.IsEffectivelyVisible));
        Assert.True(pill);
        Assert.True(panel);
    }

    // Once the video flows the strip and the pill are back (the splash is the only time they hide).
    [Fact]
    public void The_strip_and_pill_return_once_streaming()
    {
        var (strip, pill) = Show(Render.Fixtures.StreamHud, 1024, 680, v => (v.FindControl<Control>("Strip")!.IsEffectivelyVisible, v.FindControl<Control>("Bar")!.IsEffectivelyVisible));
        Assert.True(strip);
        Assert.True(pill);
    }
}
