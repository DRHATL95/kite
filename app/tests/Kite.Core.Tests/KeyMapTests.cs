using Kite.Core.Stream;

namespace Kite.Core.Tests;

public class KeyMapTests
{
    [Theory]
    [InlineData("A", "KeyA")]
    [InlineData("W", "KeyW")]
    [InlineData("Z", "KeyZ")]
    [InlineData("Digit1", "Digit1")]
    [InlineData("Space", "Space")]
    [InlineData("ArrowUp", "ArrowUp")]
    [InlineData("ControlLeft", "ControlLeft")]
    [InlineData("Enter", "Enter")]
    [InlineData("Backspace", "Backspace")]
    public void Avalonia_key_names_map_to_w3c_codes(string avalonia, string w3c) =>
        Assert.Equal(w3c, KeyMap.ToW3c(avalonia));

    [Fact]
    public void None_has_no_code() => Assert.Null(KeyMap.ToW3c("None"));

    [Theory]
    [InlineData("Escape", true)]
    [InlineData("Backquote", true)]
    [InlineData("F11", true)]
    [InlineData("KeyW", false)]
    [InlineData("W", false)]
    public void App_keys_are_not_forwarded(string key, bool app) => Assert.Equal(app, KeyMap.IsAppKey(key));
}
