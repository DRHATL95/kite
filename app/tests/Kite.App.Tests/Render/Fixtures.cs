using System.Text.Json;
using Kite.App.ViewModels;
using Kite.Core.Consoles;
using Kite.Core.Controller;
using Kite.Core.Settings;
using Kite.Core.SignIn;
using Kite.Core.Stream;
using Kite.Engine;

namespace Kite.App.Tests.Render;

/// <summary>View models in each screen's state, built through the same public calls the app makes. All data is made up.</summary>
public static class Fixtures
{
    private sealed class NoEngine : IStreamEngine
    {
        public void Connect(string serverId, StreamOptions o) { }
        public void Disconnect() { }
        public void SetVolume(float v) { }
        public void SetVideoEnabled(bool on, bool keepClipping = false) { }
        public void SaveClip(string dir) { }
        public void SetControllerMapping(string? json) { }
        public bool Key(string w3cCode, bool down) => true;
        public void ReleaseKeys() { }
    }

    private static readonly XboxConsole Den = new("F1", "Living Room", "XboxSeriesX", "On", false, "/p/1");

    private static UpdateViewModel NoUpdates() =>
        new(false, () => "stable", (_, _) => Task.FromResult<string?>(null), _ => Task.CompletedTask);

    public static MainViewModel ForFlow(SignInFlow flow) => new(null, NoUpdates(), flow);

    private static SignInFlow AtLogin()
    {
        var flow = new SignInFlow();
        flow.Start();
        flow.OnSignedOut(); // the startup check found no session
        return flow;
    }

    public static MainViewModel Login() => ForFlow(AtLogin());

    public static MainViewModel Waiting()
    {
        var flow = AtLogin();
        flow.SignInClicked();
        flow.OnSignInUrl("https://login.microsoftonline.com/consumers/oauth2/v2.0/devicecode?user_code=KT4D9X2B");
        return ForFlow(flow);
    }

    /// <summary>The startup sign-in check is still running: "Checking saved sign-in…" in place of the button.</summary>
    public static MainViewModel LoginChecking()
    {
        var flow = new SignInFlow();
        flow.Start();
        return ForFlow(flow);
    }

    /// <summary>The startup check failed: the login screen with its error under the button.</summary>
    public static MainViewModel LoginError()
    {
        var flow = new SignInFlow();
        flow.Start();
        flow.OnError("Couldn't check your saved sign-in. Check your connection and try again.");
        return ForFlow(flow);
    }

    /// <summary>Waiting, with the "couldn't open the browser" hint above the waiting line.</summary>
    public static MainViewModel WaitingError()
    {
        var flow = AtLogin();
        flow.SignInClicked();
        flow.OnSignInUrl("https://login.microsoftonline.com/consumers/oauth2/v2.0/devicecode?user_code=KT4D9X2B");
        flow.BrowserOpenFailed();
        return ForFlow(flow);
    }

    public static MainViewModel SignInFailed()
    {
        var flow = AtLogin();
        flow.SignInClicked();
        flow.OnError("Sign-in failed: the sign-in window was closed before it finished.");
        return ForFlow(flow);
    }

    public static MainViewModel ConsoleList(params (string name, string type, string power, bool devKit)[] consoles) => ForFlow(ConsoleFlow(consoles));

    public static SignInFlow ConsoleFlow(params (string name, string type, string power, bool devKit)[] consoles)
    {
        var flow = new SignInFlow();
        flow.Start();
        flow.OnSignedIn();
        flow.OnConsoles(ConsolesJson(consoles));
        return flow;
    }

    /// <summary>The engine's console list payload.</summary>
    public static string ConsolesJson(params (string name, string type, string power, bool devKit)[] consoles) =>
        JsonSerializer.Serialize(consoles.Select((c, i) => new
        {
            serverId = $"F{i + 1}",
            deviceName = c.name,
            consoleType = c.type,
            powerState = c.power,
            isDevKit = c.devKit,
            playPath = $"/p/{i + 1}",
        }));

    /// <summary>Signed in, the first list still loading.</summary>
    public static MainViewModel ConsoleListLoading()
    {
        var flow = new SignInFlow();
        flow.Start();
        flow.OnSignedIn();
        return ForFlow(flow);
    }

    public static MainViewModel ConsoleListError()
    {
        var flow = new SignInFlow();
        flow.Start();
        flow.OnSignedIn();
        flow.OnError("Couldn't reach Xbox services. Check your connection and try again.");
        return ForFlow(flow);
    }

    /// <summary>The stream just ended: a banner over the old list, which is refreshing.</summary>
    public static MainViewModel ConsoleListBannerRefreshing()
    {
        var flow = ConsoleFlow(("Living Room", "XboxSeriesX", "On", false), ("Bedroom", "XboxSeriesS", "Standby", false));
        flow.PlayClicked(flow.Consoles[0]);
        flow.StreamEnded("The connection to your console was lost.");
        return ForFlow(flow);
    }

    public static MainViewModel ConsoleListDefault() => ConsoleList(
        ("Living Room", "XboxSeriesX", "On", false),
        ("Bedroom", "XboxSeriesS", "Standby", false),
        ("Office", "XboxOne", "Off", false),
        ("Dev box", "XboxSeriesX", "On", true));

    public static MainViewModel ConsoleListOne() => ConsoleList(("Living Room", "XboxSeriesX", "On", false));

    public static MainViewModel ConsoleListSix() => ConsoleList(
        ("Living Room", "XboxSeriesX", "On", false),
        ("Bedroom", "XboxSeriesS", "Standby", false),
        ("Office", "XboxOne", "Off", false),
        ("Dev box", "XboxSeriesX", "On", true),
        ("Basement", "XboxOneX", "Off", false),
        ("Guest room", "XboxOneS", "Standby", false));

    /// <summary>Exactly 40 characters on the hero and on a Dev Kit row, to prove the ellipsis and that nothing overlaps Play.</summary>
    public static MainViewModel ConsoleListLongName() => ConsoleList(
        ("The Living Room Console Upstairs Next To", "XboxSeriesX", "On", false),
        ("The Basement Dev Kit Console Number 1234", "XboxSeriesX", "On", true),
        ("Bedroom", "XboxSeriesS", "Standby", false));

    public static MainViewModel ConsoleListAllOff() => ConsoleList(
        ("Living Room", "XboxSeriesX", "Off", false),
        ("Bedroom", "XboxSeriesS", "Off", false),
        ("Office", "XboxOne", "Off", false));

    private static StreamViewModel NewStream(KiteSettings? settings = null)
    {
        var vm = new StreamViewModel(new NoEngine(), Den, settings ?? new KiteSettings(), _ => { }, (_, _) => { });
        vm.Start();
        return vm;
    }

    private static void Raise(StreamViewModel vm, params KiteEventKind[] kinds)
    {
        foreach (var kind in kinds) vm.OnEvent(new KiteEvent(kind, null, 0, KiteEndReason.None));
    }

    /// <summary>The splash, mid-handshake.</summary>
    public static StreamViewModel Connecting()
    {
        var vm = NewStream();
        Raise(vm, KiteEventKind.Connecting, KiteEventKind.Connected);
        return vm;
    }

    /// <summary>The splash with the diagnostics HUD enabled and its panel opened: neither may show over the splash.</summary>
    public static StreamViewModel ConnectingHud()
    {
        var vm = NewStream(new KiteSettings { ShowDiagnosticsHud = true });
        Raise(vm, KiteEventKind.Connecting, KiteEventKind.Connected);
        vm.ToggleHud();
        return vm;
    }

    /// <summary>The splash again after a drop: reconnect attempt 2 of 3.</summary>
    public static StreamViewModel Reconnecting()
    {
        var vm = NewStream();
        Raise(vm, KiteEventKind.Connecting, KiteEventKind.Connected, KiteEventKind.FirstFrame);
        vm.OnEvent(new KiteEvent(KiteEventKind.Reconnecting, null, 2, KiteEndReason.None));
        return vm;
    }

    /// <summary>Streaming, with the diagnostics pill opened.</summary>
    public static StreamViewModel StreamHud()
    {
        var vm = NewStream(new KiteSettings { ShowDiagnosticsHud = true });
        Raise(vm, KiteEventKind.Connecting, KiteEventKind.Connected, KiteEventKind.FirstFrame);
        vm.OnEvent(new KiteEvent(KiteEventKind.Stats, null, 0, KiteEndReason.None,
            new KiteStats(18000, 60, 0, 120000, 0.4f, 3.2f, 24, 2, 0, 1920, 1080)));
        vm.ToggleHud();
        return vm;
    }

    /// <summary>Streaming with clipping on: the controls pill gains its Clip button, its widest form.</summary>
    public static StreamViewModel StreamClip()
    {
        var vm = NewStream(new KiteSettings { ClipEnabled = true });
        Raise(vm, KiteEventKind.Connecting, KiteEventKind.Connected, KiteEventKind.FirstFrame);
        return vm;
    }

    public static StreamViewModel HiddenVideo(bool keepClipping)
    {
        var vm = NewStream(new KiteSettings { ClipEnabled = true, ClipWhileHidden = keepClipping });
        Raise(vm, KiteEventKind.Connecting, KiteEventKind.Connected, KiteEventKind.FirstFrame);
        vm.ToggleVideoCommand.Execute(null);
        return vm;
    }

    public static StreamViewModel AudioOnly()
    {
        var vm = NewStream(new KiteSettings { AudioOnly = true });
        Raise(vm, KiteEventKind.Connecting, KiteEventKind.Connected, KiteEventKind.FirstFrame);
        return vm;
    }

    /// <summary>Audio only with the diagnostics pill opened: the FPS and Loss tiles drop out.</summary>
    public static StreamViewModel AudioOnlyHud()
    {
        var vm = NewStream(new KiteSettings { AudioOnly = true, ShowDiagnosticsHud = true });
        Raise(vm, KiteEventKind.Connecting, KiteEventKind.Connected, KiteEventKind.FirstFrame);
        vm.OnEvent(new KiteEvent(KiteEventKind.Stats, null, 0, KiteEndReason.None,
            new KiteStats(18000, 60, 0, 120000, 0.4f, 3.2f, 24, 2, 0, 1920, 1080)));
        vm.ToggleHud();
        return vm;
    }

    /// <summary>An installed build that has just checked: Settings shows "Check for updates", "You're on the latest stable build."</summary>
    private static UpdateViewModel UpToDate()
    {
        var update = new UpdateViewModel(true, () => "stable", (_, _) => Task.FromResult<string?>(null), _ => Task.CompletedTask);
        update.CheckOnLaunch().GetAwaiter().GetResult();
        return update;
    }

    /// <param name="page">A <see cref="SettingsNav"/> id: general, stream, controller, about or diagnostics.</param>
    /// <param name="settings">The saved settings the page reads (defaults when null).</param>
    public static SettingsViewModel Settings(string page, KiteSettings? settings = null)
    {
        var s = settings ?? new KiteSettings();
        var vm = new SettingsViewModel(() => s, _ => { }, true, () => { }, () => { }, UpToDate());
        vm.Opened();
        var label = SettingsNav.Categories.Single(c => c.Id == page).Label;
        vm.Nav.Single(c => c.Label == label).Command.Execute(null);
        return vm;
    }

    /// <summary>README 05a-05e's state: tray on, nightly off, clipping on at 30 s, the HUD on, Auto quality.</summary>
    public static SettingsViewModel SettingsLikeReadme(string page) =>
        Settings(page, new KiteSettings { MinimizeToTray = true, ClipEnabled = true, ClipSeconds = 30, ShowDiagnosticsHud = true });

    /// <summary>The controller page with A re-bound to B (one overridden row, so Reset all is live).</summary>
    public static SettingsViewModel SettingsControllerOverridden() =>
        Settings("controller", new KiteSettings
        {
            ControllerMappingJson = RemapMapping.Parse(null).With("a", RemapCatalog.OptionKeyToSource("button:1")).ToJson(),
        });

    /// <summary>The console list with an update on offer: the banner (as MainWindow docks it) above the list.</summary>
    public static MainViewModel UpdateBannerShown()
    {
        var update = new UpdateViewModel(true, () => "stable", (_, _) => Task.FromResult<string?>("2.0.1"), _ => Task.CompletedTask);
        update.CheckOnLaunch().GetAwaiter().GetResult();
        var flow = ConsoleFlow(("Living Room", "XboxSeriesX", "On", false), ("Bedroom", "XboxSeriesS", "Standby", false), ("Office", "XboxOne", "Off", false));
        return new MainViewModel(null, update, flow);
    }

    /// <summary>A clip-saved toast with its Reveal action (the delay never finishes, so it stays up).</summary>
    public static ToastViewModel ToastWithReveal()
    {
        var toast = new ToastViewModel(_ => { }, _ => new TaskCompletionSource().Task);
        toast.Show("Clip saved", "C:/clips/kite-clip.mp4");
        return toast;
    }
}
