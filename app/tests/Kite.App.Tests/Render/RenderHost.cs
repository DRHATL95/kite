using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Skia;
using Avalonia.Threading;
using Kite.App.Theming;
using Kite.App.ViewModels;

namespace Kite.App.Tests.Render;

/// <summary>The headless Avalonia app the renders run in: the real <c>App</c> (so its styles and fonts load) on Skia.</summary>
public static class RenderApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<global::Kite.App.App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// Runs Avalonia work on the one headless session (see <see cref="AvaloniaCollection"/>) and draws a view
/// off-screen, on the window background, to PNG bytes.
/// </summary>
public static class RenderHost
{
    public const int DefaultWidth = 1024, DefaultHeight = 680;

    // One session for the whole test run: Avalonia allows a single application per process.
    private static readonly Lazy<HeadlessUnitTestSession> Session = new(() => HeadlessUnitTestSession.StartNew(typeof(RenderApp)));

    [ThreadStatic] private static bool _onSession;

    /// <summary>
    /// Runs <paramref name="work"/> on the session's UI thread; an exception it throws is rethrown here.
    /// Called from inside a Run it just runs the work, so a whole test body can be one Run around RenderPng calls.
    /// </summary>
    public static T Run<T>(Func<T> work)
    {
        if (_onSession) return work();
        return Session.Value.Dispatch(() =>
        {
            _onSession = true;
            try { return work(); }
            finally { _onSession = false; }
        }, CancellationToken.None).GetAwaiter().GetResult();
    }

    public static void Run(Action work) => Run(() =>
    {
        work();
        return 0;
    });

    public static byte[] RenderPng(Func<Control> view, object dataContext, string theme = "midnight", int width = DefaultWidth, int height = DefaultHeight, bool settle = true) =>
        Run(() => Render(view, dataContext, theme, width, height, settle));

    private static byte[] Render(Func<Control> view, object dataContext, string theme, int width, int height, bool settle)
    {
        ThemeService.Apply(theme);
        // MainWindow's backdrop (Bg→Bg2 wash, top glow) under the view, which brings its own DataContext from the window.
        // The failed sign-in screen swaps the Accent glow for the Bad one, as MainWindow does.
        var glow = dataContext is MainViewModel { IsFailed: true } ? "AtmosphereGlowBad" : "AtmosphereGlow";
        var root = new Panel { Children = { Atmosphere("AtmosphereWash"), Atmosphere(glow), view() } };
        var window = new Window { Width = width, Height = height, Content = root, DataContext = dataContext };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            // Entrance animations run on wall-clock time: let them finish (the longest, a staggered row, ends at ~0.6 s) so the frame is the settled screen.
            for (var i = 0; settle && i < 35; i++)
            {
                Thread.Sleep(20);
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
            using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame rendered");
            using var ms = new MemoryStream();
            frame.Save(ms, new PngBitmapEncoderOptions());
            return ms.ToArray();
        }
        finally
        {
            window.Close();
        }
    }

    private static Border Atmosphere(string key)
    {
        var b = new Border { IsHitTestVisible = false };
        b.Bind(Border.BackgroundProperty, b.GetResourceObservable(key));
        return b;
    }
}
