using Avalonia.Controls;
using Kite.App.Theming;

namespace Kite.App.Views;

public partial class LoginView : UserControl
{
    public LoginView()
    {
        InitializeComponent();
        // The README's entrance, 40 ms apart, each time the screen comes into view.
        Entrance.WhenShown(this, () =>
        {
            Control[] parts = [Kicker, Wordmark, Subtitle, SignInCard, ThemeRow];
            for (var i = 0; i < parts.Length; i++) Entrance.Run(parts[i], i);
        });
    }
}
