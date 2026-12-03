using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kite.App.Controls;
using Kite.App.Tests.Render;
using Kite.App.ViewModels;
using Kite.App.Views;

namespace Kite.App.Tests;

/// <summary>
/// The smallest window every screen stays readable in: MainWindow's MinWidth x MinHeight, found by rendering each screen at candidate sizes
/// (see the live-pass report). 880 is where the console list's two columns hold a row's name and "STANDBY / Xbox Series X" whole next to
/// a "Living Room"-sized hero name; the height is where the tallest card (sign-in waiting, with its error line) fits under the update banner.
/// </summary>
[Collection(AvaloniaCollection.Name)]
public sealed class MinimumWindowTests
{
    public const int MinWidth = 880, MinHeight = 600;

    [Fact]
    public void MainWindow_cannot_be_resized_below_the_minimum() => RenderHost.Run(() =>
    {
        var window = new MainWindow();
        Assert.Equal((double)MinWidth, window.MinWidth);
        Assert.Equal((double)MinHeight, window.MinHeight);
    });

    private static T Show<T>(Func<Control> make, Func<object> data, int width, int height, bool banner, Func<Control, Control, T> read) => RenderHost.Run(() =>
    {
        var screen = make();
        screen.DataContext = data();
        var root = new DockPanel();
        if (banner)
        {
            var b = new UpdateBanner { DataContext = Fixtures.UpdateBannerShown().Update };
            DockPanel.SetDock(b, Dock.Top);
            root.Children.Add(b);
        }
        root.Children.Add(screen);
        var window = new Window { Width = width, Height = height, Content = root };
        try
        {
            window.Show();
            for (var i = 0; i < 12; i++) { Thread.Sleep(20); Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
            return read(screen, root);
        }
        finally
        {
            window.Close();
        }
    });

    // A card screen is clipped when its card is shorter than it wants to be; find the smallest window height (steps of 4) at which it is not.
    // Fitting at MinHeight is all the tests need (one render); the scan (~50 renders) runs only to report the height a failing card needs.
    private static int RequiredHeight(Func<Control> make, Func<object> data, bool banner)
    {
        var natural = Show(make, data, MinWidth, 1400, false, (v, _) => v.FindControl<Control>("Card")!.Bounds.Height);
        bool Fits(int h) => Show(make, data, MinWidth, h, banner, (v, _) => v.FindControl<Control>("Card")!.Bounds.Height >= natural - 0.5);
        if (Fits(MinHeight)) return MinHeight;
        for (var h = 400; h <= 1000; h += 4)
            if (Fits(h)) return h;
        return int.MaxValue;
    }

    [Fact]
    public void The_sign_in_cards_fit_the_minimum_with_the_update_banner()
    {
        var waiting = RequiredHeight(() => new WaitingView(), Fixtures.WaitingError, banner: true);
        var failed = RequiredHeight(() => new SignInFailedView(), Fixtures.SignInFailed, banner: true);
        Assert.True(waiting <= MinHeight, $"the waiting card (with its error line and the update banner) needs {waiting} px of window height, the minimum is {MinHeight}");
        Assert.True(failed <= MinHeight, $"the failed card (with the update banner) needs {failed} px of window height, the minimum is {MinHeight}");
    }

    [Fact]
    public void The_login_column_fits_the_minimum_with_the_update_banner()
    {
        bool Fits(int h) => Show(() => new LoginView(), Fixtures.LoginError, MinWidth, h, true, (v, _) =>
            v.FindControl<Control>("Kicker")!.TranslatePoint(new Point(0, 0), v)!.Value.Y >= 0
            && v.FindControl<Control>("ThemeRow")!.TranslatePoint(new Point(0, 40), v)!.Value.Y <= v.Bounds.Height);
        if (Fits(MinHeight)) return; // the scan below only reports the height needed when it does not fit
        for (var h = 400; h <= 1000; h += 4)
            if (Fits(h)) { Assert.True(h <= MinHeight, $"the login column (with an error and the update banner) needs {h} px of window height, the minimum is {MinHeight}"); return; }
        Assert.Fail("the login column never fits");
    }
}
