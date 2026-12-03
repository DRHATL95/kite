using Kite.Core.Settings;

namespace Kite.Core.Tests;

public sealed class SettingsNavTests
{
    [Fact]
    public void Settings_nav_order_and_default()
    {
        Assert.Equal(["general", "stream", "controller", "about", "diagnostics"], SettingsNav.Categories.Select(c => c.Id));
        Assert.Equal(["General", "Stream", "Controller", "About", "Diagnostics"], SettingsNav.Categories.Select(c => c.Label));
        Assert.Equal("general", SettingsNav.Default);
        Assert.True(SettingsNav.IsValid("about"));
        Assert.False(SettingsNav.IsValid("nope"));
        Assert.Equal(["Auto", "High", "Medium", "Low"], StreamQualities.Labels);
    }
}
