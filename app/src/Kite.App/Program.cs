using Avalonia;
using Kite.Core;
using Kite.Core.Logging;
using Kite.Core.Settings;
using Kite.Engine;

namespace Kite.App;

internal static class Program
{
    public static FileLog Log { get; } = new(AppPaths.LogDir);
    public static KiteSettings Settings { get; private set; } = new();

    [STAThread]
    public static void Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("unhandled exception", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => Log.Error("unobserved task exception", e.Exception);

        SettingsSource source;
        (Settings, source) = new SettingsStore(AppPaths.SettingsFile, AppPaths.LegacyFile).Load();

        try
        {
            KiteEngine.LogToDir(AppPaths.LogDir, Settings.LogVerbose);
            Log.Redact = KiteEngine.Redact; // only once the library is known to load
        }
        catch (Exception e) { Log.Error("engine logging unavailable", e); }

        Log.Info($"startup, settings: {source}");
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Also used by the visual designer.
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect();
}
