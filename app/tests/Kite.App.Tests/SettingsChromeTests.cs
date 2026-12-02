using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kite.App.Tests.Render;
using Kite.App.ViewModels;
using Kite.App.Views;

namespace Kite.App.Tests;

[Collection(AvaloniaCollection.Name)]
public sealed class SettingsChromeTests
{
    // Shows a SettingsView at 1024x680, lets the entrances and the toggle slide finish, and hands it to the check.
    private static T Show<T>(Func<SettingsViewModel> vm, Func<SettingsView, T> read) => RenderHost.Run(() =>
    {
        var view = new SettingsView();
        var window = new Window { Width = 1024, Height = 680, Content = view, DataContext = vm() };
        try
        {
            window.Show();
            for (var i = 0; i < 40; i++)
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

    internal static IEnumerable<T> Shown<T>(Visual v, Func<T, bool>? where = null) where T : Visual =>
        v.GetVisualDescendants().OfType<T>().Where(c => c.IsEffectivelyVisible && (where?.Invoke(c) ?? true));

    // README 05: the toggle is a 40x24 track with an 18 px thumb inset 3, sliding 16 px when on.
    [Fact]
    public void Toggle_is_40_by_24_with_an_18_px_thumb_inset_3()
    {
        var (sizes, thumbs) = Show(() => Render.Fixtures.SettingsLikeReadme("general"), v =>
        {
            var toggles = Shown<ToggleButton>(v, t => t.Classes.Contains("switch")).ToList();
            var thumb = toggles.Select(t => t.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().Single()).ToList();
            return (toggles.Select(t => t.Bounds.Size).ToList(),
                    thumb.Select((e, i) => (e.Bounds.Size, e.TranslatePoint(new Point(0, 0), toggles[i])!.Value)).ToList());
        });
        Assert.Equal(2, sizes.Count); // tray (on) and nightly (off)
        Assert.All(sizes, s => Assert.Equal(new Size(40, 24), s));
        Assert.All(thumbs, t => Assert.Equal(new Size(18, 18), t.Size));
        Assert.Equal(new Point(19, 3), thumbs[0].Item2); // on: inset 3 + 16
        Assert.Equal(new Point(3, 3), thumbs[1].Item2);
    }

    // The thumb must read against its track (WCAG non-text 3:1): off in every theme, and on a light theme when on, where the on-state thumb is the light
    // OnAccent: near-black Text was heavy on Paper's red track. The dark themes keep the README's Text thumb on Accent (1.6:1 to 2.6:1: a light thumb on a
    // bright Accent cannot reach 3:1; only a dark OnAccent knob would, which is a departure from the README).
    [Theory]
    [MemberData(nameof(Themes))]
    public void Toggle_thumb_contrasts_with_its_track_off_and_on(string theme)
    {
        var rows = RenderHost.Run(() =>
        {
            Kite.App.Theming.ThemeService.Apply(theme);
            var view = new SettingsView();
            var window = new Window { Width = 1024, Height = 680, Content = view, DataContext = Render.Fixtures.SettingsLikeReadme("general") };
            try
            {
                window.Show();
                for (var i = 0; i < 40; i++) { Thread.Sleep(20); Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
                return Shown<ToggleButton>(view, t => t.Classes.Contains("switch")).Select(t => (
                    On: t.IsChecked == true,
                    Thumb: Solid(t.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().Single().Fill),
                    Track: Solid(t.GetVisualDescendants().OfType<Border>().First(b => b.Name == "Track").Background))).ToList();
            }
            finally
            {
                window.Close();
            }
        });
        Assert.Contains(rows, r => r.On);
        Assert.Contains(rows, r => !r.On);
        var built = Kite.App.Theming.ThemeService.Build(theme);
        foreach (var r in rows.Where(r => !r.On))
        {
            Assert.Equal(built["TextColor"], r.Thumb);
            Assert.True(Contrast(r.Thumb, r.Track) >= 3, $"{theme} off: thumb {r.Thumb} on track {r.Track} is {Contrast(r.Thumb, r.Track):0.0}:1");
        }
        foreach (var r in rows.Where(r => r.On))
        {
            if (theme == "paper")
            {
                Assert.Equal(built["OnAccentColor"], r.Thumb);
                Assert.True(Contrast(r.Thumb, r.Track) >= 3, $"{theme} on: thumb {r.Thumb} on track {r.Track} is {Contrast(r.Thumb, r.Track):0.0}:1");
                Assert.True(Luminance(r.Thumb) > Luminance(r.Track), "the on thumb is not lighter than its track");
            }
            else Assert.Equal(built["TextColor"], r.Thumb);
        }
    }

    // README 05: the nav is 210 wide, its items 44 high.
    [Fact]
    public void Nav_is_210_wide_with_44_px_items()
    {
        var (width, heights) = Show(() => Render.Fixtures.SettingsLikeReadme("general"), v =>
        {
            var nav = Shown<ItemsControl>(v, i => AutomationProperties.GetName(i) == "Settings categories").Single();
            return (nav.Bounds.Width, Shown<Button>(nav).Select(b => b.Bounds.Height).ToList());
        });
        Assert.Equal(210, width);
        Assert.Equal(5, heights.Count);
        Assert.All(heights, h => Assert.Equal(44, h));
    }

    // README 05: a segmented chip is 30 px inside a 3 px padded track; the theme chip pill is 34 px with a 22 px swatch.
    [Fact]
    public void Segmented_chip_is_30_px_in_a_36_px_track()
    {
        var (chip, track) = Show(() => Render.Fixtures.SettingsLikeReadme("stream"), v =>
        {
            var c = Shown<Button>(v, b => b.Classes.Contains("chip")).First();
            return (c.Bounds.Height, c.GetVisualAncestors().OfType<Border>().First(b => b.Classes.Contains("seg")).Bounds.Height);
        });
        Assert.Equal(30, chip);
        Assert.Equal(36, track);
    }

    [Fact]
    public void Theme_chip_is_a_34_px_pill_with_a_22_px_swatch()
    {
        var (pill, swatch) = Show(() => Render.Fixtures.SettingsLikeReadme("general"), v =>
        {
            var r = Shown<RadioButton>(v, b => b.Classes.Contains("chip")).First();
            return (r.Bounds.Height, r.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().First().Bounds.Size);
        });
        Assert.Equal(34, pill);
        Assert.Equal(new Size(22, 22), swatch);
    }

    // README 05: a remap row is 40 px, its dropdown 30 and its reset button 30.
    [Fact]
    public void Remap_row_is_40_px_with_a_30_px_dropdown_and_reset()
    {
        var (row, drop, reset) = Show(Render.Fixtures.SettingsControllerOverridden, v => (
            Shown<Border>(v, b => b.Classes.Contains("remaprow")).First().Bounds.Height,
            Shown<ComboBox>(v).First().Bounds.Height,
            Shown<Button>(v, b => b.Classes.Contains("rowreset")).Single().Bounds.Size));
        Assert.Equal(40, row);
        Assert.Equal(30, drop);
        Assert.Equal(new Size(30, 30), reset);
    }

    // The dropdown's group headers ("None", "Buttons"...) stay in the list but can't be picked.
    [Fact]
    public void Dropdown_group_headers_are_not_selectable()
    {
        var (header, choice) = Show(Render.Fixtures.SettingsControllerOverridden, v =>
        {
            var combo = Shown<ComboBox>(v).First();
            combo.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            return (((ComboBoxItem)combo.ContainerFromIndex(0)!).IsEnabled, ((ComboBoxItem)combo.ContainerFromIndex(1)!).IsEnabled);
        });
        Assert.False(header);
        Assert.True(choice);
    }

    // README "Motion": opening Settings (an ancestor turning visible) replays the row entrance, 300 ms, rows 40 ms apart.
    [Fact]
    public void Rows_rise_again_when_settings_opens()
    {
        var (justOpened, settled) = RenderHost.Run(() =>
        {
            var view = new SettingsView();
            var host = new Panel { IsVisible = false, Children = { view } };
            var window = new Window { Width = 1024, Height = 680, Content = host, DataContext = Render.Fixtures.SettingsLikeReadme("general") };
            try
            {
                window.Show();
                for (var i = 0; i < 40; i++) { Thread.Sleep(20); Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
                host.IsVisible = true;
                Dispatcher.UIThread.RunJobs();
                var last = Shown<Border>(view, b => b.Classes.Contains("row")).Last();
                var early = last.Opacity;
                for (var i = 0; i < 60; i++) { Thread.Sleep(20); Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
                return (early, last.Opacity);
            }
            finally
            {
                window.Close();
            }
        });
        Assert.True(justOpened < 1, $"the last row is already fully shown ({justOpened}) right as Settings opens");
        Assert.Equal(1, settled);
    }

    // ---- keyboard focus: a Tab-focused control shows a ring that contrasts with what it sits on ----

    internal static double Luminance(Color c)
    {
        static double L(byte v) { var s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B);
    }

    internal static double Contrast(Color a, Color b)
    {
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    internal static Color Solid(IBrush? brush) => Assert.IsType<SolidColorBrush>(brush).Color;

    internal static Color Token(Control v, string key) => Solid((IBrush?)v.FindResource(key));

    // Tab-focuses the control `pick` finds on a shown page, and returns what `read` makes of it and its template's focus ring (hidden until focused).
    private static T Focused<T>(string theme, string page, Func<SettingsView, Control> pick, Func<SettingsView, Control, Border, T> read, string? shot = null) =>
        FocusedIn(theme, () => new SettingsView(), () => Render.Fixtures.SettingsLikeReadme(page), v => pick((SettingsView)v), (v, t, r) => read((SettingsView)v, t, r), shot);

    internal static T FocusedIn<T>(string theme, Func<Control> make, Func<object> data, Func<Control, Control> pick, Func<Control, Control, Border, T> read, string? shot = null) => RenderHost.Run(() =>
    {
        Kite.App.Theming.ThemeService.Apply(theme);
        var view = make();
        var window = new Window { Width = 1024, Height = 680, Content = view, DataContext = data() };
        try
        {
            window.Show();
            for (var i = 0; i < 40; i++) { Thread.Sleep(20); Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
            var target = pick(view);
            var ring = target.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Ring");
            Assert.False(ring.IsVisible, "the ring shows before the control has keyboard focus");
            target.Focus(Avalonia.Input.NavigationMethod.Tab);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Assert.True(ring.IsVisible, "no focus ring after Tab focus");
            // The ring is drawn 2 px outside the control: no clipping ancestor (ItemsControl, UserControl...) may cut it.
            var origin = ring.TranslatePoint(new Point(0, 0), window)!.Value;
            var ringRect = new Rect(origin, ring.Bounds.Size);
            foreach (var a in ring.GetVisualAncestors().OfType<Visual>().Where(a => a.ClipToBounds && a != window))
                Assert.True(new Rect(a.TranslatePoint(new Point(0, 0), window)!.Value, a.Bounds.Size).Contains(ringRect), $"{a.GetType().Name} clips the focus ring of {target.GetType().Name}");
            var result = read(view, target, ring);
            if (shot is not null && Environment.GetEnvironmentVariable("KITE_RENDER_OUT") is { Length: > 0 } dir)
            {
                for (var i = 0; i < 5; i++) { Thread.Sleep(20); Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
                using var frame = window.CaptureRenderedFrame()!;
                Directory.CreateDirectory(dir);
                var file = Path.Combine(dir, $"{shot}-{theme}.png");
                frame.Save(file, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                // An 8x nearest-neighbour crop around the control (12 px margin), so the ring can be read.
                var p = target.TranslatePoint(new Point(0, 0), window)!.Value;
                using var full = SkiaSharp.SKBitmap.Decode(file);
                var (x, y) = ((int)p.X - 12, (int)p.Y - 12);
                var (w, h) = ((int)target.Bounds.Width + 24, (int)target.Bounds.Height + 24);
                using var zoom = new SkiaSharp.SKBitmap(w * 8, h * 8);
                using (var canvas = new SkiaSharp.SKCanvas(zoom))
                    canvas.DrawImage(SkiaSharp.SKImage.FromBitmap(full), new SkiaSharp.SKRect(x, y, x + w, y + h), new SkiaSharp.SKRect(0, 0, w * 8, h * 8), new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Nearest), null);
                using var data = SkiaSharp.SKImage.FromBitmap(zoom).Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(Path.ChangeExtension(file, null) + "-zoom.png", data.ToArray());
            }
            return result;
        }
        finally
        {
            window.Close();
        }
    });

    public static TheoryData<string> Themes() => new() { "midnight", "carbon", "synth", "ember", "paper" };

    // The ring sits 2 px outside the control, on the pane (Surface): it must contrast with that (WCAG non-text 3:1) in every theme, and differ from the control's own fill.
    [Theory]
    [MemberData(nameof(Themes))]
    public void Focused_on_toggle_ring_contrasts_with_its_track(string theme)
    {
        var (ring, track, pane) = Focused(theme, "general", v => Shown<ToggleButton>(v, t => t.Classes.Contains("switch") && t.IsChecked == true).First(),
            (v, t, r) => (Solid(r.BorderBrush), Solid(t.GetVisualDescendants().OfType<Border>().First(b => b.Name == "Track").Background), Token(v, "Surface")), "focus-toggle-on");
        Assert.NotEqual(track, ring);
        Assert.True(Contrast(ring, pane) >= 3, $"{theme}: ring {ring} on pane {pane} is {Contrast(ring, pane):0.0}:1");
    }

    // A flat button filled with Accent (Check) gets a ring that is not Accent; the nav item and a segmented chip get one too.
    [Theory]
    [MemberData(nameof(Themes))]
    public void Focused_flat_button_ring_contrasts_with_its_fill(string theme)
    {
        var (ring, fill, pane) = Focused(theme, "general", v => Shown<Button>(v, b => b.Classes.Contains("small")).First(),
            (v, b, r) => (Solid(r.BorderBrush), Solid(((Button)b).Background), Token(v, "Surface")), "focus-flat-small");
        Assert.NotEqual(fill, ring);
        Assert.True(Contrast(ring, pane) >= 3, $"{theme}: ring {ring} on pane {pane} is {Contrast(ring, pane):0.0}:1");
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void Focused_nav_item_shows_a_ring_that_contrasts_with_the_window(string theme)
    {
        var (ring, bg) = Focused(theme, "general", v => Shown<Button>(v, b => b.Classes.Contains("nav")).Skip(1).First(),
            (v, _, r) => (Solid(r.BorderBrush), Token(v, "Bg")), "focus-nav");
        Assert.True(Contrast(ring, bg) >= 3, $"{theme}: ring {ring} on window {bg} is {Contrast(ring, bg):0.0}:1");
    }

    [Fact]
    public void Focused_segmented_chip_and_theme_chip_show_a_ring()
    {
        var chip = Focused("midnight", "stream", v => Shown<Button>(v, b => b.Classes.Contains("chip")).Skip(1).First(), (_, _, r) => Solid(r.BorderBrush), "focus-chip");
        var theme = Focused("midnight", "general", v => Shown<RadioButton>(v, b => b.Classes.Contains("chip")).Skip(1).First(), (_, _, r) => Solid(r.BorderBrush), "focus-themechip");
        Assert.NotEqual(default, chip);
        Assert.NotEqual(default, theme);
    }

    // The remap and audio-output dropdowns (own ComboBox template) and the banner's Install button get the same ring in every theme.
    [Theory]
    [MemberData(nameof(Themes))]
    public void Focused_remap_dropdown_shows_a_ring_that_contrasts_with_its_row(string theme)
    {
        var (ring, pane) = Focused(theme, "controller", v => Shown<ComboBox>(v).First(), (v, _, r) => (Solid(r.BorderBrush), Token(v, "Surface")), "focus-dd-remap");
        Assert.True(Contrast(ring, pane) >= 3, $"{theme}: ring {ring} on pane {pane} is {Contrast(ring, pane):0.0}:1");
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void Focused_audio_output_dropdown_shows_a_ring_that_contrasts_with_its_row(string theme)
    {
        var (ring, pane) = Focused(theme, "stream", v => Shown<ComboBox>(v, c => AutomationProperties.GetName(c) == "Audio output").Single(), (v, _, r) => (Solid(r.BorderBrush), Token(v, "Surface")), "focus-dd-audio");
        Assert.True(Contrast(ring, pane) >= 3, $"{theme}: ring {ring} on pane {pane} is {Contrast(ring, pane):0.0}:1");
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void Focused_banner_install_button_shows_a_ring_that_contrasts_with_the_banner(string theme)
    {
        var (ring, strip, fill) = FocusedIn(theme, () => new Kite.App.Controls.UpdateBanner(), () => Render.Fixtures.UpdateBannerShown().Update,
            v => Shown<Button>(v, b => b.Classes.Contains("install")).Single(),
            (v, b, r) => (Solid(r.BorderBrush), Token(v, "Surface2"), Solid(((Button)b).Background)), "focus-banner-install");
        Assert.NotEqual(fill, ring);
        Assert.True(Contrast(ring, strip) >= 3, $"{theme}: ring {ring} on banner {strip} is {Contrast(ring, strip):0.0}:1");
    }
}
