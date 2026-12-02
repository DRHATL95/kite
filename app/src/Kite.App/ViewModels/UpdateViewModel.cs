using System.Windows.Input;
using Kite.App.Mvvm;

namespace Kite.App.ViewModels;

/// <summary>
/// 1.x's <c>updateStore</c>: the update banner and Settings' "Check for updates" row. Every method is a no-op
/// unless <paramref name="canUpdate"/> (an installed build). The updater keeps one unsynchronised pending
/// update, so checks run one at a time and neither overlaps an install.
/// </summary>
public sealed class UpdateViewModel : ObservableObject
{
    private readonly Func<string> _channel;
    private readonly Func<string, bool, Task<string?>> _check;
    private readonly Func<Action<int>, Task> _install;
    private readonly Action<string, Exception?>? _logError;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly RelayCommand _installCommand, _checkCommand;
    private int _checksInFlight;
    private string? _available, _error;
    private bool _installing, _checking, _upToDate;
    private int _progress;

    public UpdateViewModel(bool canUpdate, Func<string> channel, Func<string, bool, Task<string?>> check,
        Func<Action<int>, Task> install, Action<string, Exception?>? logError = null)
    {
        CanUpdate = canUpdate;
        _channel = channel;
        _check = check;
        _install = install;
        _logError = logError;
        _installCommand = new(() => _ = Install(), () => CanUpdate && !_installing && _checksInFlight == 0);
        _checkCommand = new(() => _ = CheckNow(), () => CanUpdate && !_checking && !_installing);
        LaterCommand = new RelayCommand(Dismiss);
    }

    public bool CanUpdate { get; }
    public string? Available => _available;
    public bool Installing => _installing;
    public int Progress => _progress;
    public string? Error => _error;
    public bool Checking => _checking;
    public bool UpToDate => _upToDate;

    public bool ShowBanner => _available is not null;
    public string BannerVersion => $"v{_available}";
    public string ProgressText => $"{_progress}%";
    public string CheckLabel => _checking ? "Checking…" : "Check";
    public string CheckDescription => _available is not null ? $"Update available: {_available}"
        : _upToDate ? $"You're on the latest {_channel()} build."
        : $"Re-check the {_channel()} channel now.";

    public ICommand InstallCommand => _installCommand;
    public ICommand LaterCommand { get; }
    public ICommand CheckCommand => _checkCommand;

    /// <summary>Called once at launch: the saved channel, upgrade only. Silent when nothing is found. Like every check, its result replaces the banner: the updater drops its pending update at the start of each check.</summary>
    public async Task CheckOnLaunch()
    {
        if (!CanUpdate || _installing) return;
        await Check(_channel(), false, v => Set(() =>
        {
            _available = v;
            _upToDate = v is null;
        }));
    }

    /// <summary>The channel was just switched: offer the new channel's latest, even if lower. Null clears a stale banner.</summary>
    public async Task SwitchChannel(string next)
    {
        await Check(next, true, v => Set(() => _available = v));
    }

    /// <summary>Manual check on the current channel, upgrade only.</summary>
    public async Task CheckNow()
    {
        if (!CanUpdate || _checking || _installing) return;
        Set(() =>
        {
            _checking = true;
            _upToDate = false;
        });
        try
        {
            await Check(_channel(), false, v => Set(() =>
            {
                _available = v;
                _upToDate = v is null;
            }));
        }
        finally { Set(() => _checking = false); }
    }

    /// <summary>Downloads and installs the pending update, then the app restarts. A failure shows on the banner and can be retried.</summary>
    public async Task Install()
    {
        if (!CanUpdate || _installing || _checksInFlight > 0) return;
        Set(() =>
        {
            _installing = true;
            _error = null;
            _progress = 0;
        });
        try { await _install(p => Set(() => _progress = p)); }
        catch (Exception e)
        {
            _logError?.Invoke("install failed", e);
            Set(() =>
            {
                _error = e.Message;
                _installing = false;
            });
        }
    }

    public void Dismiss()
    {
        if (CanUpdate) Set(() => _available = null);
    }

    // One check at a time, queued in order, never during an install: the caller's own wait is the serialisation.
    // The result is applied before the gate is released, so results land in the order the checks ran.
    private async Task Check(string channel, bool allowDowngrade, Action<string?> apply)
    {
        if (!CanUpdate || _installing) return;
        _checksInFlight++;
        Set(() => { });
        await _gate.WaitAsync();
        try { apply(await _check(channel, allowDowngrade)); }
        finally
        {
            _gate.Release();
            _checksInFlight--;
            Set(() => { });
        }
    }

    private void Set(Action change)
    {
        change();
        Raise(string.Empty);
        _installCommand.RaiseCanExecuteChanged();
        _checkCommand.RaiseCanExecuteChanged();
    }
}
