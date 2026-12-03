using System.Runtime.InteropServices;
using Kite.Core.Logging;
using Kite.Core.Updates;
using Velopack;
using Velopack.Sources;

namespace Kite.App.Updates;

/// <summary>The only Velopack user besides <c>Program.Main</c>: a thin adapter the update view model drives through delegates.</summary>
public sealed class VelopackUpdater(Action<Action> post, FileLog log)
{
    UpdateManager? pendingManager;

    /// <summary>False when not running from a Velopack install (e.g. under <c>dotnet run</c> or an unpacked build), so the update UI hides. A Velopack Portable.zip is an install and is updatable.</summary>
    public bool IsInstalled
    {
        get
        {
            try { return new UpdateManager("https://invalid.invalid/").IsInstalled; }
            catch (Exception) { return false; }
        }
    }

    /// <summary>The newer version on <paramref name="channel"/>'s feed, or null (none, no feed, not installed, or the check failed, which is logged).</summary>
    public async Task<string?> CheckAsync(string channel, bool allowDowngrade)
    {
        // InstallAsync must only ever act on the most recent check's feed and options, whatever this one finds.
        pendingManager = null;
        try
        {
            var os = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? OSPlatform.Windows
                : RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? OSPlatform.Linux : OSPlatform.OSX;
            var url = UpdateFeed.Url(channel, os);
            if (url is null) return null;

            var manager = new UpdateManager(new SimpleWebSource(url), new UpdateOptions { AllowVersionDowngrade = allowDowngrade });
            if (!manager.IsInstalled) return null;

            var info = await manager.CheckForUpdatesAsync();
            if (info is null) return null;
            pendingManager = manager;
            return info.TargetFullRelease.Version.ToString();
        }
        catch (Exception e)
        {
            log.Error($"update check failed ({channel})", e);
            return null;
        }
    }

    /// <summary>
    /// Re-checks the last check's feed (a later nightly may have pruned the package the banner was built from, so the banner's version
    /// can differ from what installs), downloads it (progress 0-100 is marshalled through <c>post</c>) and restarts into it. Throws on failure.
    /// </summary>
    public async Task InstallAsync(Action<int> progress)
    {
        var manager = pendingManager ?? throw new InvalidOperationException("no update pending");
        var pending = await manager.CheckForUpdatesAsync() ?? throw new InvalidOperationException("no update pending");
        await manager.DownloadUpdatesAsync(pending, p => post(() => progress(p)));
        manager.ApplyUpdatesAndRestart(pending.TargetFullRelease);
    }
}
