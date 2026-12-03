using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kite.App.Tests.Render;
using Kite.App.Views;
using SkiaSharp;

namespace Kite.App.Tests;

/// <summary>The console list header's two round buttons (Refresh, Settings): what each state paints.</summary>
[Collection(AvaloniaCollection.Name)]
public sealed class HeaderButtonTests
{
    private static readonly string[] StateNames = ["normal", "pointerover", "pressed", "disabled", "focused"];

    private static void Settle(int ticks = 12)
    {
        for (var i = 0; i < ticks; i++) { Thread.Sleep(20); Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
    }

    private static SKBitmap Frame(Window window)
    {
        using var frame = window.CaptureRenderedFrame()!;
        using var ms = new MemoryStream();
        frame.Save(ms, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        return SKBitmap.Decode(ms.ToArray());
    }

    // Rendering the five states takes ~8 s and every test only reads pixels, so each theme is rendered once per run.
    private static readonly Dictionary<string, (Dictionary<string, SKBitmap> Shots, Point Origin)> Rendered = [];

    private static (Dictionary<string, SKBitmap> Shots, Point Origin) States(string theme)
    {
        lock (Rendered)
        {
            if (!Rendered.TryGetValue(theme, out var states)) Rendered[theme] = states = RenderStates(theme);
            return states;
        }
    }

    // One full-window frame per state of the Refresh button (Settings beside it stays normal, as the reference), plus where Refresh sits.
    private static (Dictionary<string, SKBitmap> Shots, Point Origin) RenderStates(string theme) => RenderHost.Run(() =>
    {
        Theming.ThemeService.Apply(theme);
        var view = new ConsoleListView();
        var window = new Window { Width = 1024, Height = 680, Content = view, DataContext = Fixtures.ConsoleListDefault() };
        var shots = new Dictionary<string, SKBitmap>();
        try
        {
            window.Show();
            Settle(40);
            var refresh = view.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("round")).First();
            // Real headless input, so :pointerover and :pressed are the control's own (a style class can't add them).
            Point Centre() => refresh.TranslatePoint(new Point(refresh.Bounds.Width / 2, refresh.Bounds.Height / 2), window)!.Value;
            var away = new Point(5, 5);
            var states = new (Action On, Action Off)[]
            {
                (() => { }, () => { }),
                (() => window.MouseMove(Centre()), () => window.MouseMove(away)),
                (() => { window.MouseMove(Centre()); window.MouseDown(Centre(), MouseButton.Left); }, () => { window.MouseUp(Centre(), MouseButton.Left); window.MouseMove(away); }),
                (() => refresh.IsEnabled = false, () => refresh.IsEnabled = true),
                (() => refresh.Focus(NavigationMethod.Tab), () => window.Focus()),
            };
            for (var i = 0; i < states.Length; i++)
            {
                states[i].On();
                Settle();
                shots[StateNames[i]] = Frame(window);
                states[i].Off();
                Settle(4);
            }
            return (shots, refresh.TranslatePoint(new Point(0, 0), window)!.Value);
        }
        finally
        {
            window.Close();
        }
    });

    // The reference sheet for reading the states: Refresh and Settings at 6x, one row per state.
    [Theory]
    [InlineData("midnight")]
    [InlineData("paper")]
    public void Dump_header_states(string theme)
    {
        if (Environment.GetEnvironmentVariable("KITE_RENDER_OUT") is not { Length: > 0 } dir) return;
        var (shots, o) = States(theme);
        var (rx, ry, rw, rh) = ((int)o.X - 8, (int)o.Y - 8, 40 + 8 + 40 + 16, 56);
        const int scale = 6;
        using var sheet = new SKBitmap(rw * scale, rh * scale * StateNames.Length);
        using (var canvas = new SKCanvas(sheet))
            for (var i = 0; i < StateNames.Length; i++)
                canvas.DrawImage(SKImage.FromBitmap(shots[StateNames[i]]), new SKRect(rx, ry, rx + rw, ry + rh), new SKRect(0, i * rh * scale, rw * scale, (i + 1) * rh * scale), new SKSamplingOptions(SKFilterMode.Nearest), null);
        Directory.CreateDirectory(dir);
        using var data = SKImage.FromBitmap(sheet).Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(dir, $"header-buttons-{theme}.png"), data.ToArray());
    }

    // The arrows-clockwise glyph's duotone layer is a 20% disc: it showed as a grey blob behind the arrows. The button's own fill
    // shows through the middle (Settings' gear has a hole there, so its centre pixel is the button fill).
    [Theory]
    [InlineData("midnight")]
    [InlineData("paper")]
    public void Refresh_icon_draws_no_disc_behind_the_arrows(string theme)
    {
        var (shots, o) = States(theme);
        var normal = shots["normal"];
        var fill = normal.GetPixel((int)o.X + 48 + 20, (int)o.Y + 20);
        var middle = normal.GetPixel((int)o.X + 20, (int)o.Y + 20);
        Assert.Equal(fill, middle);
    }

    private static double Luminance(SKColor c)
    {
        static double L(byte v) { var s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * L(c.Red) + 0.7152 * L(c.Green) + 0.0722 * L(c.Blue);
    }

    private static double Contrast(SKColor a, SKColor b)
    {
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    // The round button reads against the window in every theme: its top rows (a hairline Border on a light theme) differ from the backdrop 4 px above it.
    // Paper's Surface2 is about Bg, so it needs Surface + Border there; Midnight keeps its plain Surface2 fill.
    [Theory]
    [InlineData("midnight", 1.1)]
    [InlineData("carbon", 1.1)]
    [InlineData("synth", 1.1)]
    [InlineData("ember", 1.1)]
    [InlineData("paper", 1.15)]
    public void Round_buttons_stand_out_from_the_window(string theme, double minimum)
    {
        var (shots, o) = States(theme);
        var normal = shots["normal"];
        var (cx, top) = ((int)o.X + 20, (int)o.Y);
        var edge = new[] { 0, 1, 2 }.Select(i => normal.GetPixel(cx, top + i)).MaxBy(p => Contrast(p, normal.GetPixel(cx, top - 4)));
        var around = normal.GetPixel(cx, top - 4);
        Assert.True(Contrast(edge, around) >= minimum, $"{theme}: button edge {edge} vs backdrop {around} is {Contrast(edge, around):0.00}:1");
    }

    [Fact]
    public void Midnights_round_buttons_keep_the_plain_surface2_fill()
    {
        var (shots, o) = States("midnight");
        var surface2 = SKColor.Parse("#161e2b");
        Assert.Equal(surface2, shots["normal"].GetPixel((int)o.X + 48 + 20, (int)o.Y + 20)); // Settings' gear hole
        Assert.Equal(surface2, shots["normal"].GetPixel((int)o.X + 20, (int)o.Y + 1));
    }

    // Refresh is disabled while a refresh runs and its icon turns: it stays Accent (it used to dim to TextFaint).
    [Theory]
    [InlineData("midnight", "#36cfe8")]
    [InlineData("paper", "#c1452c")]
    public void Refresh_icon_stays_accent_while_the_button_is_disabled(string theme, string accent)
    {
        var (shots, o) = States(theme);
        var want = SKColor.Parse(accent);
        int Accented(string state)
        {
            var n = 0;
            for (var y = 0; y < 40; y++)
                for (var x = 0; x < 40; x++)
                {
                    var p = shots[state].GetPixel((int)o.X + x, (int)o.Y + y);
                    if (Math.Abs(p.Red - want.Red) + Math.Abs(p.Green - want.Green) + Math.Abs(p.Blue - want.Blue) < 24) n++;
                }
            return n;
        }
        Assert.True(Accented("normal") > 20, "no Accent pixels in the normal icon");
        Assert.Equal(Accented("normal"), Accented("disabled"));
    }
}
