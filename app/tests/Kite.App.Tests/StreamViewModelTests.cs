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
        public bool FailDisconnect { get; init; }
        public List<string> Errors { get; } = [];
        public void Connect(string serverId, StreamOptions o) => Calls.Add($"Connect {serverId}");
        public void Disconnect()
        {
            Calls.Add("Disconnect");
            if (FailDisconnect) throw new KiteException(KiteStatus.NotConnected, "not connected");
        }
        public void SetVolume(float v) => Calls.Add($"SetVolume {v}");
        public void SetVideoEnabled(bool on, bool keepClipping = false)
        {
            Calls.Add(keepClipping ? $"SetVideoEnabled {on} keep clips" : $"SetVideoEnabled {on}");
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
        var vm = New(engine, settings, ends);
        vm.OnEvent(new KiteEvent(KiteEventKind.Connecting, null, 0, KiteEndReason.None));
        vm.OnEvent(new KiteEvent(KiteEventKind.Connected, null, 0, KiteEndReason.None));
        vm.OnEvent(new KiteEvent(KiteEventKind.FirstFrame, null, 0, KiteEndReason.None));
        return (vm, engine, ends);
    }

    [ThreadStatic] private static (string Text, string? Path, bool Bad)? LastToast;

    private static StreamViewModel New(FakeEngine engine, KiteSettings? settings = null, List<(string?, bool)>? ends = null)
    {
        LastToast = null; // [ThreadStatic] outlives the test: never read an earlier test's toast
        var vm = new StreamViewModel(engine, Den, settings ?? new KiteSettings(), _ => { }, (_, _) => { })
        {
            Finished = (m, failed) => ends?.Add((m, failed)),
            RaiseToast = (t, p, bad) => LastToast = (t, p, bad),
        };
        vm.Start();
        return vm;
    }

    [Fact]
    public void Volume_moved_during_the_splash_is_applied_on_connected()
    {
        var engine = new FakeEngine();
        var vm = New(engine);
        vm.VolumePct = 30;
        Assert.DoesNotContain(engine.Calls, c => c.StartsWith("SetVolume"));
        vm.OnEvent(new KiteEvent(KiteEventKind.Connected, null, 0, KiteEndReason.None));
        Assert.Contains("SetVolume 0.3", engine.Calls);
    }

    [Fact]
    public void An_error_that_fails_the_connect_disconnects_once()
    {
        var engine = new FakeEngine();
        var ends = new List<(string?, bool)>();
        var vm = New(engine, ends: ends);
        vm.OnEvent(new KiteEvent(KiteEventKind.Error, "boom", 0, KiteEndReason.None));
        vm.OnEvent(new KiteEvent(KiteEventKind.Error, "again", 0, KiteEndReason.None));
        vm.OnEvent(new KiteEvent(KiteEventKind.Disconnected, null, 0, KiteEndReason.HostClosed));
        Assert.Single(engine.Calls, "Disconnect");
        Assert.Equal([("The connection failed. Please try again.", true)], ends);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Hidden_video_only_buffers_and_saves_when_enabled_and_opted_in(bool enabled, bool keep)
    {
        var (vm, engine, _) = Live(new KiteSettings { ClipEnabled = enabled, ClipWhileHidden = keep });
        vm.ToggleVideoCommand.Execute(null);
        Assert.Equal(keep ? "SetVideoEnabled False keep clips" : "SetVideoEnabled False", engine.Calls[^1]);
        Assert.Equal(keep, vm.ShowClip);
        Assert.Equal(keep, vm.ClipCommand.CanExecute(null));
        Assert.Equal(keep, vm.AudioPanelLabel.Contains("CLIPPING ON"));
        vm.ClipCommand.Execute(null);
        Assert.Equal(keep, engine.Calls.Contains("SaveClip"));
        vm.ToggleVideoCommand.Execute(null);
        Assert.Equal("SetVideoEnabled True", engine.Calls[^1]);
        Assert.Equal(enabled, vm.ShowClip);
    }

    [Fact]
    public void Audio_only_never_offers_clips_even_if_both_preferences_are_saved()
    {
        var (vm, engine, _) = Live(new KiteSettings { AudioOnly = true, ClipEnabled = true, ClipWhileHidden = true });
        Assert.False(vm.ShowClip);
        Assert.Equal("AUDIO ONLY", vm.AudioPanelLabel);
        vm.ClipCommand.Execute(null);
        Assert.DoesNotContain("SaveClip", engine.Calls);
    }

    [Fact]
    public void Immersive_is_offered_only_with_video()
    {
        var (vm, _, _) = Live();
        Assert.True(vm.ShowImmersive);
        vm.ImmersiveCommand.Execute(null);
        vm.ToggleVideoCommand.Execute(null);
        Assert.False(vm.ShowImmersive);
        Assert.False(vm.IsImmersive);
        Assert.False(vm.ShowVideo);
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
        Assert.Equal(("Clip failed: disk full", null, true), LastToast);
        Assert.Equal("Streaming", vm.StatusLabel);
        Assert.Empty(ends);
    }

    [Fact]
    public void Hide_and_show_video_tell_the_engine_and_keep_the_stream_up()
    {
        var (vm, engine, _) = Live();
        vm.ToggleVideoCommand.Execute(null);
        Assert.Contains("SetVideoEnabled False", engine.Calls);
        Assert.True(vm.VideoHidden);
        Assert.False(vm.ShowSplash);
        Assert.True(vm.ShowAudioPanel);
        Assert.Equal("Streaming", vm.StatusLabel);
        Assert.True(vm.ToggleVideoCommand.CanExecute(null));

        vm.ToggleVideoCommand.Execute(null);
        Assert.Equal("SetVideoEnabled True", engine.Calls[^1]);
        Assert.True(vm.ShowVideo);
        Assert.False(vm.ShowSplash);
        Assert.Equal("Hide Video", vm.HideVideoLabel);
    }

    [Fact]
    public void A_refused_video_toggle_is_reverted()
    {
        var engine = new FakeEngine { FailSetVideo = true };
        var (vm, _, _) = Live(engine: engine);
        vm.ToggleVideoCommand.Execute(null);
        Assert.False(vm.VideoHidden);
        Assert.Equal("Hide Video", vm.HideVideoLabel);
        Assert.Single(engine.Calls, "SetVideoEnabled False"); // the undo is local, not a second engine call
        vm.ToggleVideoCommand.Execute(null);                 // and the next click still hides
        Assert.False(vm.VideoHidden);
        Assert.Equal(2, engine.Calls.Count(c => c == "SetVideoEnabled False"));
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

    [Theory]
    [InlineData(0, "speaker-x-duotone")]
    [InlineData(1, "speaker-low-duotone")]
    [InlineData(49, "speaker-low-duotone")]
    [InlineData(50, "speaker-high-duotone")]
    [InlineData(100, "speaker-high-duotone")]
    public void Volume_icon_follows_the_level(int pct, string icon)
    {
        Assert.Equal(icon, StreamViewModel.VolumeIcon(pct));
        var (vm, _, _) = Live();
        vm.VolumePct = pct;
        Assert.Equal(icon, vm.MuteIcon);
    }

    [Fact]
    public void Clip_failure_toast_drops_libkites_prefix()
    {
        var (vm, _, _) = Live(new KiteSettings { ClipEnabled = true });
        vm.ClipCommand.Execute(null);
        vm.OnEvent(new KiteEvent(KiteEventKind.Error, "clip: disk full", 0, KiteEndReason.None));
        Assert.Equal(("Clip failed: disk full", null, true), LastToast);
    }

    [Fact]
    public void Not_connected_on_the_defensive_disconnect_is_not_logged()
    {
        var logged = new List<string>();
        var engine = new FakeEngine { FailDisconnect = true };
        var vm = new StreamViewModel(engine, Den, new KiteSettings(), _ => { }, (m, _) => logged.Add(m));
        vm.Start();
        vm.OnEvent(new KiteEvent(KiteEventKind.Error, "boom", 0, KiteEndReason.None));
        Assert.Contains("Disconnect", engine.Calls);
        Assert.Empty(logged);
    }

    [Fact]
    public void Hide_video_is_enabled_only_while_streaming()
    {
        var engine = new FakeEngine();
        var vm = New(engine);
        Assert.False(vm.CanToggleVideo);
        Assert.False(vm.ToggleVideoCommand.CanExecute(null));
        vm.OnEvent(new KiteEvent(KiteEventKind.Connected, null, 0, KiteEndReason.None));
        Assert.True(vm.CanToggleVideo);
        Assert.True(vm.ToggleVideoCommand.CanExecute(null));
    }

    [Fact]
    public void Splash_steps_expose_name_and_state_not_glyphs()
    {
        var vm = New(new FakeEngine());
        Assert.Equal(("session", "handshake", "video"), (vm.SessionStepName, vm.HandshakeStepName, vm.VideoStepName));
        Assert.Equal((StepState.Done, StepState.Active, StepState.Pending), (vm.SessionStep, vm.HandshakeStep, vm.VideoStep));
        vm.OnEvent(new KiteEvent(KiteEventKind.Connected, null, 0, KiteEndReason.None));
        Assert.Equal((StepState.Done, StepState.Done, StepState.Active), (vm.SessionStep, vm.HandshakeStep, vm.VideoStep));
    }
}
