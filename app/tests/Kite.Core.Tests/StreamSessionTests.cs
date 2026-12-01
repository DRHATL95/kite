using Kite.Core.Consoles;
using Kite.Core.Stream;

namespace Kite.Core.Tests;

public sealed class StreamSessionTests
{
    private static readonly XboxConsole Den = new("F1", "Den", "XboxSeriesX", "On", false, "/p");

    private static StreamSession New(bool audioOnly = false) => new(Den, audioOnly);

    private static StreamSession Live()
    {
        var s = New();
        s.OnConnecting();
        s.OnConnected();
        s.OnFirstFrame();
        return s;
    }

    [Fact]
    public void Starts_connecting_with_splash_and_texts()
    {
        var s = New();
        Assert.Equal(StreamPhase.Connecting, s.Phase);
        Assert.True(s.ShowSplash);
        Assert.Equal("Waking Den", s.Title);
        Assert.Equal("Xbox Series X · negotiating connection", s.Subtitle);
        Assert.Equal("Waking Xbox", new StreamSession(Den with { DeviceName = "" }, false).Title);
    }

    [Fact]
    public void Steps_follow_connected_and_first_frame()
    {
        var s = New();
        Assert.Equal((StepState.Done, StepState.Active, StepState.Pending), (s.SessionStep, s.HandshakeStep, s.VideoStep));
        s.OnConnected();
        Assert.Equal((StepState.Done, StepState.Done, StepState.Active), (s.SessionStep, s.HandshakeStep, s.VideoStep));
        Assert.True(s.ShowSplash);
        s.OnFirstFrame();
        Assert.Equal(StepState.Done, s.VideoStep);
        Assert.False(s.ShowSplash);
        Assert.Equal(StreamPhase.Streaming, s.Phase);
    }

    [Fact]
    public void Audio_only_has_no_video_step()
    {
        var s = New(audioOnly: true);
        Assert.Equal(StepState.NotApplicable, s.VideoStep);
        Assert.True(s.ShowSplash);
        s.OnConnected();
        Assert.Equal(StepState.NotApplicable, s.VideoStep);
        Assert.False(s.ShowSplash);
    }

    [Fact]
    public void Audio_only_goes_live_on_first_audio_without_waiting_for_video()
    {
        // libkite sends FirstFrame on the first audio packet in audio-only; no video event ever comes.
        var s = New(audioOnly: true);
        s.OnFirstFrame();
        Assert.False(s.ShowSplash);
        Assert.Equal(StreamPhase.Streaming, s.Phase);
        Assert.Equal(StepState.Done, s.HandshakeStep);
    }

    [Fact]
    public void Fps_and_loss_show_only_with_video()
    {
        Assert.True(New().ShowVideoStats);
        Assert.False(New(audioOnly: true).ShowVideoStats);
        var s = Live();
        s.ToggleVideo();                       // hidden video is not decoded: no fps to show
        Assert.False(s.ShowVideoStats);
    }

    [Fact]
    public void Reconnecting_resets_handshake_and_video()
    {
        var s = Live();
        s.OnReconnecting(2);
        Assert.Equal(StreamPhase.Reconnecting, s.Phase);
        Assert.Equal(2, s.Attempt);
        Assert.Equal(StepState.Active, s.HandshakeStep);
        Assert.Equal(StepState.Pending, s.VideoStep);
        Assert.True(s.ShowSplash);
        s.OnConnecting();
        Assert.Equal(StreamPhase.Reconnecting, s.Phase);
        s.OnConnected();
        Assert.Equal(StreamPhase.Streaming, s.Phase);
    }

    [Theory]
    [InlineData(EndReason.ConsoleDisconnected, StreamPhase.Failed, "Console disconnected — it may have been powered off, put in standby, or taken over by another user.")]
    [InlineData(EndReason.MediaNeverStarted, StreamPhase.Failed, "Couldn't get video from the console. It may be unresponsive — try restarting the console.")]
    [InlineData(EndReason.MediaStalled, StreamPhase.Failed, "Couldn't get video from the console. It may be unresponsive — try restarting the console.")]
    [InlineData(EndReason.ConnectionFailed, StreamPhase.Failed, "The connection failed. Please try again.")]
    [InlineData(EndReason.None, StreamPhase.Failed, "The connection failed. Please try again.")]
    public void End_reason_messages_match_1x(EndReason reason, StreamPhase phase, string? message)
    {
        var s = Live();
        s.OnDisconnected(reason, null);
        Assert.Equal(phase, s.Phase);
        Assert.Equal(message, s.EndMessage);
        Assert.False(s.ShowSplash);
    }

    [Fact]
    public void Stale_host_closed_does_not_end_a_new_session()
    {
        var s = New();
        s.OnDisconnected(EndReason.HostClosed, null);
        Assert.Equal(StreamPhase.Connecting, s.Phase);
        s.OnConnected();
        s.OnDisconnected(EndReason.HostClosed, null);
        Assert.Equal(StreamPhase.Streaming, s.Phase);
        Assert.Null(s.EndMessage);
    }

    [Fact]
    public void Toggle_takes_effect_at_once_with_no_reconnect()
    {
        var s = Live();
        Assert.Equal(StreamCommand.SetVideo, s.ToggleVideo());
        Assert.True(s.VideoHidden);
        Assert.True(s.CanToggleVideo);         // nothing to wait for: a double click toggles back
        Assert.Equal(StreamCommand.SetVideo, s.ToggleVideo());
        Assert.False(s.VideoHidden);
    }

    [Fact]
    public void Error_while_connecting_or_reconnecting_fails()
    {
        var a = New();
        a.OnError("x");
        Assert.Equal(StreamPhase.Failed, a.Phase);
        Assert.Equal("The connection failed. Please try again.", a.EndMessage);

        var b = Live();
        b.OnReconnecting(1);
        b.OnError("x");
        Assert.Equal(StreamPhase.Failed, b.Phase);
    }

    [Fact]
    public void Error_while_streaming_keeps_streaming()
    {
        var s = Live();
        s.OnError("x");
        Assert.Equal(StreamPhase.Streaming, s.Phase);
        Assert.Null(s.EndMessage);
    }

    [Fact]
    public void Late_events_after_end_are_ignored()
    {
        foreach (var end in new Action<StreamSession>[] { s => s.DisconnectClicked(), s => s.OnDisconnected(EndReason.ConnectionFailed, null) })
        {
            var s = Live();
            end(s);
            var phase = s.Phase;
            var msg = s.EndMessage;
            s.OnConnecting();
            s.OnConnected();
            s.OnFirstFrame();
            s.OnReconnecting(3);
            s.OnError("x");
            s.OnStats(default);
            s.OnDisconnected(EndReason.HostClosed, null);
            Assert.Equal(StreamCommand.None, s.ToggleVideo());
            Assert.Equal(StreamCommand.None, s.DisconnectClicked());
            Assert.Equal(StreamCommand.None, s.CancelClicked());
            Assert.Equal(phase, s.Phase);
            Assert.Equal(msg, s.EndMessage);
            Assert.Null(s.Stats);
            Assert.Equal(0, s.Attempt);
        }
    }

    [Fact]
    public void Disconnect_and_cancel_end_at_once()
    {
        var a = Live();
        Assert.Equal(StreamCommand.Disconnect, a.DisconnectClicked());
        Assert.Equal(StreamPhase.Ended, a.Phase);
        Assert.Null(a.EndMessage);

        var b = New();
        Assert.Equal(StreamCommand.Disconnect, b.CancelClicked());
        Assert.Equal(StreamPhase.Ended, b.Phase);
    }

    [Fact]
    public void Stats_are_kept()
    {
        var s = Live();
        var st = new StreamStats(1, 60, 0, 10, 0.5f, 1, 20, 0, 0, 1920, 1080);
        s.OnStats(st);
        Assert.Equal(st, s.Stats);
    }

    [Fact]
    public void Toggle_video_flips_and_returns_set_video()
    {
        var s = Live();
        Assert.Equal(StreamCommand.SetVideo, s.ToggleVideo());
        Assert.True(s.VideoHidden);
        Assert.Equal(StreamCommand.SetVideo, s.ToggleVideo());
        Assert.False(s.VideoHidden);
    }

    [Fact]
    public void Toggle_video_is_ignored_when_audio_only_or_not_streaming()
    {
        Assert.Equal(StreamCommand.None, New().ToggleVideo());
        var a = New(audioOnly: true);
        a.OnConnected();
        Assert.Equal(StreamCommand.None, a.ToggleVideo());
        Assert.False(a.VideoHidden);
    }

    [Fact]
    public void Video_toggle_shows_no_splash_and_stays_streaming()
    {
        var s = Live();
        s.ToggleVideo();                       // hide: libkite stops decoding, the session stays
        Assert.Equal(StreamPhase.Streaming, s.Phase);
        Assert.False(s.ShowSplash);
        Assert.Equal(StepState.NotApplicable, s.VideoStep);
        s.OnError("x");
        Assert.Equal(StreamPhase.Streaming, s.Phase);

        s.ToggleVideo();                       // show: the picture returns with the next keyframe
        Assert.Equal(StreamPhase.Streaming, s.Phase);
        Assert.False(s.ShowSplash);
        Assert.Equal(StepState.Done, s.VideoStep);
    }

    [Fact]
    public void A_reconnect_while_hidden_ends_its_splash_on_sound_and_show_needs_none()
    {
        var s = Live();
        s.ToggleVideo();
        s.OnReconnecting(1);
        Assert.True(s.ShowSplash);
        s.OnConnecting();
        s.OnConnected();
        Assert.False(s.ShowSplash);            // hidden: no video awaited
        s.OnFirstFrame();                      // libkite sends it on the first sound while nothing is decoded
        s.ToggleVideo();
        Assert.False(s.ShowSplash);
        Assert.Equal(StepState.Done, s.VideoStep);
    }

    [Fact]
    public void Toggle_failed_reverts_the_flip_and_allows_another_toggle()
    {
        var s = Live();
        Assert.Equal(StreamCommand.SetVideo, s.ToggleVideo());
        s.ToggleFailed();
        Assert.False(s.VideoHidden);
        Assert.Equal(StreamCommand.SetVideo, s.ToggleVideo());
        Assert.True(s.VideoHidden);
    }

    [Fact]
    public void Toggle_failed_without_a_toggle_in_flight_is_a_no_op()
    {
        var s = Live();
        s.ToggleFailed();
        Assert.False(s.VideoHidden);
    }

    [Fact]
    public void Can_toggle_video_only_while_streaming()
    {
        var s = new StreamSession(new XboxConsole("F1", "Den", "XboxSeriesX", "On", false, "/p"), false);
        Assert.False(s.CanToggleVideo);
        s = Live();
        Assert.True(s.CanToggleVideo);
        s.ToggleVideo();
        Assert.True(s.CanToggleVideo);
        s.OnReconnecting(1);
        Assert.False(s.CanToggleVideo);
        s.OnConnected();
        Assert.True(s.CanToggleVideo);
    }
}
