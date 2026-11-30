using Avalonia.Controls;
using Kite.Core;

namespace Kite.App;

public partial class MainWindow : Window
{
    public bool QuitRequested { get; set; }

    public MainWindow() => InitializeComponent();

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (ClosePolicy.HideToTray(Program.Settings.MinimizeToTray, QuitRequested, e.CloseReason == WindowCloseReason.WindowClosing))
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }
}
