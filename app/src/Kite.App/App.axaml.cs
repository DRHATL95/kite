using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using System.Diagnostics;
using Kite.App.Theming;
using Kite.App.Updates;
using Kite.App.ViewModels;
using Kite.App.Views;
using Kite.Core;
using Kite.Engine;

namespace Kite.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        ThemeService.Apply(Program.Settings.Theme); // before the first window exists
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Dispatcher.UIThread.UnhandledException += (_, e) => Program.Log.Error("ui thread exception", e.Exception);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            KiteEngine? engine = null;
            try { engine = new KiteEngine { Log = msg => Program.Log.Error(msg) }; }
            catch (Exception e) { Program.Log.Error("engine unavailable", e); }
            VideoControl.Engine = engine;
            var updater = new VelopackUpdater(action => Dispatcher.UIThread.Post(action), Program.Log);
            var update = new UpdateViewModel(updater.IsInstalled, () => Program.Settings.UpdateChannel, updater.CheckAsync,
                updater.InstallAsync, (message, e) => Program.Log.Error(message, e));
            var vm = new MainViewModel(engine, update);
            var window = new MainWindow { DataContext = vm };
            if (Motion.Reduced) window.Classes.Add("reduced-motion"); // see Motion: loops are declared under :not(.reduced-motion)
            desktop.MainWindow = window;
            vm.OpenUrl = url => window.Launcher.LaunchUriAsync(new Uri(url));
            vm.CopyText = text => window.Clipboard is { } clipboard
                ? clipboard.SetTextAsync(text)
                : Task.FromException(new InvalidOperationException("no clipboard available"));
            vm.ToggleFullscreen = window.ToggleFullscreen;
            vm.RevealFile = path => _ = RevealAsync(window, path);
            vm.Settings.OpenLogDir = () => _ = OpenLogDirAsync(window);
            desktop.Exit += (_, _) => vm.Dispose();

            void Show()
            {
                window.Show();
                if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                window.Activate();
            }

            Program.Instance?.Listen(() => Dispatcher.UIThread.Post(Show));

            var show = new NativeMenuItem($"Show {AppPaths.DisplayName}");
            show.Click += (_, _) => Show();
            var quit = new NativeMenuItem("Quit");
            quit.Click += (_, _) =>
            {
                window.QuitRequested = true;
                desktop.Shutdown();
            };
            var tray = new TrayIcon
            {
                Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://Kite.App/Assets/kite.ico"))),
                IsVisible = true,
                ToolTipText = AppPaths.DisplayName,
                Menu = new NativeMenu { show, quit },
            };
            tray.Clicked += (_, _) => Show();
            // Registering attaches it (creates the platform icon); Avalonia disposes registered icons on shutdown.
            TrayIcon.SetIcons(this, new TrayIcons { tray });
        }
        base.OnFrameworkInitializationCompleted();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow.DataContext: MainViewModel started })
        {
            started.Start();
            // After the window is up; the check is silent when nothing is found.
            if (started.Update.CanUpdate)
                Dispatcher.UIThread.Post(() => _ = started.Update.CheckOnLaunch(), DispatcherPriority.Background);
        }
    }

    /// <summary>2.0 writes redacted logs continuously, so "Export" just opens their folder.</summary>
    private static async Task OpenLogDirAsync(TopLevel top)
    {
        try
        {
            await top.Launcher.LaunchDirectoryInfoAsync(Directory.CreateDirectory(AppPaths.LogDir));
        }
        catch (Exception e)
        {
            Program.Log.Error("opening the log folder failed", e);
        }
    }

    /// <summary>Windows: Explorer with the clip selected. Elsewhere the Launcher can only open its folder.</summary>
    private static async Task RevealAsync(TopLevel top, string path)
    {
        try
        {
            if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false })?.Dispose();
            else if (Path.GetDirectoryName(path) is { } dir) await top.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(dir));
        }
        catch (Exception e)
        {
            Program.Log.Error("revealing the clip failed", e);
        }
    }
}
