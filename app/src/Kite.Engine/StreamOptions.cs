namespace Kite.Engine;

/// <param name="Quality">A <see cref="KiteQuality"/> value.</param>
/// <param name="ClipSeconds">0 turns clipping off; at most 60.</param>
/// <param name="AudioDevice">Output device name as AudioOutputs lists it; null or "" is the default.</param>
public sealed record StreamOptions(uint Quality, bool AudioOnly, float Volume, uint ClipSeconds, string? AudioDevice);
