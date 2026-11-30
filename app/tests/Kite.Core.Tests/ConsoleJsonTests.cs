using Kite.Core.Consoles;

namespace Kite.Core.Tests;

public sealed class ConsoleJsonTests
{
    [Fact]
    public void Parses_libkite_consoles_event()
    {
        const string json = """
            [{"serverId":"F1","deviceName":"Living Room","consoleType":"XboxSeriesX","powerState":"On","isDevKit":false,"playPath":"/p/1"},
             {"serverId":"F2","deviceName":"Den","consoleType":"XboxOne","powerState":"Off","isDevKit":true,"playPath":"/p/2"}]
            """;
        Assert.True(ConsoleJson.TryParse(json, out var consoles));
        Assert.Equal(
            [new XboxConsole("F1", "Living Room", "XboxSeriesX", "On", false, "/p/1"),
             new XboxConsole("F2", "Den", "XboxOne", "Off", true, "/p/2")],
            consoles);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[{")]
    [InlineData("not json")]
    public void Malformed_json_is_rejected(string json)
    {
        Assert.False(ConsoleJson.TryParse(json, out var consoles));
        Assert.Empty(consoles);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("\"x\"")]
    [InlineData("null")]
    [InlineData("7")]
    public void Non_array_is_rejected(string json)
    {
        Assert.False(ConsoleJson.TryParse(json, out var consoles));
        Assert.Empty(consoles);
    }

    [Fact]
    public void Missing_fields_default()
    {
        Assert.True(ConsoleJson.TryParse("""[{"serverId":"F1"},{"deviceName":null}]""", out var consoles));
        Assert.Equal(new XboxConsole("F1", "", "", "", false, ""), consoles[0]);
        Assert.Equal(new XboxConsole("", "", "", "", false, ""), consoles[1]);
    }

    [Fact]
    public void Null_and_non_object_elements_and_wrong_typed_fields_are_skipped()
    {
        Assert.True(ConsoleJson.TryParse("""[null, 3, {"serverId":5}, {"isDevKit":"yes"}, {"serverId":"ok"}]""", out var consoles));
        Assert.Equal("ok", Assert.Single(consoles).ServerId);
    }

    [Fact]
    public void Empty_array_is_valid()
    {
        Assert.True(ConsoleJson.TryParse("[]", out var consoles));
        Assert.Empty(consoles);
    }
}
