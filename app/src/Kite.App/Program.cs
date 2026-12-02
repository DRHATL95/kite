using Avalonia;
using Kite.Core;
using Kite.Core.Logging;
using Kite.Core.Settings;
using Kite.Engine;
using Velopack;

namespace Kite.App;

internal static class Program
{
    public static FileLog Log { get; } = new(AppPaths.LogDir);

    /// <summary>The running copy's claim on being the only one; <c>App</c> listens on it for "show yourself".</summary>
    public static SingleInstance? Instance { get; private set; }
    public static KiteSettings Settings { get; private set; } = new();

    // The one settings file handle: every save goes through UpdateSettings.
    static readonly SettingsStore Store = new(AppPaths.SettingsFile, AppPaths.LegacyFile)
    {
        DefaultChannel = AppPaths.DefaultUpdateChannel,
        OnIoError = (op, e) => Log.Error($"settings {op} failed", e),
        OnBackedUp = path => Log.Info($"unreadable settings file backed up to {path}"),
    };

    /// <summary>Applies <paramref name="change"/>, normalizes, saves (a failure is logged) and makes it current.</summary>
    public static void UpdateSettings(Func<KiteSettings, KiteSettings> change)
    {
        var next = SettingsRules.Normalize(change(Settings));
        Store.Save(next);
        Settings = next;
    }

    [STAThread]
    public static void Main(string[] args)
    {
        // First, before anything else: Velopack's install/update hooks may exit or restart the process.
        VelopackApp.Build().Run();

        using var instance = SingleInstance.TryAcquire(AppPaths.InstanceName);
        if (instance is null)
        {
            var reached = SingleInstance.SignalExisting(AppPaths.InstanceName, TimeSpan.FromSeconds(2));
            Log.Info(reached ? "already running; asked it to show" : "already running; could not reach it");
            return;
        }
        Instance = instance;

        // First, so no app line is written unredacted while libkite is loadable. Any probe
        // failure (library missing, bad image, missing entry point, ...) means "redaction unavailable".
        try
        {
            KiteEngine.Redact("");
            Log.Redact = KiteEngine.Redact;
        }
        catch (Exception) { }

        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("unhandled exception", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => Log.Error("unobserved task exception", e.Exception);

        SettingsSource source;
        (Settings, source) = Store.Load();

        try { KiteEngine.LogToDir(AppPaths.LogDir, Settings.LogVerbose); }
        catch (Exception e) { Log.Error("engine logging unavailable", e); }

        Log.Info($"startup, settings: {source}");
        if (source == SettingsSource.LegacyUnreadable)
            Log.Info("1.x settings unreadable; the import is abandoned once settings are first saved");
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Also used by the visual designer.
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect();
}
