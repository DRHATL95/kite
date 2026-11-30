using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Kite.App.ViewModels;
using Kite.Core;
using Kite.Engine;

namespace Kite.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Dispatcher.UIThread.UnhandledException += (_, e) => Program.Log.Error("ui thread exception", e.Exception);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            KiteEngine? engine = null;
            try { engine = new KiteEngine { Log = msg => Program.Log.Error(msg) }; }
            catch (Exception e) { Program.Log.Error("engine unavailable", e); }
            var vm = new MainViewModel(engine);
            var window = new MainWindow { DataContext = vm };
            desktop.MainWindow = window;
            vm.OpenUrl = url => window.Launcher.LaunchUriAsync(new Uri(url));
            vm.CopyText = text => window.Clipboard is { } clipboard
                ? clipboard.SetTextAsync(text)
                : Task.FromException(new InvalidOperationException("no clipboard available"));
            desktop.Exit += (_, _) => vm.Dispose();

            void Show()
            {
                window.Show();
                if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                window.Activate();
            }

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
            started.Start();
    }
}
