using System.Runtime.InteropServices;

namespace Kite.Engine.Interop;

// Mirrors struct KiteEvent in kite.h field for field (layout checked by a test).
[StructLayout(LayoutKind.Sequential)]
internal struct NativeEvent
{
    public KiteEventKind Kind;
    public nint Text;
    public uint Attempt;
    public uint BitrateKbps;
    public uint Fps;
    public uint FreezeCount;
    public ulong FramesDecoded;
    public KiteEndReason EndReason;
    public float LossPct;
    public float JitterMs;
    public uint RttMs;
    public ulong Nacks;
    public ulong Plis;
    public uint Width;
    public uint Height;
}

// struct KiteConnectOptions in kite.h.
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NativeConnectOptions
{
    public uint Quality;
    public byte AudioOnly;
    public float Volume;
    public uint ClipSeconds;
    public byte* AudioDevice;
}

internal static unsafe partial class Native
{
    private const string Lib = "libkite";

    [LibraryImport(Lib)]
    internal static partial ulong kite_new(delegate* unmanaged[Cdecl]<nint, NativeEvent*, void> callback, nint userData);

    [LibraryImport(Lib)]
    internal static partial KiteStatus kite_free(ulong handle);

    [LibraryImport(Lib)]
    internal static partial nint kite_last_error();

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint kite_redact(string text);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial KiteStatus kite_log_to_dir(string dir, [MarshalAs(UnmanagedType.U1)] bool verbose);

    [LibraryImport(Lib)]
    internal static partial KiteStatus kite_list_audio_outputs(ulong handle);

    [LibraryImport(Lib)]
    internal static partial KiteStatus kite_check_sign_in(ulong handle);

    [LibraryImport(Lib)]
    internal static partial KiteStatus kite_sign_in(ulong handle);

    [LibraryImport(Lib)]
    internal static partial KiteStatus kite_sign_out(ulong handle);

    [LibraryImport(Lib)]
    internal static partial KiteStatus kite_list_consoles(ulong handle);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial KiteStatus kite_connect(ulong handle, string? serverId, NativeConnectOptions* options);

    [LibraryImport(Lib)]
    internal static partial KiteStatus kite_disconnect(ulong handle);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial KiteStatus kite_save_clip(ulong handle, string? dir);

    [LibraryImport(Lib)]
    internal static partial KiteStatus kite_set_volume(ulong handle, float volume);

    [LibraryImport(Lib)]
    internal static partial KiteStatus kite_set_video_enabled_with_clipping(ulong handle,
        [MarshalAs(UnmanagedType.U1)] bool enabled, [MarshalAs(UnmanagedType.U1)] bool keepClipping);

    [LibraryImport(Lib)]
    internal static partial KiteStatus kite_gl_init(ulong handle, delegate* unmanaged[Cdecl]<byte*, nint> loader);

    [LibraryImport(Lib)]
    internal static partial KiteStatus kite_gl_render(ulong handle, uint fbo, int width, int height);

    [LibraryImport(Lib)]
    internal static partial KiteStatus kite_gl_deinit();

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial KiteStatus kite_set_controller_mapping(ulong handle, string? json);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial KiteStatus kite_key(ulong handle, string? code, [MarshalAs(UnmanagedType.U1)] bool down);

    [LibraryImport(Lib)]
    internal static partial KiteStatus kite_release_keys(ulong handle);
}
