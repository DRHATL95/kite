using Kite.App.Tests.Render;
using Kite.App.ViewModels;
using Kite.Core.Consoles;
using Kite.Core.SignIn;

namespace Kite.App.Tests;

public sealed class ConsoleListViewModelTests
{
    private static MainViewModel List(params (string name, string power)[] consoles) =>
        Fixtures.ConsoleList(consoles.Select(c => (c.name, "XboxSeriesX", c.power, false)).ToArray());

    private static string[] Names(IEnumerable<ConsoleItemViewModel> items) => items.Select(c => c.DeviceName).ToArray();

    [Fact]
    public void Hero_is_the_first_console_that_is_on()
    {
        var vm = List(("A", "Standby"), ("B", "On"), ("C", "On"));
        Assert.Equal("B", vm.HeroConsole?.DeviceName);
        Assert.Equal(["A", "C"], Names(vm.OtherConsoles));
        Assert.True(vm.HasOtherConsoles);
        Assert.Equal(PowerTone.Success, vm.HeroConsole!.Tone);
        Assert.Equal("ON", vm.HeroConsole.StateLabel);
    }

    [Fact]
    public void Hero_falls_back_to_the_first_console()
    {
        var vm = List(("A", "Standby"), ("B", "Off"));
        Assert.Equal("A", vm.HeroConsole?.DeviceName);
        Assert.Equal(["B"], Names(vm.OtherConsoles));
        Assert.Equal(PowerTone.Warn, vm.HeroConsole!.Tone);
        Assert.Equal("STANDBY", vm.HeroConsole.StateLabel);
        Assert.Equal(1, vm.HeroConsole.RowOpacity);
    }

    [Fact]
    public void All_off_hero_cannot_play_and_dims()
    {
        var vm = List(("A", "Off"));
        var hero = vm.HeroConsole!;
        Assert.Equal("A", hero.DeviceName);
        Assert.True(hero.IsOff);
        Assert.Equal(PowerTone.Danger, hero.Tone);
        Assert.Equal("OFFLINE", hero.StateLabel);
        Assert.False(hero.Play.CanExecute(null));
        Assert.Equal(0.6, hero.RowOpacity);
    }

    [Fact]
    public void Single_console_has_no_others()
    {
        var vm = List(("A", "On"));
        Assert.False(vm.HasOtherConsoles);
        Assert.Empty(vm.OtherConsoles);
    }

    [Fact]
    public void Empty_list_has_no_hero()
    {
        var vm = List();
        Assert.Null(vm.HeroConsole);
        Assert.Empty(vm.OtherConsoles);
        Assert.False(vm.HasOtherConsoles);
    }

    [Fact]
    public void Refresh_keeps_the_list_visible()
    {
        var flow = Fixtures.ConsoleFlow(("A", "XboxSeriesX", "On", false), ("B", "XboxSeriesX", "Off", false));
        flow.RefreshClicked();
        var vm = Fixtures.ForFlow(flow);
        Assert.True(vm.ShowList);
        Assert.False(vm.ShowLoading);
        Assert.True(vm.IsRefreshing);
    }

    [Fact]
    public void First_load_shows_loading()
    {
        var flow = new SignInFlow();
        flow.Start();
        flow.OnSignedIn();
        var vm = Fixtures.ForFlow(flow);
        Assert.True(vm.ShowLoading);
        Assert.False(vm.ShowList);
        Assert.False(vm.IsRefreshing);
    }

    [Fact]
    public void A_refresh_in_flight_keeps_the_same_rows()
    {
        var vm = Fixtures.ConsoleListBannerRefreshing();
        var (hero, others) = (vm.HeroConsole, vm.OtherConsoles);
        vm.DismissBannerCommand.Execute(null); // runs Refresh() with the same console list
        Assert.Same(hero, vm.HeroConsole);
        Assert.Same(others, vm.OtherConsoles);
    }

    [Fact]
    public void A_new_list_replaces_the_rows_with_fresh_state()
    {
        var flow = Fixtures.ConsoleFlow(("A", "XboxSeriesX", "On", false), ("B", "XboxSeriesX", "On", false));
        var vm = Fixtures.ForFlow(flow);
        var (hero, others) = (vm.HeroConsole!, vm.OtherConsoles);
        Assert.True(hero.Play.CanExecute(null));
        flow.RefreshClicked();
        flow.OnConsoles(Fixtures.ConsolesJson(("A", "XboxSeriesX", "Off", false), ("B", "XboxSeriesX", "On", false)));
        vm.DismissBannerCommand.Execute(null); // runs Refresh() with the new list
        Assert.NotSame(hero, vm.HeroConsole);
        Assert.NotSame(others, vm.OtherConsoles);
        Assert.Equal("B", vm.HeroConsole!.DeviceName); // the only console still On
        var a = vm.OtherConsoles.Single();
        Assert.Equal(PowerTone.Danger, a.Tone);
        Assert.False(a.Play.CanExecute(null));
    }
}
