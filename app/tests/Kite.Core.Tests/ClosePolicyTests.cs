using Kite.Core;

namespace Kite.Core.Tests;

public sealed class ClosePolicyTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public void Close_hides_only_when_setting_on_and_not_quitting(bool minimizeToTray, bool quitRequested, bool expected) =>
        Assert.Equal(expected, ClosePolicy.HideToTray(minimizeToTray, quitRequested));
}
