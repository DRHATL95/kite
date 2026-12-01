using Kite.Core.Consoles;
using Kite.Core.Stream;

namespace Kite.Core.Tests;

public sealed class StreamTextTests
{
    [Theory]
    [InlineData(StreamPhase.Connecting, "Connecting")]
    [InlineData(StreamPhase.Reconnecting, "Reconnecting")]
    [InlineData(StreamPhase.Streaming, "Streaming")]
    [InlineData(StreamPhase.Failed, "Failed")]
    [InlineData(StreamPhase.Ended, "Idle")]
    public void Status_labels(StreamPhase phase, string label) => Assert.Equal(label, StreamText.StatusLabel(phase));

    [Fact]
    public void Attempt_text() => Assert.Equal("attempt 2/3 DELIBERATE-BREAK", StreamText.AttemptText(2));

    [Theory]
    [InlineData(0f, PowerTone.Success)]
    [InlineData(2f, PowerTone.Success)]
    [InlineData(2.1f, PowerTone.Warn)]
    [InlineData(5f, PowerTone.Warn)]
    [InlineData(5.1f, PowerTone.Danger)]
    public void Loss_tone(float pct, PowerTone tone) => Assert.Equal(tone, StreamText.LossTone(pct));

    [Fact]
    public void Formats()
    {
        Assert.Equal("60", StreamText.FormatFps(60));
        Assert.Equal("1.5%", StreamText.FormatLoss(1.46f));
        Assert.Equal("23ms", StreamText.FormatRtt(22.6f));
    }

    [Fact]
    public void Missing_values_format_empty()
    {
        Assert.Equal("", StreamText.FormatFps(null));
        Assert.Equal("", StreamText.FormatLoss(null));
        Assert.Equal("", StreamText.FormatRtt(null));
    }
}
