// THROWAWAY Phase 0 spike 1a (Kite 2.0): one OpenGlControlBase, a button over it,
// Rust drawing into the control's GL context. Prints pacing numbers once a second.
//
// Env: KITE_SPIKE_MODE=windowed|max|full   KITE_SPIKE_JITTER=1   KITE_SPIKE_SECONDS=n (auto-exit)
//      KITE_SPIKE_LIVE=1 (real console)    KITE_SPIKE_SWDEC=1 (software decode)
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

// KITE_SPIKE_COMP=swapchain|lowlatency picks one of Avalonia's two opt-in Windows presentation paths.
var win32 = Environment.GetEnvironmentVariable("KITE_SPIKE_COMP") switch
{
    "swapchain" => new Win32PlatformOptions { UseCompositionSwapChain = true },
    "lowlatency" => new Win32PlatformOptions { CompositionMode = [Win32CompositionMode.LowLatencyDxgiSwapChain] },
    _ => new Win32PlatformOptions(),
};
// Velopack install/update hooks must run before any UI starts.
Velopack.VelopackApp.Build().Run();
// SPIKE: KITE_SPIKE_UPDATE_URL=<feed> makes an installed build update itself and restart.
if (Environment.GetEnvironmentVariable("KITE_SPIKE_UPDATE_URL") is { } feed)
{
    var log = Path.Combine(Path.GetTempPath(), "kite-velopack.log");
    try
    {
        var mgr = new Velopack.UpdateManager(feed);
        File.AppendAllText(log, $"running {mgr.CurrentVersion}, checking {feed}\n");
        var update = mgr.CheckForUpdatesAsync().GetAwaiter().GetResult();
        if (update != null)
        {
            File.AppendAllText(log, $"update offered: {update.TargetFullRelease.Version}\n");
            mgr.DownloadUpdatesAsync(update).GetAwaiter().GetResult();
            mgr.ApplyUpdatesAndRestart(update);
        }
        else File.AppendAllText(log, "up to date\n");
    }
    catch (Exception e) { File.AppendAllText(log, $"update FAILED: {e.Message}\n"); }
}
AppBuilder.Configure<App>().UsePlatformDetect().With(win32).StartWithClassicDesktopLifetime(args);

[StructLayout(LayoutKind.Sequential)]
struct Stats
{
    public double Seconds;
    public ulong Produced, Presented, Callbacks;
    public double PresentFps;
    public float PresentP50, PresentP95, PresentP99, PresentMax, CallbackP95, CallbackMax;
}

static unsafe partial class Native
{
    [LibraryImport("kite_spike")] public static partial void kite_spike_start(int jitter);
    [LibraryImport("kite_spike")] public static partial int kite_spike_connect();
    [LibraryImport("kite_spike")] public static partial void kite_spike_disconnect();
    [LibraryImport("kite_spike")] public static partial int kite_spike_gl_init(delegate* unmanaged[Cdecl]<byte*, nint> loader);
    [LibraryImport("kite_spike")] public static partial void kite_spike_render(uint fbo, int w, int h);
    [LibraryImport("kite_spike")] public static partial void kite_spike_gl_deinit();
    [LibraryImport("kite_spike")] public static partial void kite_spike_stats(Stats* stats, int reset);
}

unsafe class VideoControl : OpenGlControlBase
{
    static GlInterface? s_gl; // only read by Loader during kite_spike_gl_init

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    static nint Loader(byte* name) => s_gl!.GetProcAddress(Marshal.PtrToStringAnsi((nint)name)!);

    protected override void OnOpenGlInit(GlInterface gl)
    {
        s_gl = gl;
        Console.WriteLine($"[spike] Avalonia GL: {GlVersion.Type} {GlVersion.Major}.{GlVersion.Minor}");
        if (Native.kite_spike_gl_init(&Loader) != 0) Console.WriteLine("[spike] gl init FAILED");
    }

    protected override void OnOpenGlRender(GlInterface gl, int fb)
    {
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        Native.kite_spike_render((uint)fb, (int)(Bounds.Width * scale), (int)(Bounds.Height * scale));
        RequestNextFrameRendering();
    }

    protected override void OnOpenGlDeinit(GlInterface gl) => Native.kite_spike_gl_deinit();
}

class App : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public override unsafe void OnFrameworkInitializationCompleted()
    {
        var lifetime = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
        var clicks = 0;
        var button = new Button { Content = "Button over video (clicks: 0)" };
        button.Click += (_, _) => button.Content = $"Button over video (clicks: {++clicks})";
        var fullscreen = new Button { Content = "Fullscreen (F11)" };
        var hud = new TextBlock { Foreground = Brushes.White, FontFamily = new FontFamily("Consolas") };
        var overlay = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Children = { button, fullscreen, new Border { Background = new SolidColorBrush(Colors.Black, 0.6), Padding = new Thickness(8), Child = hud } },
        };
        var window = new Window
        {
            Title = "Kite 2.0 spike 1a", Width = 1280, Height = 720, Background = Brushes.Black,
            Content = new Panel { Children = { new VideoControl(), overlay } },
        };
        void ToggleFullscreen() =>
            window.WindowState = window.WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;
        fullscreen.Click += (_, _) => ToggleFullscreen();
        window.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.F11) ToggleFullscreen(); };

        var mode = Environment.GetEnvironmentVariable("KITE_SPIKE_MODE") ?? "windowed";
        window.WindowState = mode switch { "max" => WindowState.Maximized, "full" => WindowState.FullScreen, _ => WindowState.Normal };
        var limit = int.TryParse(Environment.GetEnvironmentVariable("KITE_SPIKE_SECONDS"), out var s) ? s : 0;
        var jitter = Environment.GetEnvironmentVariable("KITE_SPIKE_JITTER") == "1" ? 1 : 0;
        // KITE_SPIKE_LIVE=1: stream the real console (spike 1b) instead of synthetic frames.
        var live = Environment.GetEnvironmentVariable("KITE_SPIKE_LIVE") == "1";
        if (live)
        {
            Task.Run(() => { if (Native.kite_spike_connect() != 0) Console.WriteLine("[spike] connect FAILED"); });
            window.Closing += (_, _) => Native.kite_spike_disconnect();
        }
        else Native.kite_spike_start(jitter);

        var proc = Process.GetCurrentProcess();
        var lastCpu = proc.TotalProcessorTime;
        var ticks = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            ticks++;
            Stats st;
            // The first 2 s are start-up (shader compile, first layout): reset and skip them.
            Native.kite_spike_stats(&st, ticks == 2 ? 1 : 0);
            proc.Refresh();
            var cpu = proc.TotalProcessorTime;
            var cpuPct = (cpu - lastCpu).TotalMilliseconds / 10.0 / Environment.ProcessorCount; // % of the whole machine over ~1 s
            lastCpu = cpu;
            var line = $"{Environment.GetEnvironmentVariable("KITE_SPIKE_COMP") ?? "default"} {mode}{(jitter == 1 ? "+jitter" : "")} t={st.Seconds,5:F1}s produced={st.Produced} presented={st.Presented} " +
                       $"fps={st.PresentFps:F2} frame p50={st.PresentP50:F2} p95={st.PresentP95:F2} p99={st.PresentP99:F2} max={st.PresentMax:F2} ms | " +
                       $"callbacks={st.Callbacks} p95={st.CallbackP95:F2} max={st.CallbackMax:F2} ms | " +
                       $"cpu={cpuPct:F1}% ws={proc.WorkingSet64 / 1048576} MB private={proc.PrivateMemorySize64 / 1048576} MB " +
                       $"size={window.ClientSize.Width:F0}x{window.ClientSize.Height:F0}@{window.RenderScaling:F2}";
            hud.Text = line.Replace(" | ", "\n");
            if (ticks > 2) Console.WriteLine("[spike] " + line);
            if (limit > 0 && ticks >= limit + 2) window.Close();
        };
        timer.Start();

        lifetime.MainWindow = window;
        base.OnFrameworkInitializationCompleted();
    }
}
