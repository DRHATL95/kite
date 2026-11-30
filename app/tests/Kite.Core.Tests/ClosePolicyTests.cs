using Kite.Core;

namespace Kite.Core.Tests;

public sealed class ClosePolicyTests
{
    [Theory]
    [InlineData(false, false, true, false)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, true, true)]
    [InlineData(true, true, true, false)]
    public void Close_hides_only_when_setting_on_and_not_quitting(bool minimizeToTray, bool quitRequested, bool userClosed, bool expected) =>
        Assert.Equal(expected, ClosePolicy.HideToTray(minimizeToTray, quitRequested, userClosed));

    [Fact]
    public void Close_never_hides_when_not_user_initiated() =>
        Assert.False(ClosePolicy.HideToTray(minimizeToTray: true, quitRequested: false, userClosedWindow: false));
}
