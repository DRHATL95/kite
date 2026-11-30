namespace Kite.Core;

public static class ClosePolicy
{
    /// <summary>True when closing the window should hide it to the tray instead of exiting.</summary>
    public static bool HideToTray(bool minimizeToTray, bool quitRequested) => minimizeToTray && !quitRequested;
}
