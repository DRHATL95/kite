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

    public static TheoryData<string> Fixtures_() => new() { "connecting", "stream-hud", "audio-only" };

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

    // The floating controls pill sits above the splash in z-order, so Cancel must clear it at every window size.
    [Theory]
    [InlineData(1024, 680)]
    [InlineData(800, 560)]
    public void Cancel_clears_the_controls_pill(int width, int height)
    {
        var (cancelBottom, pillTop) = Show(Render.Fixtures.Connecting, width, height, v =>
        {
            var cancel = v.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("cancel"));
            var pill = v.FindControl<Control>("Bar")!;
            return (cancel.TranslatePoint(new Point(0, cancel.Bounds.Height), v)!.Value.Y, pill.TranslatePoint(new Point(0, 0), v)!.Value.Y);
        });
        Assert.True(cancelBottom <= pillTop, $"Cancel ends at {cancelBottom}, the controls pill starts at {pillTop}");
    }
}
