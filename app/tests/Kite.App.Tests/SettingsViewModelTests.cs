using Kite.App.ViewModels;
using Kite.Core.Controller;
using Kite.Core.Settings;

namespace Kite.App.Tests;

public sealed class SettingsViewModelTests
{
    private sealed class Harness
    {
        public KiteSettings Saved;
        public int Saves;
        public List<string> Calls { get; } = [];
        public List<(string Channel, bool Downgrade)> Checks { get; } = [];
        public SettingsViewModel Vm { get; }

        public Harness(KiteSettings? start = null, bool hasEngine = true)
        {
            Saved = start ?? new KiteSettings();
            var updates = new UpdateViewModel(true, () => Saved.UpdateChannel,
                (channel, downgrade) =>
                {
                    Checks.Add((channel, downgrade));
                    return Task.FromResult<string?>(null);
                }, _ => Task.CompletedTask);
            Vm = new SettingsViewModel(() => Saved, change =>
            {
                Saved = SettingsRules.Normalize(change(Saved));
                Saves++;
            }, hasEngine, () => Calls.Add($"signout {Vm!.SignOutLabel}"), () => Calls.Add("close"), updates);
        }

        public RemapRowViewModel Row(string id) => Vm.RemapGroups.SelectMany(g => g.Rows).Single(r => r.Id == id);
    }

    [Fact]
    public void About_version_is_the_app_version()
    {
        var version = new Harness().Vm.Version;

        Assert.StartsWith("Version 2.", version);
        Assert.DoesNotContain("+", version);
        Assert.NotEqual("Version 1.0.0", version);
    }

    [Fact]
    public void Each_toggle_saves_through_the_store()
    {
        var h = new Harness();
        h.Vm.MinimizeToTray = true;
        h.Vm.NightlyBuilds = true;
        h.Vm.ClipEnabled = true;
        h.Vm.ShowDiagnosticsHud = true;
        h.Vm.LogVerbose = true;
        h.Vm.AudioOnly = true;
        Assert.Equal(6, h.Saves);
        Assert.Equal(new KiteSettings
        {
            MinimizeToTray = true, UpdateChannel = "nightly", ClipEnabled = true,
            ShowDiagnosticsHud = true, LogVerbose = true, AudioOnly = true,
        }, h.Saved);
        Assert.True(h.Vm.NightlyBuilds);
        Assert.True(h.Vm.AudioOnly);
    }

    [Fact]
    public void Nightly_toggle_saves_and_switches_channel()
    {
        var h = new Harness();
        h.Vm.NightlyBuilds = true;
        Assert.Equal("nightly", h.Saved.UpdateChannel);
        Assert.Equal([("nightly", true)], h.Checks);

        h.Vm.NightlyBuilds = false;
        Assert.Equal("stable", h.Saved.UpdateChannel);
        Assert.Equal([("nightly", true), ("stable", true)], h.Checks);
    }

    [Fact]
    public void Each_chip_saves_its_choice()
    {
        var h = new Harness(new KiteSettings { ClipEnabled = true });
        Assert.Equal(["Auto", "High", "Medium", "Low"], h.Vm.QualityChips.Select(c => c.Label));
        Assert.Equal(["15s", "30s", "60s"], h.Vm.ClipLengthChips.Select(c => c.Label));

        h.Vm.QualityChips[3].Command.Execute(null);
        h.Vm.ClipLengthChips[2].Command.Execute(null);

        Assert.Equal(("low", 60), (h.Saved.StreamQuality, h.Saved.ClipSeconds));
        Assert.True(h.Vm.QualityChips[3].IsOn);
        Assert.False(h.Vm.QualityChips[0].IsOn);
    }

    [Fact]
    public void Audio_output_lists_the_engine_devices_after_the_system_default_and_saves_the_name()
    {
        var h = new Harness();
        Assert.True(h.Vm.ShowAudioOutput);
        h.Vm.SetAudioOutputs("""["Speakers","Headset"]""");
        Assert.Equal(["System default", "Speakers", "Headset"], h.Vm.AudioOutputs);
        Assert.Equal("System default", h.Vm.AudioOutput);

        h.Vm.AudioOutput = "Headset";
        Assert.Equal("Headset", h.Saved.AudioDevice);
        h.Vm.AudioOutput = "System default";
        Assert.Equal("", h.Saved.AudioDevice);
    }

    [Fact]
    public void A_saved_device_that_is_not_listed_stays_selectable()
    {
        var h = new Harness(new KiteSettings { AudioDevice = "Old DAC" });
        h.Vm.SetAudioOutputs("""["Speakers"]""");
        Assert.Equal(["System default", "Speakers", "Old DAC"], h.Vm.AudioOutputs);
        Assert.Equal("Old DAC", h.Vm.AudioOutput);
    }

    [Fact]
    public void Bad_audio_output_json_keeps_only_the_system_default()
    {
        var h = new Harness();
        h.Vm.SetAudioOutputs("not json");
        Assert.Equal(["System default"], h.Vm.AudioOutputs);
    }

    [Fact]
    public void Without_an_engine_the_audio_output_row_is_hidden()
    {
        Assert.False(new Harness(hasEngine: false).Vm.ShowAudioOutput);
    }

    [Fact]
    public void Quality_and_clip_are_disabled_in_audio_only()
    {
        var h = new Harness();
        Assert.True(h.Vm.QualityChips.All(c => c.Command.CanExecute(null)));
        Assert.True(h.Vm.CanToggleClip);
        Assert.False(h.Vm.AudioOnly);

        h.Vm.AudioOnly = true;
        Assert.True(h.Vm.QualityChips.All(c => !c.Command.CanExecute(null)));
        Assert.False(h.Vm.CanToggleClip);
        Assert.True(h.Vm.AudioOnly);
    }

    [Fact]
    public void Clip_length_and_quality_show_only_when_clips_are_enabled()
    {
        var h = new Harness();
        Assert.False(h.Vm.ShowClipOptions);
        h.Vm.ClipEnabled = true;
        Assert.True(h.Vm.ShowClipOptions);
        Assert.False(h.Vm.ClipWhileHidden);
        h.Vm.ClipWhileHidden = true;
        Assert.True(h.Saved.ClipWhileHidden);
        h.Vm.AudioOnly = true;
        Assert.False(h.Vm.ShowClipOptions);
        h.Vm.AudioOnly = false;
        Assert.True(h.Vm.ClipWhileHidden);
        h.Vm.ClipEnabled = false;
        Assert.False(h.Vm.ShowClipOptions);
    }

    [Fact]
    public void Sign_out_raises_the_flow_command_then_closes_settings()
    {
        var h = new Harness();
        Assert.Equal("Sign out", h.Vm.SignOutLabel);
        h.Vm.SignOutCommand.Execute(null);
        Assert.Equal(["signout Signing out…", "close"], h.Calls);
        Assert.False(h.Vm.SignOutCommand.CanExecute(null));

        h.Vm.Opened(); // a later visit starts fresh
        Assert.Equal("Sign out", h.Vm.SignOutLabel);
        Assert.True(h.Vm.SignOutCommand.CanExecute(null));
    }

    [Fact]
    public void Back_closes_settings()
    {
        var h = new Harness();
        h.Vm.CloseCommand.Execute(null);
        Assert.Equal(["close"], h.Calls);
    }

    [Fact]
    public void Picking_a_remap_source_saves_the_override()
    {
        var h = new Harness();
        Assert.Equal(RemapCatalog.Groups, h.Vm.RemapGroups.Select(g => g.Name));
        Assert.Equal(25, h.Vm.RemapGroups.Sum(g => g.Rows.Count));
        var a = h.Row("a");
        Assert.Equal("button:0", a.Selected!.Key);
        Assert.False(a.IsOverridden);

        a.Selected = a.Options.Single(o => o.Key == "button:1");
        Assert.True(a.IsOverridden);
        Assert.Equal("""{"a":{"kind":"button","index":1}}""", h.Saved.ControllerMappingJson);
        Assert.Equal("button:1", a.Selected!.Key);
    }

    [Fact]
    public void Group_headers_in_the_source_list_are_not_choices()
    {
        var a = new Harness().Row("a");
        Assert.Equal(["None", "Buttons", "Triggers", "Left Stick", "Right Stick"], a.Options.Where(o => o.IsHeader).Select(o => o.Label));
        a.Selected = a.Options.First(o => o.IsHeader);
        Assert.Equal("button:0", a.Selected!.Key);
    }

    [Fact]
    public void Remap_reset_and_reset_all()
    {
        var h = new Harness(new KiteSettings
        {
            ControllerMappingJson = """{"a":{"kind":"button","index":1},"b":{"kind":"none"}}""",
        });
        Assert.True(h.Vm.ResetAllCommand.CanExecute(null));
        var a = h.Row("a");
        Assert.True(a.IsOverridden);

        a.ResetCommand.Execute(null);
        Assert.False(a.IsOverridden);
        Assert.Equal("""{"b":{"kind":"none"}}""", h.Saved.ControllerMappingJson);

        h.Vm.ResetAllCommand.Execute(null);
        Assert.Null(h.Saved.ControllerMappingJson);
        Assert.False(h.Row("b").IsOverridden);
        Assert.False(h.Vm.ResetAllCommand.CanExecute(null));
    }

    [Fact]
    public void The_nav_starts_on_general_and_keeps_the_picked_category()
    {
        var h = new Harness();
        Assert.Equal(SettingsNav.Categories.Select(c => c.Label), h.Vm.Nav.Select(n => n.Label));
        Assert.True(h.Vm.IsGeneral);
        Assert.True(h.Vm.Nav[0].IsOn);

        h.Vm.Nav[2].Command.Execute(null);
        Assert.True(h.Vm.IsController);
        Assert.False(h.Vm.IsGeneral);
        Assert.True(h.Vm.Nav[2].IsOn);
        h.Vm.Opened();
        Assert.True(h.Vm.IsController);
    }
}
