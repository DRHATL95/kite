using System.Runtime.InteropServices;
using Kite.Core.Updates;

namespace Kite.Core.Tests;

public sealed class UpdateFeedTests
{
    const string Base = "https://github.com/DRHATL95/kite/releases/download/";

    public static TheoryData<string, string, string> Feeds => new()
    {
        { "nightly", "windows", Base + "preview-nightly-win" },
        { "nightly", "linux", Base + "preview-nightly-linux" },
        { "stable", "windows", Base + "preview-stable-win" },
        { "stable", "linux", Base + "preview-stable-linux" },
    };

    static OSPlatform Os(string name) => name == "windows" ? OSPlatform.Windows : OSPlatform.Linux;

    [Theory]
    [MemberData(nameof(Feeds))]
    public void Feed_url_per_channel_and_os(string channel, string os, string expected) =>
        Assert.Equal(expected, UpdateFeed.Url(channel, Os(os)));

    [Theory]
    [InlineData("")]
    [InlineData("beta")]
    [InlineData("NIGHTLY")]
    public void Unknown_channel_uses_stable(string channel) =>
        Assert.Equal(Base + "preview-stable-win", UpdateFeed.Url(channel, OSPlatform.Windows));

    [Fact]
    public void Mac_has_no_feed() =>
        Assert.Null(UpdateFeed.Url("nightly", OSPlatform.OSX));

    [Theory]
    [InlineData("nightly")]
    [InlineData("stable")]
    public void Feed_tags_start_with_prefix(string channel) =>
        Assert.StartsWith(Base + UpdateFeed.TagPrefix, UpdateFeed.Url(channel, OSPlatform.Linux));
}
