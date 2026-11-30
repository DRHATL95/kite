namespace Kite.Engine;

/// <summary>A libkite call returned a non-Ok status.</summary>
public sealed class KiteException(KiteStatus status, string message) : Exception(message)
{
    public KiteStatus Status { get; } = status;
}
