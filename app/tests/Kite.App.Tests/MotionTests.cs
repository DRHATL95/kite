using Kite.App;

namespace Kite.App.Tests;

public sealed class MotionTests
{
    [Theory]
    [InlineData("[KDE]\nAnimationDurationFactor=0\n", true)]
    [InlineData("[General]\nColorScheme=Breeze\n\n[KDE]\r\nAnimationDurationFactor=0\r\nwidgetStyle=Breeze\n", true)]
    [InlineData("[KDE]\nAnimationDurationFactor=0.0\n", true)]
    [InlineData("[KDE]\nAnimationDurationFactor=0.5\n", false)]
    [InlineData("[KDE]\nAnimationDurationFactor=1\n", false)]
    [InlineData("[KDE]\nwidgetStyle=Breeze\n", false)]
    [InlineData("[Other]\nAnimationDurationFactor=0\n", false)]
    [InlineData("[KDE]\nSomething=1\n[Other]\nAnimationDurationFactor=0\n", false)]
    [InlineData("", false)]
    public void Kde_reduced_only_for_a_zero_factor_in_the_KDE_section(string text, bool expected) =>
        Assert.Equal(expected, Motion.KdeReduced(text));

    [Theory]
    [InlineData("false\n", true)]
    [InlineData("false", true)]
    [InlineData("true\n", false)]
    [InlineData("", false)]
    [InlineData("\n", false)]
    public void Gnome_reduced_only_when_animations_are_disabled(string output, bool expected) =>
        Assert.Equal(expected, Motion.GnomeReduced(output));
}
