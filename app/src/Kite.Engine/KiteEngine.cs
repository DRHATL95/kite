using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Kite.Engine.Interop;

namespace Kite.Engine;

public sealed unsafe class KiteEngine : IDisposable
{
    private ulong _handle;
    private GCHandle _self;
    private int _disposed;

    /// <summary>Raised on a libkite thread. Marshalling to the UI thread is the caller's job.</summary>
    public event Action<KiteEvent>? Event;

    /// <summary>Receives failures that cannot be thrown (e.g. a subscriber that threw).</summary>
    public Action<string>? Log { get; set; }

    public KiteEngine()
    {
        _self = GCHandle.Alloc(this);
        _handle = Native.kite_new(&OnEvent, GCHandle.ToIntPtr(_self));
        if (_handle == 0)
        {
            var msg = LastError();
            _self.Free();
            throw new KiteException(KiteStatus.Failed, msg);
        }
    }

    /// <summary>
    /// Starts the engine's redacted file log in <paramref name="dir"/>. Once per process, before or
    /// after <c>new KiteEngine()</c>; a second call throws.
    /// </summary>
    public static void LogToDir(string dir, bool verbose) => Check(Native.kite_log_to_dir(dir, verbose));

    /// <summary>Scrubs secrets from <paramref name="text"/> with the engine's own redactor.</summary>
    public static string Redact(string text) =>
        Marshal.PtrToStringUTF8(Native.kite_redact(text)) ?? "";

    public void ListAudioOutputs()
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        Check(Native.kite_list_audio_outputs(_handle));
    }

    /// <summary>Emits SignedIn or SignedOut.</summary>
    public void CheckSignIn() { ObjectDisposedException.ThrowIf(_disposed != 0, this); Check(Native.kite_check_sign_in(_handle)); }

    /// <summary>Starts a browser sign-in: emits SignInUrl, then SignedIn or Error.</summary>
    public void SignIn() { ObjectDisposedException.ThrowIf(_disposed != 0, this); Check(Native.kite_sign_in(_handle)); }

    /// <summary>Forgets the saved sign-in (shared with 1.x): emits SignedOut or Error.</summary>
    public void SignOut() { ObjectDisposedException.ThrowIf(_disposed != 0, this); Check(Native.kite_sign_out(_handle)); }

    /// <summary>Emits Consoles or Error.</summary>
    public void ListConsoles() { ObjectDisposedException.ThrowIf(_disposed != 0, this); Check(Native.kite_list_consoles(_handle)); }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        // kite_free joins libkite's threads, so no callback can run once it returns, and the
        // GCHandle must outlive it. Never call this from inside an Event subscriber.
        var status = Native.kite_free(_handle);
        if (status == KiteStatus.Ok) _self.Free();
        else Log?.Invoke($"kite_free failed: {status}: {LastError()}"); // leak the handle rather than free it under a live callback
    }

    private static void Check(KiteStatus status)
    {
        if (status != KiteStatus.Ok) throw new KiteException(status, LastError());
    }

    private static string LastError() => Marshal.PtrToStringUTF8(Native.kite_last_error()) ?? "";

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnEvent(nint userData, NativeEvent* e)
    {
        KiteEngine? engine = null;
        try
        {
            engine = GCHandle.FromIntPtr(userData).Target as KiteEngine;
            if (engine is null) return;
            var ev = new KiteEvent(e->Kind, e->Text == 0 ? null : Marshal.PtrToStringUTF8(e->Text), e->Attempt, e->EndReason);
            engine.Event?.Invoke(ev);
        }
        catch (Exception ex)
        {
            // Nothing may unwind into native code.
            try { engine?.Log?.Invoke($"event handler failed: {ex}"); } catch { }
        }
    }
}
