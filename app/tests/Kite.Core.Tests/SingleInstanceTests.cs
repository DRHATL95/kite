namespace Kite.Core.Tests;

public sealed class SingleInstanceTests
{
    static string NewName() => "kite-test-" + Guid.NewGuid().ToString("N");

    [Fact]
    public void Second_acquire_fails_while_first_is_held()
    {
        var name = NewName();
        var held = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        SingleInstance? first = null;
        // Mutex ownership is per thread: the holder acquires, waits, and disposes on its own thread.
        var holder = new Thread(() =>
        {
            first = SingleInstance.TryAcquire(name);
            held.Set();
            release.Wait();
            first?.Dispose();
        });
        holder.Start();
        try
        {
            Assert.True(held.Wait(TimeSpan.FromSeconds(5)));
            Assert.NotNull(first);
            Assert.Null(SingleInstance.TryAcquire(name));
        }
        finally
        {
            release.Set();
            holder.Join(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public void Acquire_succeeds_after_dispose()
    {
        var name = NewName();
        var first = SingleInstance.TryAcquire(name);
        Assert.NotNull(first);
        first.Dispose();

        using var second = SingleInstance.TryAcquire(name);
        Assert.NotNull(second);
    }

    [Fact]
    public void Abandoned_mutex_counts_as_acquired()
    {
        var name = NewName();
        SingleInstance? orphan = null;
        var t = new Thread(() => orphan = SingleInstance.TryAcquire(name)); // exits without releasing
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(5)));
        Assert.NotNull(orphan); // kept alive so its handle can't be finalized before the check

        using var next = SingleInstance.TryAcquire(name);
        Assert.NotNull(next);
        GC.KeepAlive(orphan);
    }

    [Fact]
    public void A_squatter_on_the_bare_name_does_not_block_acquire()
    {
        var name = NewName();
        using var squatter = new Mutex(true, name); // what another user could do to an unscoped name
        // Own thread: a Windows mutex is recursive for its owner, so the squatting thread would pass either way.
        var acquired = false;
        var t = new Thread(() =>
        {
            using var instance = SingleInstance.TryAcquire(name);
            acquired = instance is not null;
        });
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(5)));
        Assert.True(acquired);
    }

    [Fact]
    public void Signal_reaches_listener()
    {
        var name = NewName();
        using var instance = SingleInstance.TryAcquire(name);
        Assert.NotNull(instance);
        using var activated = new ManualResetEventSlim();
        instance.Listen(activated.Set);

        Assert.True(SingleInstance.SignalExisting(name, TimeSpan.FromSeconds(2)));
        Assert.True(activated.Wait(TimeSpan.FromSeconds(2)));
    }

    // A client that connects and disconnects before the listener issues its accept used to be lost
    // (Windows reports ERROR_NO_DATA on the accept). Back-to-back signals hit that gap constantly.
    [Fact]
    public void Every_signal_is_delivered()
    {
        const int count = 200;
        var name = NewName();
        using var instance = SingleInstance.TryAcquire(name);
        Assert.NotNull(instance);
        var activations = 0;
        using var all = new ManualResetEventSlim();
        instance.Listen(() => { if (Interlocked.Increment(ref activations) == count) all.Set(); });

        for (var i = 0; i < count; i++)
            Assert.True(SingleInstance.SignalExisting(name, TimeSpan.FromSeconds(5)), $"signal {i} was not accepted");

        Assert.True(all.Wait(TimeSpan.FromSeconds(5)), $"only {Volatile.Read(ref activations)} of {count} signals reached the listener");
    }

    [Fact]
    public void Signal_without_listener_returns_false()
    {
        Assert.False(SingleInstance.SignalExisting(NewName(), TimeSpan.FromMilliseconds(200)));
    }
}
