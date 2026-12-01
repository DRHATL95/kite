using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Skia;
using Avalonia.Threading;
using Kite.App.Theming;

namespace Kite.App.Tests.Render;

/// <summary>The headless Avalonia app the renders run in: the real <c>App</c> (so its styles and fonts load) on Skia.</summary>
public static class RenderApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<global::Kite.App.App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>Draws one view off-screen, on the window background, and returns it as PNG bytes.</summary>
public static class RenderHost
{
    // One session for the whole test run: Avalonia allows a single application per process.
    private static readonly Lazy<HeadlessUnitTestSession> Session = new(() => HeadlessUnitTestSession.StartNew(typeof(RenderApp)));

    public static byte[] RenderPng(Func<Control> view, object dataContext, string theme = "midnight", int width = 1024, int height = 680) =>
        Session.Value.Dispatch(() => Render(view, dataContext, theme, width, height), CancellationToken.None).GetAwaiter().GetResult();

    private static byte[] Render(Func<Control> view, object dataContext, string theme, int width, int height)
    {
        ThemeService.Apply(theme);
        // MainWindow's backdrop (Bg→Bg2 wash, top glow) under the view, which brings its own DataContext from the window.
        var root = new Panel { Children = { Atmosphere("AtmosphereWash"), Atmosphere("AtmosphereGlow"), view() } };
        var window = new Window { Width = width, Height = height, Content = root, DataContext = dataContext };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame rendered");
        using var ms = new MemoryStream();
        frame.Save(ms, new PngBitmapEncoderOptions());
        window.Close();
        return ms.ToArray();
    }

    private static Border Atmosphere(string key)
    {
        var b = new Border { IsHitTestVisible = false };
        b.Bind(Border.BackgroundProperty, b.GetResourceObservable(key));
        return b;
    }
}
