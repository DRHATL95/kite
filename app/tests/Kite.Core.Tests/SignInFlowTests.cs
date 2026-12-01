using Kite.Core.SignIn;

namespace Kite.Core.Tests;

public sealed class SignInFlowTests
{
    private const string OneConsole =
        """[{"serverId":"F1","deviceName":"Den","consoleType":"XboxOne","powerState":"On","isDevKit":false,"playPath":"/p"}]""";

    private static SignInFlow Login()
    {
        var f = new SignInFlow();
        f.Start();
        f.OnSignedOut();
        return f;
    }

    private static SignInFlow Waiting()
    {
        var f = Login();
        f.SignInClicked();
        f.OnSignInUrl("https://u");
        return f;
    }

    private static SignInFlow Failed()
    {
        var f = Waiting();
        f.OnError("boom");
        return f;
    }

    private static SignInFlow OnConsoleList()
    {
        var f = new SignInFlow();
        f.Start();
        f.OnSignedIn();
        f.OnConsoles(OneConsole);
        return f;
    }

    [Fact]
    public void Start_checks_sign_in()
    {
        var f = new SignInFlow();
        Assert.Equal(EngineCommand.CheckSignIn, f.Start());
        Assert.Equal(Screen.Checking, f.Screen);
    }

    [Fact]
    public void Startup_signed_in_lists_consoles()
    {
        var f = new SignInFlow();
        f.Start();
        Assert.Equal(EngineCommand.ListConsoles, f.OnSignedIn());
        Assert.Equal(Screen.Consoles, f.Screen);
        Assert.True(f.IsBusy);
    }

    [Fact]
    public void Startup_signed_out_shows_login()
    {
        var f = Login();
        Assert.Equal(Screen.Login, f.Screen);
        Assert.False(f.IsBusy);
    }

    [Fact]
    public void Sign_in_click_clears_error_and_goes_busy()
    {
        var f = Login();
        f.OnError("stale");
        Assert.Equal(EngineCommand.SignIn, f.SignInClicked());
        Assert.Null(f.Error);
        Assert.True(f.IsBusy);
    }

    [Fact]
    public void Busy_blocks_double_sign_in()
    {
        var f = Login();
        f.SignInClicked();
        Assert.Equal(EngineCommand.None, f.SignInClicked());
    }

    [Fact]
    public void Sign_in_url_shows_waiting()
    {
        var f = Waiting();
        Assert.Equal(Screen.Waiting, f.Screen);
        Assert.Equal("https://u", f.SignInUrl);
    }

    [Fact]
    public void Signed_in_while_waiting_lists_consoles()
    {
        var f = Waiting();
        Assert.Equal(EngineCommand.ListConsoles, f.OnSignedIn());
        Assert.Equal(Screen.Consoles, f.Screen);
    }

    [Theory]
    [InlineData("signin")]
    [InlineData("consoles")]
    [InlineData("signout")]
    [InlineData("none")]
    public void Error_goes_to_the_pending_operation(string pending)
    {
        var f = OnConsoleList();
        switch (pending)
        {
            case "signin":
                f = Login();
                f.SignInClicked();
                f.OnError("e");
                Assert.Equal(Screen.SignInFailed, f.Screen);
                Assert.False(f.IsBusy);
                break;
            case "consoles":
                f.RefreshClicked();
                f.OnError("e");
                Assert.Equal(Screen.Consoles, f.Screen);
                Assert.Single(f.Consoles);
                Assert.False(f.IsBusy);
                break;
            case "signout":
                f.SignOutClicked();
                f.OnError("e");
                Assert.Equal(Screen.Login, f.Screen);
                Assert.Empty(f.Consoles);
                break;
            default:
                f.OnError("e");
                Assert.Equal(Screen.Consoles, f.Screen);
                break;
        }
        Assert.Equal("e", f.Error);
    }

    [Fact]
    public void Try_again_keeps_failed_screen_busy_until_url()
    {
        var f = Failed();
        Assert.Equal(EngineCommand.SignIn, f.TryAgainClicked());
        Assert.Equal(Screen.SignInFailed, f.Screen);
        Assert.True(f.IsBusy);
        Assert.Equal("boom", f.Error);
        f.OnSignInUrl("https://new");
        Assert.Equal(Screen.Waiting, f.Screen);
        Assert.Equal("https://new", f.SignInUrl);
        Assert.Null(f.Error);
    }

    [Fact]
    public void Back_to_start_clears_url_and_error()
    {
        var f = Failed();
        Assert.Equal(EngineCommand.None, f.BackToStartClicked());
        Assert.Equal(Screen.Login, f.Screen);
        Assert.Null(f.SignInUrl);
        Assert.Null(f.Error);
    }

    [Fact]
    public void Late_signed_in_after_back_to_start_is_ignored()
    {
        var f = Failed();
        f.BackToStartClicked();
        Assert.Equal(EngineCommand.None, f.OnSignedIn());
        f.OnError("late");
        Assert.Equal(Screen.Login, f.Screen);
        Assert.Null(f.Error);
    }

    [Fact]
    public void Refresh_lists_consoles_unless_busy()
    {
        var f = OnConsoleList();
        Assert.Equal(EngineCommand.ListConsoles, f.RefreshClicked());
        Assert.Equal(EngineCommand.None, f.RefreshClicked());
    }

    [Fact]
    public void Consoles_replace_list_and_set_loaded()
    {
        var f = OnConsoleList();
        Assert.True(f.ConsolesLoaded);
        Assert.Equal("Den", f.Consoles[0].DeviceName);
        Assert.False(f.IsBusy);
    }

    [Fact]
    public void Malformed_consoles_keep_old_list_and_set_error()
    {
        var f = OnConsoleList();
        f.RefreshClicked();
        f.OnConsoles("not json");
        Assert.Equal("Couldn't read the console list.", f.Error);
        Assert.Single(f.Consoles);
        Assert.False(f.IsBusy);
    }

    [Fact]
    public void Sign_out_returns_to_login_and_clears_consoles()
    {
        var f = OnConsoleList();
        Assert.Equal(EngineCommand.SignOut, f.SignOutClicked());
        f.OnSignedOut();
        Assert.Equal(Screen.Login, f.Screen);
        Assert.Empty(f.Consoles);
        Assert.False(f.ConsolesLoaded);
    }

    [Fact]
    public void Late_consoles_after_sign_out_are_ignored()
    {
        var f = OnConsoleList();
        f.RefreshClicked();
        f.SignOutClicked();
        f.OnConsoles(OneConsole);
        f.OnSignedOut();
        f.OnConsoles(OneConsole);
        Assert.Empty(f.Consoles);
        Assert.Equal(Screen.Login, f.Screen);
    }

    [Fact]
    public void Console_error_keeps_sign_out_available()
    {
        var f = new SignInFlow();
        f.Start();
        f.OnSignedIn();
        f.OnError("net");
        Assert.Equal(Screen.Consoles, f.Screen);
        Assert.Equal(EngineCommand.SignOut, f.SignOutClicked());
    }

    [Fact]
    public void Open_failure_shows_copy_hint()
    {
        var f = Waiting();
        f.BrowserOpenFailed();
        Assert.Equal("Couldn't open the browser automatically — use \"Copy link\" and open it manually.", f.Error);
    }

    [Fact]
    public void Startup_error_leaves_checking_for_login()
    {
        var f = new SignInFlow();
        f.Start();
        f.OnError("keychain");
        Assert.Equal(Screen.Login, f.Screen);
        Assert.Equal("keychain", f.Error);
    }

    [Fact]
    public void Back_to_start_is_refused_while_try_again_is_busy()
    {
        var f = Failed();
        f.TryAgainClicked();
        Assert.Equal(EngineCommand.None, f.BackToStartClicked());
        Assert.Equal(Screen.SignInFailed, f.Screen);
        Assert.True(f.IsBusy);
    }

    [Fact]
    public void Browser_opened_clears_the_open_failure()
    {
        var f = Waiting();
        f.BrowserOpenFailed();
        f.BrowserOpened();
        Assert.Null(f.Error);
    }

    [Fact]
    public void ConsolesLoading_tracks_every_console_refresh()
    {
        var f = OnConsoleList();
        Assert.False(f.ConsolesLoading);
        f.RefreshClicked();
        Assert.True(f.ConsolesLoading);
    }

    [Fact]
    public void Open_failure_outside_waiting_is_ignored()
    {
        var f = Login();
        f.BrowserOpenFailed();
        Assert.Null(f.Error);
        var c = OnConsoleList();
        c.BrowserOpenFailed();
        Assert.Null(c.Error);
    }

    [Fact]
    public void Wrong_state_calls_are_ignored()
    {
        var f = Login();
        Assert.Equal(EngineCommand.None, f.TryAgainClicked());
        Assert.Equal(EngineCommand.None, f.RefreshClicked());
        Assert.Equal(EngineCommand.None, f.SignOutClicked());
        Assert.Equal(EngineCommand.None, f.OnSignedOut());
        Assert.Equal(EngineCommand.None, f.OnSignedIn());
        f.OnSignInUrl("x");
        f.OnConsoles(OneConsole);
        Assert.Equal(Screen.Login, f.Screen);
        Assert.Null(f.SignInUrl);
        Assert.Empty(f.Consoles);
        Assert.Equal(EngineCommand.None, f.Start());
    }

    [Fact]
    public void Return_to_login_resets_abandoned_debt()
    {
        var f = OnConsoleList();
        f.RefreshClicked();
        f.PlayClicked(f.Consoles[0]); // abandons the refresh
        f.StreamEnded(null);
        f.SignOutClicked();
        f.OnSignedOut();
        Assert.False(f.TakeAbandonedError());
        f.SignInClicked();
        f.OnSignInUrl("https://u");
        f.OnSignedIn();
        f.OnConsoles(OneConsole);
        Assert.Single(f.Consoles); // not swallowed as the old abandoned result
    }

    [Fact]
    public void Sign_out_pending_hides_empty_state()
    {
        var f = OnConsoleList();
        Assert.True(f.ShowEmptyConsoles);
        f.SignOutClicked();
        Assert.False(f.ShowEmptyConsoles);
        f.OnSignedOut();
        Assert.True(f.ShowEmptyConsoles);
    }
}
