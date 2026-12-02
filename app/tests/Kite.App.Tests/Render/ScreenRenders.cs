using Avalonia.Controls;
using Kite.App.Controls;
using Kite.App.Views;
using Kite.Core.Consoles;
using SkiaSharp;

namespace Kite.App.Tests.Render;

/// <summary>
/// Renders each screen headlessly, in two themes, so a change can be looked at without launching the app.
/// Set KITE_RENDER_OUT to a folder to keep the PNGs as &lt;name&gt;-&lt;theme&gt;.png.
/// </summary>
[Collection(AvaloniaCollection.Name)]
public sealed class ScreenRenders
{
    // Every named fixture: the view to show and the view model it binds to. The view model is built inside
    // the factory, so each render gets its own.
    private static readonly Dictionary<string, (Func<Control> View, Func<object> Data)> Screens = new()
    {
        ["login"] = (() => new LoginView(), Fixtures.Login),
        ["login-checking"] = (() => new LoginView(), Fixtures.LoginChecking),
        ["login-error"] = (() => new LoginView(), Fixtures.LoginError),
        ["waiting"] = (() => new WaitingView(), Fixtures.Waiting),
        ["waiting-error"] = (() => new WaitingView(), Fixtures.WaitingError),
        ["signin-failed"] = (() => new SignInFailedView(), Fixtures.SignInFailed),
        ["console-list"] = (() => new ConsoleListView(), Fixtures.ConsoleListDefault),
        ["console-list-one"] = (() => new ConsoleListView(), Fixtures.ConsoleListOne),
        ["console-list-six"] = (() => new ConsoleListView(), Fixtures.ConsoleListSix),
        ["console-list-longname"] = (() => new ConsoleListView(), Fixtures.ConsoleListLongName),
        ["console-list-alloff"] = (() => new ConsoleListView(), Fixtures.ConsoleListAllOff),
        ["console-list-loading"] = (() => new ConsoleListView(), Fixtures.ConsoleListLoading),
        ["console-list-empty"] = (() => new ConsoleListView(), () => Fixtures.ConsoleList()),
        ["console-list-error"] = (() => new ConsoleListView(), Fixtures.ConsoleListError),
        ["console-list-banner"] = (() => new ConsoleListView(), Fixtures.ConsoleListBannerRefreshing),
        ["connecting"] = (() => new StreamView(), Fixtures.Connecting),
        ["reconnecting"] = (() => new StreamView(), Fixtures.Reconnecting),
        ["stream-hud"] = (() => new StreamView(), Fixtures.StreamHud),
        ["stream-clip"] = (() => new StreamView(), Fixtures.StreamClip),
        ["audio-only"] = (() => new StreamView(), Fixtures.AudioOnly),
        ["audio-only-hud"] = (() => new StreamView(), Fixtures.AudioOnlyHud),
        ["settings-general"] = (() => new SettingsView(), () => Fixtures.SettingsLikeReadme("general")),
        ["settings-stream"] = (() => new SettingsView(), () => Fixtures.SettingsLikeReadme("stream")),
        ["settings-controller"] = (() => new SettingsView(), Fixtures.SettingsControllerOverridden),
        ["settings-about"] = (() => new SettingsView(), () => Fixtures.SettingsLikeReadme("about")),
        ["settings-diagnostics"] = (() => new SettingsView(), () => Fixtures.SettingsLikeReadme("diagnostics")),
        ["update-banner"] = (BannerOverList, Fixtures.UpdateBannerShown),
        ["toast"] = (() => new ToastHost { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center }, Fixtures.ToastWithReveal),
        ["model-sheet"] = (ModelSheet, () => new object()),
    };

    // MainWindow docks the update banner above the screen; it shows over the console list.
    private static DockPanel BannerOverList()
    {
        var banner = new UpdateBanner();
        banner.Bind(Control.DataContextProperty, new Avalonia.Data.Binding("Update"));
        DockPanel.SetDock(banner, Dock.Top);
        return new DockPanel { Children = { banner, new ConsoleListView() } };
    }

    // Every model (columns) in every power state (rows: On, Standby, Off) on the themed surface.
    private static Grid ModelSheet()
    {
        var grid = new Grid { Margin = new Avalonia.Thickness(16) };
        var models = Enum.GetValues<ConsoleModel>();
        for (var i = 0; i < models.Length; i++) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        var tones = new[] { PowerTone.Success, PowerTone.Warn, PowerTone.Danger };
        for (var r = 0; r < tones.Length; r++) grid.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        for (var r = 0; r < tones.Length; r++)
            for (var c = 0; c < models.Length; c++)
            {
                var cell = new Border { Margin = new Avalonia.Thickness(4), CornerRadius = new Avalonia.CornerRadius(12), Child = new ConsoleArt { Model = models[c], Tone = tones[r] } };
                cell.Bind(Border.BackgroundProperty, cell.GetResourceObservable("Surface"));
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        return grid;
    }

    // Rows are (screen, theme, width, height). Every screen runs at the default size in both themes, and at the window minimum
    // (MinimumWindowTests.MinWidth x MinHeight) in midnight; a few add the other sizes they need (1920x1080, paper at the minimum).
    public static TheoryData<string, string, int, int> Cases()
    {
        var data = new TheoryData<string, string, int, int>();
        foreach (var name in Screens.Keys)
            foreach (var theme in new[] { "midnight", "paper" })
                data.Add(name, theme, RenderHost.DefaultWidth, RenderHost.DefaultHeight);
        // The smallest window MainWindow allows: every screen, midnight.
        foreach (var name in Screens.Keys)
            data.Add(name, "midnight", MinimumWindowTests.MinWidth, MinimumWindowTests.MinHeight);
        data.Add("console-list", "midnight", 1920, 1080);
        data.Add("console-list-one", "midnight", 1920, 1080); // one console: the card stays centred and 534 px wide
        data.Add("console-list", "paper", MinimumWindowTests.MinWidth, MinimumWindowTests.MinHeight);
        data.Add("settings-general", "paper", MinimumWindowTests.MinWidth, MinimumWindowTests.MinHeight);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Render(string name, string theme, int width, int height) => RenderHost.Run(() =>
    {
        // All on the session thread: the fixture, the view and the blank baseline create Avalonia objects.
        var (view, data) = Screens[name];
        var png = RenderHost.RenderPng(view, data(), theme, width, height);

        using var bitmap = SKBitmap.Decode(png);
        Assert.NotNull(bitmap);
        Assert.Equal((width, height), (bitmap.Width, bitmap.Height));

        // The backdrop alone is a gradient, so "not one colour" proves nothing: the view must have drawn over it.
        // Count what differs from a blank render of the same theme and size, and require more than one colour in it.
        using var blank = SKBitmap.Decode(RenderHost.RenderPng(() => new Panel(), new object(), theme, width, height, settle: false)); // nothing to animate
        Assert.Equal((width, height), (blank.Width, blank.Height));
        var drawn = bitmap.Pixels.Zip(blank.Pixels).Where(p => p.First != p.Second).Select(p => p.First).ToList();
        Assert.True(drawn.Count > bitmap.Pixels.Length / 100, $"{name}-{theme} {width}x{height}: the view drew almost nothing ({drawn.Count} pixels)");
        Assert.True(drawn.Distinct().Count() > 1, $"{name}-{theme} {width}x{height}: the view is one solid colour");

        if (Environment.GetEnvironmentVariable("KITE_RENDER_OUT") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            var size = (width, height) == (RenderHost.DefaultWidth, RenderHost.DefaultHeight) ? "" : $"-{width}x{height}";
            File.WriteAllBytes(Path.Combine(dir, $"{name}-{theme}{size}.png"), png);
        }
    });
}
