using Kite.Core.Consoles;
using Kite.Core.SignIn;

namespace Kite.Core.Tests;

public sealed class SignInFlowStreamTests
{
    private const string Json =
        """[{"serverId":"F1","deviceName":"Den","consoleType":"XboxOne","powerState":"On","isDevKit":false,"playPath":"/p"},{"serverId":"F2","deviceName":"Off","consoleType":"XboxOne","powerState":"Off","isDevKit":false,"playPath":"/q"}]""";

    private static SignInFlow OnList()
    {
        var f = new SignInFlow();
        f.Start();
        f.OnSignedIn();
        f.OnConsoles(Json);
        return f;
    }

    private static SignInFlow Streaming()
    {
        var f = OnList();
        f.PlayClicked(f.Consoles[0]);
        return f;
    }

    [Fact]
    public void Play_goes_to_stream_and_connects()
    {
        var f = OnList();
        Assert.Equal(EngineCommand.Connect, f.PlayClicked(f.Consoles[0]));
        Assert.Equal(Screen.Stream, f.Screen);
        Assert.Equal(f.Consoles[0], f.StreamTarget);
    }

    [Fact]
    public void Play_on_offline_console_is_ignored()
    {
        var f = OnList();
        Assert.Equal(EngineCommand.None, f.PlayClicked(f.Consoles[1]));
        Assert.Equal(Screen.Consoles, f.Screen);
        Assert.Null(f.StreamTarget);
    }

    [Fact]
    public void Play_while_signing_out_is_ignored()
    {
        var f = OnList();
        f.SignOutClicked();
        Assert.Equal(EngineCommand.None, f.PlayClicked(f.Consoles[0]));
        Assert.Equal(Screen.Consoles, f.Screen);
    }

    [Fact]
    public void Play_right_after_a_stream_works_while_the_list_refreshes()
    {
        var f = Streaming();
        f.StreamEnded(null);
        Assert.True(f.ConsolesLoading);
        Assert.Equal(EngineCommand.Connect, f.PlayClicked(f.Consoles[0]));
        Assert.False(f.IsBusy);
        f.OnConsoles(Json); // late result is ignored on the stream screen
        Assert.Equal(Screen.Stream, f.Screen);
    }

    [Fact]
    public void Play_while_streaming_is_ignored()
    {
        var f = Streaming();
        Assert.Equal(EngineCommand.None, f.PlayClicked(f.Consoles[0]));
        Assert.Equal(Screen.Stream, f.Screen);
    }

    [Fact]
    public void Stream_end_returns_to_list_with_banner()
    {
        var f = Streaming();
        Assert.Equal(EngineCommand.ListConsoles, f.StreamEnded("boom"));
        Assert.Equal(Screen.Consoles, f.Screen);
        Assert.Equal("boom", f.Banner);
        Assert.Null(f.Error);
        Assert.Null(f.StreamTarget);
        Assert.True(f.ConsolesLoading);
        f.DismissBanner();
        Assert.Null(f.Banner);
    }

    [Fact]
    public void Stream_end_outside_stream_is_ignored()
    {
        var f = OnList();
        Assert.Equal(EngineCommand.None, f.StreamEnded("x"));
        Assert.Null(f.Banner);
    }

    [Fact]
    public void Sign_in_and_console_events_are_ignored_while_streaming()
    {
        var f = Streaming();
        Assert.Equal(EngineCommand.None, f.OnSignedIn());
        Assert.Equal(EngineCommand.None, f.OnSignedOut());
        f.OnConsoles("[]");
        f.OnError("x");
        f.OnSignInUrl("u");
        Assert.Equal(EngineCommand.None, f.RefreshClicked());
        Assert.Equal(EngineCommand.None, f.SignOutClicked());
        Assert.Equal(Screen.Stream, f.Screen);
        Assert.Single(f.Consoles, c => c.ServerId == "F1");
        Assert.Null(f.Error);
    }

    [Fact]
    public void Play_clears_old_banner()
    {
        var f = Streaming();
        f.StreamEnded("old");
        f.OnConsoles(Json);
        f.PlayClicked(f.Consoles[0]);
        Assert.Null(f.Banner);
    }

    private static SignInFlow RefreshThenPlay()
    {
        var f = OnList();
        f.RefreshClicked();
        f.PlayClicked(f.Consoles[0]);
        return f;
    }

    [Fact]
    public void An_abandoned_refresh_error_is_swallowed_once()
    {
        var f = RefreshThenPlay();
        Assert.True(f.TakeAbandonedError());
        Assert.False(f.TakeAbandonedError());
    }

    [Fact]
    public void An_abandoned_refresh_result_clears_the_debt_without_touching_the_next_refresh()
    {
        var f = RefreshThenPlay();
        f.OnConsoles("[]");
        Assert.False(f.TakeAbandonedError());
        f.StreamEnded(null);
        Assert.True(f.ConsolesLoading);
    }

    [Fact]
    public void A_normal_stream_error_is_not_owed_to_anyone()
    {
        var f = Streaming();
        Assert.False(f.TakeAbandonedError());
    }
}
