using Kite.Core.Consoles;

namespace Kite.Core.Stream;

public enum StreamPhase { Connecting, Reconnecting, Streaming, Failed, Ended }

public enum StepState { Pending, Active, Done, NotApplicable }

public enum StreamCommand { None, Disconnect, SetVideo }

/// <summary>Mirrors libkite's <c>KiteEndReason</c> (same values).</summary>
public enum EndReason { None = 0, HostClosed = 1, ConsoleDisconnected = 2, MediaNeverStarted = 3, MediaStalled = 4, ConnectionFailed = 5 }

/// <summary>Core-side copy of Engine's <c>KiteStats</c>; Core cannot reference Kite.Engine.</summary>
public readonly record struct StreamStats(
    uint BitrateKbps, uint Fps, uint FreezeCount, ulong FramesDecoded,
    float LossPct, float JitterMs, uint RttMs, ulong Nacks, ulong Plis, uint Width, uint Height);

/// <summary>
/// One stream attempt, from Play to its end. Pure state: no async, timers or events.
/// Rule: after Ended or Failed every event and action is ignored.
/// </summary>
public sealed class StreamSession(XboxConsole console, bool audioOnly)
{
    private const string DefaultFailure = "The connection failed. Please try again.";

    private bool _connected;
    private bool _firstFrame;
    private bool _toggling;

    public StreamPhase Phase { get; private set; } = StreamPhase.Connecting;
    public int Attempt { get; private set; }
    public bool VideoHidden { get; private set; }
    public bool AudioOnly { get; } = audioOnly;
    public StreamStats? Stats { get; private set; }
    public string? EndMessage { get; private set; }

    public string Title => $"Waking {(string.IsNullOrWhiteSpace(console.DeviceName) ? "Xbox" : console.DeviceName)}";
    public string Subtitle => $"{ConsolePresentation.TypeLabel(console.ConsoleType)} · negotiating connection";

    // No video is shown when the stream is audio-only, or the user hid it (libkite stops decoding; the session stays).
    private bool NoVideo => AudioOnly || VideoHidden;
    private bool Finished => Phase is StreamPhase.Failed or StreamPhase.Ended;

    /// <summary>FPS and loss are video measures (as in 1.x): hidden with no video. RTT stays.</summary>
    public bool ShowVideoStats => !NoVideo;

    public StepState SessionStep => StepState.Done;
    public StepState HandshakeStep => _connected ? StepState.Done : StepState.Active;
    public StepState VideoStep => NoVideo ? StepState.NotApplicable
        : _firstFrame ? StepState.Done
        : _connected ? StepState.Active : StepState.Pending;

    public bool ShowSplash => Phase switch
    {
        StreamPhase.Connecting or StreamPhase.Reconnecting => true,
        StreamPhase.Streaming => NoVideo ? !_connected : !_firstFrame,
        _ => false,
    };

    /// <summary>
    /// Sent before each connect attempt. It is not a failure path; failures arrive as Disconnected.
    /// <see cref="ToggleVideo"/> sends none: libkite hides video without a new session.
    /// </summary>
    public void OnConnecting()
    {
        if (Finished) return;
        _connected = false;
        _firstFrame = false;
    }

    public void OnConnected()
    {
        if (Finished) return;
        _connected = true;
        Phase = StreamPhase.Streaming;
    }

    public void OnFirstFrame()
    {
        if (Finished) return;
        _connected = true;
        _firstFrame = true;
        Phase = StreamPhase.Streaming;
    }

    public void OnReconnecting(int attempt)
    {
        if (Finished) return;
        Phase = StreamPhase.Reconnecting;
        Attempt = attempt;
        _connected = false;
        _firstFrame = false;
    }

    public void OnStats(StreamStats stats)
    {
        if (!Finished) Stats = stats;
    }

    public void OnDisconnected(EndReason reason, string? detail)
    {
        if (Finished) return;
        // HostClosed only follows our own kite_disconnect, which DisconnectClicked/CancelClicked already ended.
        // Events carry no stream id, so on a live session it is a stale one from the previous stream.
        if (reason == EndReason.HostClosed) return;
        Phase = StreamPhase.Failed;
        EndMessage = reason switch
        {
            EndReason.ConsoleDisconnected => "Console disconnected — it may have been powered off, put in standby, or taken over by another user.",
            EndReason.MediaNeverStarted or EndReason.MediaStalled => "Couldn't get video from the console. It may be unresponsive — try restarting the console.",
            _ => DefaultFailure,
        };
    }

    /// <summary>While Streaming libkite keeps streaming after an Error, so it is ignored.</summary>
    public void OnError(string message)
    {
        if (Phase is not (StreamPhase.Connecting or StreamPhase.Reconnecting)) return;
        Phase = StreamPhase.Failed;
        EndMessage = DefaultFailure;
    }

    public StreamCommand DisconnectClicked() => End();

    public StreamCommand CancelClicked() => End();

    /// <summary>True when <see cref="ToggleVideo"/> would be accepted.</summary>
    public bool CanToggleVideo => Phase == StreamPhase.Streaming && !AudioOnly;

    /// <summary>Hide or show video. Instant: the session stays up, so no splash and no reconnect follow.</summary>
    public StreamCommand ToggleVideo()
    {
        if (!CanToggleVideo) return StreamCommand.None;
        _toggling = true; // until the engine has taken it (see ToggleFailed)
        VideoHidden = !VideoHidden;
        return StreamCommand.SetVideo;
    }

    /// <summary>
    /// The engine refused the <see cref="ToggleVideo"/> just sent: undo the flip. Call it only straight after that
    /// toggle; without one it is a no-op.
    /// </summary>
    public void ToggleFailed()
    {
        if (!_toggling) return;
        _toggling = false;
        VideoHidden = !VideoHidden;
    }

    private StreamCommand End()
    {
        if (Finished) return StreamCommand.None;
        Phase = StreamPhase.Ended;
        return StreamCommand.Disconnect;
    }
}
