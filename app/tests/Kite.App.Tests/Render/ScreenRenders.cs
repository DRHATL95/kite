using Avalonia.Controls;
using Kite.App.Views;
using SkiaSharp;

namespace Kite.App.Tests.Render;

/// <summary>
/// Renders each screen headlessly, in two themes, so a change can be looked at without launching the app.
/// Set KITE_RENDER_OUT to a folder to keep the PNGs as &lt;name&gt;-&lt;theme&gt;.png.
/// </summary>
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

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (var name in Screens.Keys)
            foreach (var theme in new[] { "midnight", "paper" })
                data.Add(name, theme);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Render(string name, string theme)
    {
        var (view, data) = Screens[name];
        var png = RenderHost.RenderPng(view, data(), theme);

        using var bitmap = SKBitmap.Decode(png);
        Assert.NotNull(bitmap);
        Assert.Equal((1024, 680), (bitmap.Width, bitmap.Height));
        var sampled = Enumerable.Range(0, 1024 / 8).SelectMany(x => Enumerable.Range(0, 680 / 8).Select(y => bitmap.GetPixel(x * 8, y * 8))).Distinct().Count();
        Assert.True(sampled > 1, $"{name}-{theme} is one solid colour");
        // The backdrop alone is a gradient, so "not one colour" is not enough: the view must have drawn on it.
        var backdrop = RenderHost.RenderPng(() => new Panel(), new object(), theme);
        Assert.NotEqual(backdrop, png);

        if (Environment.GetEnvironmentVariable("KITE_RENDER_OUT") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, $"{name}-{theme}.png"), png);
        }
    }
}
