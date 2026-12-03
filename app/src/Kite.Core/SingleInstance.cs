using System.IO.Pipes;

namespace Kite.Core;

/// <summary>
/// One running copy per user: a named mutex decides who is first, and a named pipe lets a
/// second launch ask the first to show itself.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    readonly string _name;
    readonly Mutex _mutex;
    readonly CancellationTokenSource _stop = new();

    SingleInstance(string name, Mutex mutex)
    {
        _name = name;
        _mutex = mutex;
    }

    /// <summary>
    /// How long the listener waits for a connected client to send its byte. A client that connects and says nothing
    /// must not stall the single listener forever.
    /// </summary>
    static readonly TimeSpan ClientSilence = TimeSpan.FromSeconds(5);

    /// <summary>One per-user name for both the mutex and the pipe, so they cannot drift apart.</summary>
    static string ScopedName(string name) => $"{name}.{Environment.UserName}";

    /// <summary>Null when another holder has it. An abandoned mutex (previous holder died) counts as acquired.</summary>
    public static SingleInstance? TryAcquire(string name)
    {
        var mutex = new Mutex(false, ScopedName(name));
        bool owned;
        try { owned = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { owned = true; }
        if (owned) return new SingleInstance(name, mutex);
        mutex.Dispose();
        return null;
    }

    /// <summary>Calls <paramref name="onActivate"/> (on a pool thread) for every <see cref="SignalExisting"/>, until disposed.</summary>
    public void Listen(Action onActivate)
    {
        var token = _stop.Token;
        _ = Task.Run(async () =>
        {
            // Always one instance waiting. On Unix every instance of a name shares one listening socket that is closed
            // (and its path unlinked) when the last instance is disposed, which resets any client already queued on it.
            NamedPipeServerStream? waiting = null;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        var server = waiting ?? NewServer();
                        waiting = null;
                        await using (server)
                        {
                            await server.WaitForConnectionAsync(token);
                            waiting = NewServer(); // before this one is disposed, so the name never has no server

                            // The client stays connected until it has our ack. A client that vanishes before the accept
                            // (Windows ERROR_NO_DATA) therefore only happens to one that gave up, never to one we owe an answer.
                            using var silence = CancellationTokenSource.CreateLinkedTokenSource(token);
                            silence.CancelAfter(ClientSilence);
                            var buffer = new byte[1];
                            if (await server.ReadAsync(buffer, silence.Token) != 1) continue;
                            onActivate();
                            await server.WriteAsync(buffer, silence.Token);
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception)
                    {
                        // A broken connection or a throwing callback must not end the loop; back off so a persistent failure can't spin.
                        try { await Task.Delay(100, token); } catch (OperationCanceledException) { }
                    }
                }
            }
            finally
            {
                if (waiting is not null) await waiting.DisposeAsync();
            }
        });
    }

    /// <summary>Two instances at most: the one serving a client and the one already waiting for the next.</summary>
    NamedPipeServerStream NewServer() => new(ScopedName(_name), PipeDirection.InOut, 2,
        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    /// <summary>True once a running instance has acted on the signal and acknowledged it, all within <paramref name="timeout"/>. Never throws.</summary>
    public static bool SignalExisting(string name, TimeSpan timeout)
    {
        try
        {
            // Asynchronous so the ack read can be abandoned when the deadline passes.
            using var client = new NamedPipeClientStream(".", ScopedName(name), PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            using var deadline = new CancellationTokenSource(timeout);
            var buffer = new byte[1];
            client.Connect(timeout);
            client.WriteAsync(buffer, deadline.Token).AsTask().GetAwaiter().GetResult();
            return client.ReadAsync(buffer, deadline.Token).AsTask().GetAwaiter().GetResult() == 1;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Call on the thread that acquired: a mutex can only be released by its owner.</summary>
    public void Dispose()
    {
        _stop.Cancel();
        _mutex.ReleaseMutex();
        _mutex.Dispose();
        _stop.Dispose();
    }
}
