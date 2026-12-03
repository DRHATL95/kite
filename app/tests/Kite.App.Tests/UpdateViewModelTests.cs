using Kite.App.ViewModels;

namespace Kite.App.Tests;

public sealed class UpdateViewModelTests
{
    // The fakes record their calls; a check or install finishes when the test says so, or at once.
    private sealed class Harness
    {
        public string Channel = "stable";
        public string? Offer;
        public Exception? InstallThrows;
        public int ProgressToReport = -1;
        public TaskCompletionSource<string?>? HoldCheck;
        public TaskCompletionSource? HoldInstall;
        public List<(string Channel, bool Downgrade)> Checks { get; } = [];
        public int Installs;
        public List<string> Logs { get; } = [];
        public UpdateViewModel Vm { get; }

        public Harness(bool canUpdate = true)
        {
            Vm = new UpdateViewModel(canUpdate, () => Channel,
                (channel, downgrade) =>
                {
                    Checks.Add((channel, downgrade));
                    return HoldCheck?.Task ?? Task.FromResult(Offer);
                },
                async progress =>
                {
                    Installs++;
                    if (ProgressToReport >= 0) progress(ProgressToReport);
                    if (HoldInstall is not null) await HoldInstall.Task;
                    if (InstallThrows is not null) throw InstallThrows;
                }, (m, _) => Logs.Add(m));
        }
    }

    [Fact]
    public async Task Check_on_launch_uses_saved_channel_upgrade_only()
    {
        var h = new Harness { Channel = "nightly" };
        await h.Vm.CheckOnLaunch();
        Assert.Equal([("nightly", false)], h.Checks);
    }

    [Fact]
    public async Task Switch_channel_checks_new_channel_allowing_downgrade()
    {
        var h = new Harness { Offer = "0.3.0" };
        await h.Vm.SwitchChannel("stable");
        Assert.Equal([("stable", true)], h.Checks);
        Assert.Equal("0.3.0", h.Vm.Available);
    }

    [Fact]
    public async Task Check_now_surfaces_update()
    {
        var h = new Harness { Channel = "nightly", Offer = "0.6.0-nightly.1" };
        await h.Vm.CheckNow();
        Assert.Equal([("nightly", false)], h.Checks);
        Assert.Equal("0.6.0-nightly.1", h.Vm.Available);
        Assert.False(h.Vm.UpToDate);
        Assert.False(h.Vm.Checking);
        Assert.Equal("Update available: 0.6.0-nightly.1", h.Vm.CheckDescription);
        Assert.Equal("v0.6.0-nightly.1", h.Vm.BannerVersion);
    }

    [Fact]
    public async Task Check_now_flags_up_to_date()
    {
        var h = new Harness();
        Assert.Equal("Re-check the stable channel now.", h.Vm.CheckDescription);
        await h.Vm.CheckNow();
        Assert.Null(h.Vm.Available);
        Assert.True(h.Vm.UpToDate);
        Assert.False(h.Vm.Checking);
        Assert.Equal("You're on the latest stable build.", h.Vm.CheckDescription);
    }

    // The adapter's pending update is replaced by every check, so the latest result is the only truth.
    [Fact]
    public async Task Check_now_finding_nothing_clears_a_banner_from_an_earlier_check()
    {
        var h = new Harness { Offer = "0.3.0" };
        await h.Vm.CheckNow();
        Assert.True(h.Vm.ShowBanner);

        h.Offer = null;
        await h.Vm.CheckNow();

        Assert.Null(h.Vm.Available);
        Assert.False(h.Vm.ShowBanner);
        Assert.True(h.Vm.UpToDate);
        Assert.Equal("You're on the latest stable build.", h.Vm.CheckDescription);
    }

    [Fact]
    public async Task Check_on_launch_finding_nothing_clears_a_banner_from_an_earlier_check()
    {
        var h = new Harness { Offer = "0.3.0" };
        await h.Vm.CheckNow();

        h.Offer = null;
        await h.Vm.CheckOnLaunch();

        Assert.Null(h.Vm.Available);
        Assert.False(h.Vm.ShowBanner);
    }

    [Fact]
    public async Task Check_label_follows_checking()
    {
        var h = new Harness { HoldCheck = new() };
        Assert.Equal("Check", h.Vm.CheckLabel);
        var check = h.Vm.CheckNow();
        Assert.True(h.Vm.Checking);
        Assert.Equal("Checking…", h.Vm.CheckLabel);
        h.HoldCheck.SetResult(null);
        await check;
        Assert.Equal("Check", h.Vm.CheckLabel);
    }

    [Fact]
    public async Task Switch_channel_with_nothing_offered_clears_banner()
    {
        var h = new Harness { Offer = "0.3.0" };
        await h.Vm.CheckNow();
        Assert.True(h.Vm.ShowBanner);

        h.Offer = null;
        await h.Vm.SwitchChannel("stable");

        Assert.Null(h.Vm.Available);
        Assert.False(h.Vm.ShowBanner);
    }

    [Fact]
    public async Task Install_reports_progress()
    {
        var h = new Harness { Offer = "0.3.0", ProgressToReport = 40, HoldInstall = new() };
        await h.Vm.CheckNow();
        var install = h.Vm.Install();
        Assert.True(h.Vm.Installing);
        Assert.Equal(40, h.Vm.Progress);
        Assert.Equal("40%", h.Vm.ProgressText);
        h.HoldInstall.SetResult();
        await install;
    }

    [Fact]
    public async Task Install_failure_shows_error_and_allows_retry()
    {
        var h = new Harness { Offer = "0.3.0", InstallThrows = new InvalidOperationException("boom") };
        await h.Vm.CheckNow();

        await h.Vm.Install();

        Assert.Equal("boom", h.Vm.Error);
        Assert.False(h.Vm.Installing);
        Assert.Equal(["install failed"], h.Logs);
        Assert.True(h.Vm.InstallCommand.CanExecute(null));

        h.InstallThrows = null;
        await h.Vm.Install();
        Assert.Null(h.Vm.Error);
        Assert.Equal(2, h.Installs);
    }

    [Fact]
    public async Task Dismiss_hides_banner()
    {
        var h = new Harness { Offer = "0.3.0" };
        await h.Vm.CheckNow();
        Assert.True(h.Vm.ShowBanner);
        h.Vm.LaterCommand.Execute(null);
        Assert.Null(h.Vm.Available);
        Assert.False(h.Vm.ShowBanner);
    }

    [Fact]
    public async Task Not_installed_makes_everything_a_no_op()
    {
        var h = new Harness(canUpdate: false) { Offer = "0.3.0" };
        await h.Vm.CheckOnLaunch();
        await h.Vm.SwitchChannel("nightly");
        await h.Vm.CheckNow();
        await h.Vm.Install();
        h.Vm.Dismiss();

        Assert.False(h.Vm.CanUpdate);
        Assert.Empty(h.Checks);
        Assert.Equal(0, h.Installs);
        Assert.Null(h.Vm.Available);
        Assert.False(h.Vm.Checking);
        Assert.False(h.Vm.Installing);
        Assert.False(h.Vm.CheckCommand.CanExecute(null));
    }

    // The updater keeps one unsynchronised pending update, so checks and installs must never overlap.
    [Fact]
    public async Task Check_command_is_disabled_while_checking()
    {
        var h = new Harness { HoldCheck = new() };
        Assert.True(h.Vm.CheckCommand.CanExecute(null));
        var check = h.Vm.CheckNow();
        Assert.False(h.Vm.CheckCommand.CanExecute(null));
        h.HoldCheck.SetResult(null);
        await check;
        Assert.True(h.Vm.CheckCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_switch_during_a_check_waits_for_it()
    {
        var h = new Harness { HoldCheck = new() };
        var first = h.Vm.CheckNow();
        var second = h.Vm.SwitchChannel("nightly");
        Assert.Equal([("stable", false)], h.Checks);
        Assert.False(h.Vm.InstallCommand.CanExecute(null)); // nothing to install while a check swaps the pending update

        var hold = h.HoldCheck;
        h.HoldCheck = null;
        h.Offer = "0.4.0";
        hold.SetResult(null);
        await Task.WhenAll(first, second);

        Assert.Equal([("stable", false), ("nightly", true)], h.Checks);
        Assert.Equal("0.4.0", h.Vm.Available);
    }

    // Posts are queued until the test runs them, so it decides when a caller's continuation resumes.
    private sealed class QueueContext : SynchronizationContext
    {
        public Queue<(SendOrPostCallback Callback, object? State)> Posted { get; } = new();
        public override void Post(SendOrPostCallback d, object? state) => Posted.Enqueue((d, state));

        public void RunNext()
        {
            var (d, state) = Posted.Dequeue();
            d(state);
        }
    }

    // Results apply in the order the checks ran, whichever caller's continuation resumes first.
    [Fact]
    public async Task The_latest_checks_result_wins_even_if_an_earlier_caller_resumes_last()
    {
        var h = new Harness { HoldCheck = new() };
        var queue = new QueueContext();
        var outer = SynchronizationContext.Current;
        Task first, second;
        try
        {
            SynchronizationContext.SetSynchronizationContext(queue);
            first = h.Vm.CheckNow();
            SynchronizationContext.SetSynchronizationContext(null);
            second = h.Vm.SwitchChannel("nightly");
        }
        finally { SynchronizationContext.SetSynchronizationContext(outer); }

        var hold = h.HoldCheck;
        h.HoldCheck = null;
        h.Offer = "0.4.0";
        hold.SetResult(null);

        queue.RunNext(); // the first check finishes and hands the gate on...
        await second; // ...the second runs to completion before CheckNow's caller resumes
        while (queue.Posted.Count > 0) queue.RunNext();
        await first;

        Assert.Equal([("stable", false), ("nightly", true)], h.Checks);
        Assert.Equal("0.4.0", h.Vm.Available);
    }

    [Fact]
    public async Task Checks_are_skipped_while_installing()
    {
        var h = new Harness { Offer = "0.3.0", HoldInstall = new() };
        await h.Vm.CheckNow();
        var install = h.Vm.Install();
        h.Checks.Clear();

        await h.Vm.CheckOnLaunch();
        await h.Vm.SwitchChannel("nightly");
        await h.Vm.CheckNow();

        Assert.Empty(h.Checks);
        Assert.False(h.Vm.CheckCommand.CanExecute(null));
        h.HoldInstall.SetResult();
        await install;
    }
}
