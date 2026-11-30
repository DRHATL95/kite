namespace Kite.Engine;

// Values mirror crates/libkite/include/kite.h.
public enum KiteEventKind
{
    SignInUrl = 1,
    SignedIn = 2,
    SignedOut = 3,
    Consoles = 4,
    Connecting = 5,
    Connected = 6,
    FirstFrame = 7,
    Reconnecting = 8,
    Stats = 9,
    Disconnected = 10,
    Error = 11,
    ClipSaved = 12,
    AudioOutputs = 13,
}

public enum KiteEndReason
{
    None = 0,
    HostClosed = 1,
    ConsoleDisconnected = 2,
    MediaNeverStarted = 3,
    MediaStalled = 4,
    ConnectionFailed = 5,
}

public enum KiteStatus
{
    Ok = 0,
    InvalidHandle = 1,
    InvalidArgument = 2,
    NotConnected = 3,
    Unsupported = 4,
    Failed = 5,
    Unmapped = 6,
}

public enum KiteQuality
{
    Auto = 0,
    High = 1,
    Medium = 2,
    Low = 3,
}

/// <summary><see cref="Stats"/> is set on <see cref="KiteEventKind.Stats"/> events only.</summary>
public readonly record struct KiteEvent(KiteEventKind Kind, string? Text, uint Attempt, KiteEndReason EndReason, KiteStats? Stats = null);
