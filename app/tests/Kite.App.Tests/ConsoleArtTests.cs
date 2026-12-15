using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kite.App.Controls;
using Kite.App.Tests.Render;
using Kite.App.Theming;
using Kite.Core.Consoles;

namespace Kite.App.Tests;

[Collection(AvaloniaCollection.Name)]
public sealed class ConsoleArtTests
{
    // On is Accent with a glow, Standby is Warn with a glow, Off is ConsoleLedOff and no glow at all.
    [Theory]
    [InlineData(PowerTone.Success, "Accent", true)]
    [InlineData(PowerTone.Warn, "Warn", true)]
    [InlineData(PowerTone.Danger, "ConsoleLedOff", false)]
    public void Led_brush_and_glow_follow_the_tone(PowerTone tone, string resource, bool glow) => RenderHost.Run(() =>
    {
        ThemeService.Apply("midnight");
        foreach (var model in Enum.GetValues<ConsoleModel>())
        {
            var art = new ConsoleArt { Model = model, Tone = tone };
            var window = new Window { Content = art };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();

                var paths = art.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Where(p => p.IsEffectivelyVisible).ToList();
                var dot = Assert.Single(paths, p => p.Classes.Contains("led"));
                var expected = Assert.IsAssignableFrom<ISolidColorBrush>(window.FindResource(resource)).Color;
                Assert.Equal(expected, Assert.IsAssignableFrom<ISolidColorBrush>(dot.Fill).Color);
                Assert.Equal(glow ? 1 : 0, paths.Count(p => p.Classes.Contains("glow")));
            }
            finally
            {
                window.Close();
            }
        }
    });

    // Avalonia (12.2.0, 12.2.1) leaks about 85 KB each time a tiled brush is redrawn, and the LED glow redraws the art on every
    // frame: 20 MB a second on the stream screen. Repeating detail is drawn as geometry (ConsoleArt.Dots).
    [Fact]
    public void No_shape_is_filled_with_a_tiled_brush() => RenderHost.Run(() =>
    {
        ThemeService.Apply("midnight");
        var art = new ConsoleArt();
        var window = new Window { Content = art };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var shapes = art.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Shape>().ToList();
            Assert.NotEmpty(shapes);
            Assert.DoesNotContain(shapes, s => new[] { s.Fill, s.Stroke, s.OpacityMask }.Any(b => b is ITileBrush { TileMode: not TileMode.None }));
        }
        finally
        {
            window.Close();
        }
    });
}
