using Avalonia.Controls;
using Kite.App.Theming;

namespace Kite.App.Views;

public partial class WaitingView : UserControl
{
    public WaitingView()
    {
        InitializeComponent();
        Loops.WhileVisible(this);
        Entrance.WhenShown(this, () => Entrance.Run(Card, 0)); // the README's entrance, each time the screen comes into view
    }
}
