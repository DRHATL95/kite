using System.Globalization;
using Kite.Core.Consoles;

namespace Kite.Core.Stream;

public static class StreamText
{
    public static string StatusLabel(StreamPhase phase) => phase switch
    {
        StreamPhase.Connecting => "Connecting",
        StreamPhase.Reconnecting => "Reconnecting",
        StreamPhase.Streaming => "Streaming",
        StreamPhase.Ended => "Idle",
        _ => "Failed",
    };

    public static string AttemptText(int n) => $"attempt {n}/3";

    public static PowerTone LossTone(float pct) => pct <= 2 ? PowerTone.Success : pct <= 5 ? PowerTone.Warn : PowerTone.Danger;

    public static string FormatFps(uint? fps) => fps is { } v ? v.ToString(CultureInfo.InvariantCulture) : "";

    public static string FormatLoss(float? pct) => pct is { } v ? v.ToString("0.0", CultureInfo.InvariantCulture) + "%" : "";

    public static string FormatRtt(float? ms) => ms is { } v ? Math.Round(v).ToString(CultureInfo.InvariantCulture) + "ms" : "";
}
