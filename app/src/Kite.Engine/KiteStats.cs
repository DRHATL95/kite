namespace Kite.Engine;

public readonly record struct KiteStats(
    uint BitrateKbps, uint Fps, uint FreezeCount, ulong FramesDecoded,
    float LossPct, float JitterMs, uint RttMs, ulong Nacks, ulong Plis, uint Width, uint Height);
