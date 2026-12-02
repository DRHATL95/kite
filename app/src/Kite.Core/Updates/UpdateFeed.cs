using System.Runtime.InteropServices;

namespace Kite.Core.Updates;

/// <summary>Where each Preview channel publishes its Velopack feed: one GitHub release tag per channel and OS.</summary>
public static class UpdateFeed
{
    public const string TagPrefix = "preview-";

    const string Base = "https://github.com/DRHATL95/kite/releases/download/";

    /// <summary>The feed folder for <paramref name="channel"/> on <paramref name="os"/>; anything but "nightly" means stable. Null where Preview has no build (macOS).</summary>
    public static string? Url(string channel, OSPlatform os)
    {
        var osName = os == OSPlatform.Windows ? "win" : os == OSPlatform.Linux ? "linux" : null;
        return osName is null ? null : $"{Base}{TagPrefix}{(channel == "nightly" ? "nightly" : "stable")}-{osName}";
    }
}
