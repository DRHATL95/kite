using Avalonia.Controls;
using Kite.App.Theming;

namespace Kite.App.Views;

public partial class SignInFailedView : UserControl
{
    public SignInFailedView()
    {
        InitializeComponent();
        Entrance.WhenShown(this, () => Entrance.Run(Card, 0)); // the README's entrance, each time the screen comes into view
    }
}
