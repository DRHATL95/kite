using System.Runtime.InteropServices;

namespace Kite.Engine.Interop;

// Leading fields of KiteEvent in kite.h. libkite owns the struct and we only read it, so the
// trailing stats fields (loss_pct .. height) can be left out until a screen needs them.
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
}
