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
