using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Kite.Engine.Interop;

namespace Kite.Engine;

public sealed unsafe class KiteEngine : IStreamEngine, IDisposable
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

    /// <summary>Starts streaming from a console; emits Connecting, Connected, FirstFrame, Stats, ...</summary>
    public void Connect(string serverId, StreamOptions o)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        var device = string.IsNullOrEmpty(o.AudioDevice) ? null : Encoding.UTF8.GetBytes(o.AudioDevice + "\0");
        // libkite keeps neither the options nor the device name past the call, so pinning for the call is enough.
        fixed (byte* dev = device)
        {
            var native = new NativeConnectOptions
            {
                Quality = o.Quality,
                AudioOnly = (byte)(o.AudioOnly ? 1 : 0),
                Volume = o.Volume,
                ClipSeconds = o.ClipSeconds,
                AudioDevice = dev,
            };
            Check(Native.kite_connect(_handle, serverId, &native));
        }
    }

    /// <summary>Throws NotConnected when there is nothing to end.</summary>
    public void Disconnect() { ObjectDisposedException.ThrowIf(_disposed != 0, this); Check(Native.kite_disconnect(_handle)); }

    public void SetVolume(float v) { ObjectDisposedException.ThrowIf(_disposed != 0, this); Check(Native.kite_set_volume(_handle, v)); }

    public void SetVideoEnabled(bool on, bool keepClipping = false) { ObjectDisposedException.ThrowIf(_disposed != 0, this); Check(Native.kite_set_video_enabled_with_clipping(_handle, on, keepClipping)); }

    /// <summary>Emits ClipSaved or Error.</summary>
    public void SaveClip(string dir) { ObjectDisposedException.ThrowIf(_disposed != 0, this); Check(Native.kite_save_clip(_handle, dir)); }

    /// <summary>1.x-format controller remap JSON; null or "{}" clears it.</summary>
    public void SetControllerMapping(string? json) { ObjectDisposedException.ThrowIf(_disposed != 0, this); Check(Native.kite_set_controller_mapping(_handle, json)); }

    /// <summary>
    /// Reports a key by W3C code. Returns true when libkite took it (any mapped key, stream or not); false when
    /// the key has no controller meaning (Unmapped: handle it yourself). NotConnected is also false, defensively
    /// (libkite does not currently return it). Any other failure throws.
    /// </summary>
    public bool Key(string w3cCode, bool down)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        var status = Native.kite_key(_handle, w3cCode, down);
        if (status == KiteStatus.Ok) return true;
        if (status is KiteStatus.Unmapped or KiteStatus.NotConnected) return false;
        throw new KiteException(status, LastError());
    }

    public void ReleaseKeys() { ObjectDisposedException.ThrowIf(_disposed != 0, this); Check(Native.kite_release_keys(_handle)); }

    // The GL calls below belong to the GL thread, with the context current.

    [ThreadStatic] private static Func<string, IntPtr>? t_loader;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint GlLoad(byte* name)
    {
        try { return t_loader?.Invoke(Marshal.PtrToStringUTF8((nint)name)!) ?? 0; }
        catch { return 0; }
    }

    /// <summary>libkite resolves its GL functions inside this call, so the loader is only used until it returns.</summary>
    public void GlInit(Func<string, IntPtr> getProcAddress)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        t_loader = getProcAddress;
        try { Check(Native.kite_gl_init(_handle, &GlLoad)); }
        finally { t_loader = null; }
    }

    public void GlRender(uint fbo, int width, int height)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        Check(Native.kite_gl_render(_handle, fbo, width, height));
    }

    public static void GlDeinit() => Check(Native.kite_gl_deinit());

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
            KiteStats? stats = e->Kind == KiteEventKind.Stats
                ? new KiteStats(e->BitrateKbps, e->Fps, e->FreezeCount, e->FramesDecoded, e->LossPct, e->JitterMs,
                    e->RttMs, e->Nacks, e->Plis, e->Width, e->Height)
                : null;
            var ev = new KiteEvent(e->Kind, e->Text == 0 ? null : Marshal.PtrToStringUTF8(e->Text), e->Attempt, e->EndReason, stats);
            engine.Event?.Invoke(ev);
        }
        catch (Exception ex)
        {
            // Nothing may unwind into native code.
            try { engine?.Log?.Invoke($"event handler failed: {ex}"); } catch { }
        }
    }
}
