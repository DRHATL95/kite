using Kite.Core.Consoles;

namespace Kite.Core.Tests;

public sealed class ConsolePresentationTests
{
    [Theory]
    [InlineData("XboxSeriesX", "Xbox Series X")]
    [InlineData("XboxSeriesS", "Xbox Series S")]
    [InlineData("XboxOne", "Xbox One")]
    [InlineData("XboxOneS", "Xbox One S")]
    [InlineData("XboxOneX", "Xbox One X")]
    [InlineData("Xbox360", "Xbox360")]
    public void Type_labels_match_1x(string type, string label) =>
        Assert.Equal(label, ConsolePresentation.TypeLabel(type));

    [Theory]
    [InlineData("XboxSeriesX", ConsoleModel.SeriesX)]
    [InlineData("XboxSeriesS", ConsoleModel.SeriesS)]
    [InlineData("XboxOne", ConsoleModel.One)]
    [InlineData("XboxOneS", ConsoleModel.OneS)]
    [InlineData("XboxOneX", ConsoleModel.OneX)]
    [InlineData("Xbox360", ConsoleModel.Generic)]
    [InlineData("", ConsoleModel.Generic)]
    [InlineData("xboxseriesx", ConsoleModel.Generic)] // 1.x's lookup is case-sensitive too
    public void Art_model_matches_1x(string type, ConsoleModel model) =>
        Assert.Equal(model, ConsolePresentation.Model(type));

    [Theory]
    [InlineData("ON", "ON", "ready to stream", PowerTone.Success)]
    [InlineData("on", "ON", "ready to stream", PowerTone.Success)]
    [InlineData("Off", "OFFLINE", "offline", PowerTone.Danger)]
    public void Power_state_is_case_insensitive(string state, string badge, string line, PowerTone tone)
    {
        Assert.Equal(badge, ConsolePresentation.PowerBadge(state));
        Assert.Equal(line, ConsolePresentation.StatusLine(state));
        Assert.Equal(tone, ConsolePresentation.Tone(state));
    }

    [Theory]
    [InlineData("ConnectedStandby")]
    [InlineData("Weird")]
    [InlineData("")]
    public void Unknown_power_state_is_standby_and_connectable(string state)
    {
        Assert.Equal("STANDBY", ConsolePresentation.PowerBadge(state));
        Assert.Equal("asleep — wakes on connect", ConsolePresentation.StatusLine(state));
        Assert.Equal(PowerTone.Warn, ConsolePresentation.Tone(state));
        Assert.True(ConsolePresentation.IsConnectable(state));
    }

    [Theory]
    [InlineData("Off")]
    [InlineData("OFF")]
    public void Off_is_not_connectable(string state) =>
        Assert.False(ConsolePresentation.IsConnectable(state));
}
