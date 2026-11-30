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

        // Load() has no "imported" signal; infer it from the own file's absence beforehand.
        var hadOwn = File.Exists(AppPaths.SettingsFile);
        Settings = new SettingsStore(AppPaths.SettingsFile, AppPaths.LegacyFile).Load();
        if (!hadOwn && File.Exists(AppPaths.SettingsFile) && File.Exists(AppPaths.LegacyFile))
            Log.Info("imported 1.x settings");

        try { KiteEngine.LogToDir(AppPaths.LogDir, Settings.LogVerbose); }
        catch (Exception e) { Log.Error("engine logging unavailable", e); }

        Log.Info("startup");
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Also used by the visual designer.
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect();
}
