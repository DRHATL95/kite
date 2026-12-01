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
    UpdateInfo? pending;

    /// <summary>False under <c>dotnet run</c> or a portable copy, so the update UI hides.</summary>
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
        // InstallAsync must only ever apply the result of the most recent check, whatever this one finds.
        (pendingManager, pending) = (null, null);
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
            (pendingManager, pending) = (manager, info);
            return info.TargetFullRelease.Version.ToString();
        }
        catch (Exception e)
        {
            log.Error($"update check failed ({channel})", e);
            return null;
        }
    }

    /// <summary>Downloads the pending update (progress 0-100 is marshalled through <c>post</c>) and restarts into it. Throws on failure.</summary>
    public async Task InstallAsync(Action<int> progress)
    {
        if (pendingManager is null || pending is null) throw new InvalidOperationException("no update pending");
        await pendingManager.DownloadUpdatesAsync(pending, p => post(() => progress(p)));
        pendingManager.ApplyUpdatesAndRestart(pending.TargetFullRelease);
    }
}
