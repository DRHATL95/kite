using Avalonia;
using Avalonia.Automation;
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

    private static IEnumerable<T> Shown<T>(Visual v, Func<T, bool>? where = null) where T : Visual =>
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
}
