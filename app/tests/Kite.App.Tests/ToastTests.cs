using Kite.App.ViewModels;

namespace Kite.App.Tests;

public sealed class ToastTests
{
    // A delay that finishes only when the test says so.
    private sealed class Delays
    {
        public List<(TimeSpan Span, TaskCompletionSource Done)> Started { get; } = [];
        public Task Delay(TimeSpan span)
        {
            var tcs = new TaskCompletionSource();
            Started.Add((span, tcs));
            return tcs.Task;
        }
    }

    [Fact]
    public void New_toast_replaces_current_and_restarts_timer()
    {
        var delays = new Delays();
        var toast = new ToastViewModel(null, delays.Delay);
        toast.Show("first");
        toast.Show("second", bad: true);
        Assert.Equal("second", toast.Text);
        Assert.True(toast.IsBad);
        delays.Started[0].Done.SetResult(); // the replaced toast's timer must not dismiss the new one
        Assert.True(toast.IsVisible);
        Assert.Equal("second", toast.Text);
        delays.Started[1].Done.SetResult();
        Assert.False(toast.IsVisible);
    }

    [Fact]
    public void Toast_dismisses_after_6_seconds()
    {
        var delays = new Delays();
        var toast = new ToastViewModel(null, delays.Delay);
        toast.Show("Clip saved");
        Assert.True(toast.IsVisible);
        Assert.Equal(TimeSpan.FromMilliseconds(6000), delays.Started[0].Span);
        delays.Started[0].Done.SetResult();
        Assert.False(toast.IsVisible);
        Assert.Null(toast.Text);
    }

    [Fact]
    public void Reveal_action_only_with_path()
    {
        var revealed = new List<string>();
        var toast = new ToastViewModel(revealed.Add, new Delays().Delay);
        toast.Show("no path");
        Assert.False(toast.ShowReveal);
        toast.RevealCommand.Execute(null);
        Assert.Empty(revealed);
        toast.Show("Clip saved", "/clips/a.mp4");
        Assert.True(toast.ShowReveal);
        toast.RevealCommand.Execute(null);
        Assert.Equal(["/clips/a.mp4"], revealed);
    }
}
