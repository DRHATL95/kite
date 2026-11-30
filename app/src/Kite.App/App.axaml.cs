using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using Kite.Core;

namespace Kite.App;

public partial class App : Application
{
    TrayIcon? _tray;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Dispatcher.UIThread.UnhandledException += (_, e) => Program.Log.Error("ui thread exception", e.Exception);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;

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
            _tray = new TrayIcon
            {
                Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://Kite.App/Assets/kite.ico"))),
                ToolTipText = AppPaths.DisplayName,
                Menu = new NativeMenu { show, quit },
            };
            _tray.Clicked += (_, _) => Show();
            desktop.Exit += (_, _) => _tray.Dispose();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
