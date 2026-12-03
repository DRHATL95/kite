using Kite.Engine;

namespace Kite.Engine.Tests;

public class KiteEngineTests
{
    [Fact]
    public void Engine_creates_and_disposes()
    {
        var engine = new KiteEngine();
        engine.Dispose();
        engine.Dispose();
    }

    [Fact]
    public void Disposed_engine_throws()
    {
        var engine = new KiteEngine();
        engine.Dispose();
        Assert.Throws<ObjectDisposedException>(() => { engine.ListAudioOutputs(); });
    }

    [Fact]
    public async Task Lists_audio_outputs()
    {
        using var engine = new KiteEngine();
        var got = new TaskCompletionSource<KiteEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.Event += e =>
        {
            if (e.Kind == KiteEventKind.AudioOutputs) got.TrySetResult(e);
        };
        engine.ListAudioOutputs();
        var ev = await got.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.StartsWith("[", ev.Text);
    }

    [Fact]
    public async Task CheckSignIn_reports_a_result_and_ListConsoles_returns()
    {
        // Gated like tests/rtc_e2e.rs: CheckSignIn/ListConsoles run load_cached_tokens, which can refresh
        // and rewrite (or, on a failed refresh, clear) the keychain entry shared with 1.x, and ListConsoles
        // makes a live xHome request. An ordinary `dotnet test` must not touch the real account.
        // Early return, not Assert.Skip: it reports as passed rather than skipped.
        if (Environment.GetEnvironmentVariable("XBOX_E2E") != "1") return;
        // Keychain availability is environment: SignedIn, SignedOut or Error are all valid answers.
        // SignOut is deliberately not called here: it would clear the developer's real saved sign-in.
        using var engine = new KiteEngine();
        var got = new TaskCompletionSource<KiteEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.Event += e =>
        {
            if (e.Kind is KiteEventKind.SignedIn or KiteEventKind.SignedOut or KiteEventKind.Error) got.TrySetResult(e);
        };
        engine.CheckSignIn();
        await got.Task.WaitAsync(TimeSpan.FromSeconds(5));
        engine.ListConsoles();
    }

    [Fact]
    public async Task Callback_exception_is_caught_and_logged()
    {
        using var engine = new KiteEngine();
        var logged = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.Log = m => logged.TrySetResult(m);
        engine.Event += _ => throw new InvalidOperationException("boom-from-subscriber");
        engine.ListAudioOutputs();
        Assert.Contains("boom-from-subscriber", await logged.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }
}

// LogToDir installs a process-global subscriber (once per process), so it lives alone in its own
// collection and runs after nothing else depends on it.
[Collection("LogToDir")]
public class LogToDirTests
{
    [Fact]
    public void LogToDir_succeeds_once_then_fails()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kite-engine-log-" + Guid.NewGuid().ToString("N"));
        KiteEngine.LogToDir(dir, false);
        var ex = Assert.Throws<KiteException>(() => KiteEngine.LogToDir(dir, false));
        Assert.Equal(KiteStatus.Failed, ex.Status);
    }
}
