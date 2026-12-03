using System.Runtime.InteropServices;
using Kite.Engine;
using Kite.Engine.Interop;

namespace Kite.Engine.Tests;

public class StreamBindingTests
{
    [Fact]
    public void Stream_calls_without_a_stream_report_not_connected()
    {
        using var engine = new KiteEngine();
        Assert.Equal(KiteStatus.NotConnected, Assert.Throws<KiteException>(() => engine.SetVolume(1f)).Status);
        Assert.Equal(KiteStatus.NotConnected, Assert.Throws<KiteException>(() => engine.SetVideoEnabled(true)).Status);
        Assert.Equal(KiteStatus.NotConnected, Assert.Throws<KiteException>(() => engine.SaveClip(Path.GetTempPath())).Status);
        Assert.Equal(KiteStatus.NotConnected, Assert.Throws<KiteException>(() => engine.Disconnect()).Status);
        _ = engine.Key("KeyW", true);
        Assert.False(engine.Key("NoSuchKey", true));
        engine.ReleaseKeys();
    }

    // x64 C layout of struct KiteEvent in kite.h (4-byte enums/uint32/float, 8-byte pointers/uint64):
    //   kind 0..4, pad to 8 | text 8..16 | attempt 16 | bitrate_kbps 20 | fps 24 | freeze_count 28
    //   frames_decoded 32..40 | end_reason 40 | loss_pct 44 | jitter_ms 48 | rtt_ms 52
    //   nacks 56..64 | plis 64..72 | width 72 | height 76 | size 80 (align 8)
    [Fact]
    public void Native_event_layout_matches_kite_h()
    {
        var t = typeof(NativeEvent);
        (string, int)[] offsets =
        [
            ("Kind", 0), ("Text", 8), ("Attempt", 16), ("BitrateKbps", 20), ("Fps", 24), ("FreezeCount", 28),
            ("FramesDecoded", 32), ("EndReason", 40), ("LossPct", 44), ("JitterMs", 48), ("RttMs", 52),
            ("Nacks", 56), ("Plis", 64), ("Width", 72), ("Height", 76),
        ];
        foreach (var (name, off) in offsets)
            Assert.Equal(off, (int)Marshal.OffsetOf<NativeEvent>(name));
        Assert.Equal(80, Marshal.SizeOf<NativeEvent>());
    }

    [Fact]
    public void Native_connect_options_layout_matches_kite_h()
    {
        (string, int)[] offsets = [("Quality", 0), ("AudioOnly", 4), ("Volume", 8), ("ClipSeconds", 12), ("AudioDevice", 16)];
        foreach (var (name, off) in offsets)
            Assert.Equal(off, (int)Marshal.OffsetOf<NativeConnectOptions>(name));
        Assert.Equal(24, Marshal.SizeOf<NativeConnectOptions>());
    }
}
