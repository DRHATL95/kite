using Avalonia.Controls;
using Kite.App.Views;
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
        ["waiting"] = (() => new WaitingView(), Fixtures.Waiting),
        ["signin-failed"] = (() => new SignInFailedView(), Fixtures.SignInFailed),
        ["console-list"] = (() => new ConsoleListView(), Fixtures.ConsoleListDefault),
        ["connecting"] = (() => new StreamView(), Fixtures.Connecting),
        ["stream-hud"] = (() => new StreamView(), Fixtures.StreamHud),
        ["audio-only"] = (() => new StreamView(), Fixtures.AudioOnly),
        ["settings-general"] = (() => new SettingsView(), () => Fixtures.Settings("general")),
        ["settings-stream"] = (() => new SettingsView(), () => Fixtures.Settings("stream")),
        ["settings-controller"] = (() => new SettingsView(), () => Fixtures.Settings("controller")),
        ["settings-about"] = (() => new SettingsView(), () => Fixtures.Settings("about")),
        ["settings-diagnostics"] = (() => new SettingsView(), () => Fixtures.Settings("diagnostics")),
    };

    // Rows are (screen, theme, width, height). Every screen runs at the default size in both themes; later tasks
    // add the sizes they need (the smallest window, 1920x1080) as extra rows.
    public static TheoryData<string, string, int, int> Cases()
    {
        var data = new TheoryData<string, string, int, int>();
        foreach (var name in Screens.Keys)
            foreach (var theme in new[] { "midnight", "paper" })
                data.Add(name, theme, RenderHost.DefaultWidth, RenderHost.DefaultHeight);
        data.Add("console-list", "midnight", 800, 560);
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
        using var blank = SKBitmap.Decode(RenderHost.RenderPng(() => new Panel(), new object(), theme, width, height));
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
