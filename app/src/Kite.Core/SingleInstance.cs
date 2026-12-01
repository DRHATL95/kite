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
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(ScopedName(_name), PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(token);
                    onActivate();
                }
                catch (OperationCanceledException) { }
                catch (Exception)
                {
                    // A broken connection or a throwing callback must not end the loop; back off so a persistent failure can't spin.
                    try { await Task.Delay(100, token); } catch (OperationCanceledException) { }
                }
            }
        });
    }

    /// <summary>True when a running instance accepted the signal. Never throws.</summary>
    public static bool SignalExisting(string name, TimeSpan timeout)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", ScopedName(name), PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(timeout);
            return true;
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
