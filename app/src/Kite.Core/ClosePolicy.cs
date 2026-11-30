namespace Kite.Core;

public static class ClosePolicy
{
    /// <summary>
    /// True when closing the window should hide it to the tray instead of exiting.
    /// <paramref name="userClosedWindow"/> is false for OS shutdown, app shutdown and owner closes, which must not be blocked.
    /// </summary>
    public static bool HideToTray(bool minimizeToTray, bool quitRequested, bool userClosedWindow) =>
        minimizeToTray && !quitRequested && userClosedWindow;
}
