using Kite.App.ViewModels;
using Kite.Core.Consoles;
using Kite.Core.Settings;
using Kite.Core.Stream;
using Kite.Engine;

namespace Kite.App.Tests;

public sealed class StreamViewModelTests
{
    private static readonly XboxConsole Den = new("F1", "Den", "XboxSeriesX", "On", false, "/p");

    private sealed class FakeEngine : IStreamEngine
    {
        public List<string> Calls { get; } = [];
        public bool FailSetVideo { get; init; }
        public void Connect(string serverId, StreamOptions o) => Calls.Add($"Connect {serverId}");
        public void Disconnect() => Calls.Add("Disconnect");
        public void SetVolume(float v) => Calls.Add($"SetVolume {v}");
        public void SetVideoEnabled(bool on)
        {
            Calls.Add($"SetVideoEnabled {on}");
            if (FailSetVideo) throw new KiteException(KiteStatus.NotConnected, "not connected");
        }
        public void SaveClip(string dir) => Calls.Add("SaveClip");
        public void SetControllerMapping(string? json) => Calls.Add("SetControllerMapping");
        public bool Key(string w3cCode, bool down) { Calls.Add($"Key {w3cCode} {down}"); return true; }
        public void ReleaseKeys() => Calls.Add("ReleaseKeys");
    }

    private static (StreamViewModel Vm, FakeEngine Engine, List<(string? Message, bool Failed)> Ends) Live(
        KiteSettings? settings = null, FakeEngine? engine = null)
    {
        engine ??= new FakeEngine();
        var ends = new List<(string?, bool)>();
        var vm = new StreamViewModel(engine, Den, settings ?? new KiteSettings(), _ => { })
        {
            Finished = (m, failed) => ends.Add((m, failed)),
            LogError = (_, _) => { }, // never the real app log
        };
        vm.Start();
        vm.OnEvent(new KiteEvent(KiteEventKind.Connecting, null, 0, KiteEndReason.None));
        vm.OnEvent(new KiteEvent(KiteEventKind.Connected, null, 0, KiteEndReason.None));
        vm.OnEvent(new KiteEvent(KiteEventKind.FirstFrame, null, 0, KiteEndReason.None));
        return (vm, engine, ends);
    }

    [Fact]
    public void Play_sets_the_mapping_then_connects()
    {
        var (_, engine, _) = Live();
        Assert.Equal(["SetControllerMapping", "Connect F1"], engine.Calls.Take(2));
    }

    [Fact]
    public void Leaving_stream_releases_keys()
    {
        var (vm, engine, ends) = Live();
        vm.DisconnectCommand.Execute(null);
        Assert.Contains("Disconnect", engine.Calls);
        Assert.Contains("ReleaseKeys", engine.Calls);
        Assert.Equal([(null, false)], ends);
        Assert.False(vm.Key("KeyW", true)); // nothing forwarded once the stream is over
    }

    [Fact]
    public void A_failed_stream_releases_keys_and_reports_failure()
    {
        var (vm, engine, ends) = Live();
        vm.OnEvent(new KiteEvent(KiteEventKind.Disconnected, null, 0, KiteEndReason.ConsoleDisconnected));
        Assert.Contains("ReleaseKeys", engine.Calls);
        Assert.Single(ends);
        Assert.True(ends[0].Failed);
        Assert.Equal("Failed", vm.StatusLabel);
    }

    [Fact]
    public void An_error_while_a_clip_is_pending_is_the_clips()
    {
        var (vm, _, ends) = Live(new KiteSettings { ClipEnabled = true });
        Assert.True(vm.ShowClip);
        vm.ClipCommand.Execute(null);
        vm.OnEvent(new KiteEvent(KiteEventKind.Error, "disk full", 0, KiteEndReason.None));
        Assert.Equal("Clip failed: disk full", vm.ToastText);
        Assert.Equal("Streaming", vm.StatusLabel);
        Assert.Empty(ends);
    }

    [Fact]
    public void A_refused_video_toggle_is_reverted()
    {
        var (vm, _, _) = Live(engine: new FakeEngine { FailSetVideo = true });
        vm.ToggleVideoCommand.Execute(null);
        Assert.False(vm.VideoHidden);
        Assert.Equal("Hide Video", vm.HideVideoLabel);
    }

    [Fact]
    public void Mute_restores_the_last_level()
    {
        var (vm, _, _) = Live(new KiteSettings { Volume = 0.4 });
        vm.MuteCommand.Execute(null);
        Assert.Equal(0, vm.VolumePct);
        vm.MuteCommand.Execute(null);
        Assert.Equal(40, vm.VolumePct);
    }
}
