using Kite.Core.Consoles;

namespace Kite.Core.SignIn;

public enum Screen { Checking, Login, Waiting, SignInFailed, Consoles, Stream }

public enum EngineCommand { None, CheckSignIn, SignIn, SignOut, ListConsoles, Connect }

/// <summary>
/// Screen routing for sign-in and the console list. Pure state: no UI, async or events.
/// Callers send the returned <see cref="EngineCommand"/> to the engine.
/// Rule: every method is safe in every state; a call or event that does not fit the current
/// state is ignored and returns <see cref="EngineCommand.None"/>.
/// </summary>
public sealed class SignInFlow
{
    private enum Pending { None, SignIn, Consoles, SignOut }

    private Pending _pending;
    private bool _started;
    private int _abandoned;

    public Screen Screen { get; private set; } = Screen.Checking;
    public string? SignInUrl { get; private set; }
    public string? Error { get; private set; }
    public bool IsBusy => _pending != Pending.None;
    /// <summary>False while a sign-out is pending, so the empty state doesn't flash over the list being cleared.</summary>
    public bool ShowEmptyConsoles => _pending != Pending.SignOut;
    public bool ConsolesLoading => _pending == Pending.Consoles;
    // Contract: the flow replaces this list (a new instance per OnConsoles / sign-out), never mutates it; MainViewModel.Refresh() reuses its rows by reference.
    public IReadOnlyList<XboxConsole> Consoles { get; private set; } = [];
    public bool ConsolesLoaded { get; private set; }
    public XboxConsole? StreamTarget { get; private set; }

    /// <summary>A notice after a stream ends; separate from <see cref="Error"/>.</summary>
    public string? Banner { get; private set; }

    public EngineCommand Start()
    {
        if (_started) return EngineCommand.None;
        _started = true;
        Screen = Screen.Checking;
        return EngineCommand.CheckSignIn;
    }

    public EngineCommand SignInClicked()
    {
        if (Screen != Screen.Login || IsBusy) return EngineCommand.None;
        Error = null;
        _pending = Pending.SignIn;
        return EngineCommand.SignIn;
    }

    /// <summary>Keeps the failed screen (and its error) until the new URL arrives, as 1.x does.</summary>
    public EngineCommand TryAgainClicked()
    {
        if (Screen != Screen.SignInFailed || IsBusy) return EngineCommand.None;
        _pending = Pending.SignIn;
        return EngineCommand.SignIn;
    }

    /// <summary>Refused while a try-again awaits its URL, so its events can't be misattributed later.</summary>
    public EngineCommand BackToStartClicked()
    {
        if (Screen != Screen.SignInFailed || IsBusy) return EngineCommand.None;
        _pending = Pending.None;
        Screen = Screen.Login;
        SignInUrl = null;
        Error = null;
        return EngineCommand.None;
    }

    public EngineCommand RefreshClicked()
    {
        if (Screen != Screen.Consoles || IsBusy) return EngineCommand.None;
        Error = null;
        _pending = Pending.Consoles;
        return EngineCommand.ListConsoles;
    }

    /// <summary>Allowed while a console list is loading; that list's late result is then ignored.</summary>
    public EngineCommand SignOutClicked()
    {
        if (Screen != Screen.Consoles || _pending is Pending.SignOut or Pending.SignIn) return EngineCommand.None;
        Error = null;
        _pending = Pending.SignOut;
        return EngineCommand.SignOut;
    }

    public EngineCommand PlayClicked(XboxConsole console)
    {
        // A list refresh may be in flight (the old list is still shown); Play drops it. Sign-in/out still block.
        if (Screen != Screen.Consoles || _pending is Pending.SignIn or Pending.SignOut || !ConsolePresentation.IsConnectable(console.PowerState)) return EngineCommand.None;
        if (_pending == Pending.Consoles) _abandoned++; // its result (or error) will still arrive
        _pending = Pending.None;
        StreamTarget = console;
        Banner = null;
        Error = null;
        Screen = Screen.Stream;
        return EngineCommand.Connect;
    }

    /// <summary>Back to the list with the end message as a banner, refreshing the list as 1.x does.</summary>
    public EngineCommand StreamEnded(string? message)
    {
        if (Screen != Screen.Stream) return EngineCommand.None;
        StreamTarget = null;
        Screen = Screen.Consoles;
        Banner = message;
        _pending = Pending.Consoles;
        return EngineCommand.ListConsoles;
    }

    public void DismissBanner() => Banner = null;

    public EngineCommand OnSignInUrl(string url)
    {
        if (_pending != Pending.SignIn) return EngineCommand.None;
        Screen = Screen.Waiting;
        SignInUrl = url;
        Error = null;
        return EngineCommand.None;
    }

    public EngineCommand OnSignedIn()
    {
        if (Screen == Screen.Stream || (Screen != Screen.Checking && _pending != Pending.SignIn)) return EngineCommand.None;
        Screen = Screen.Consoles;
        SignInUrl = null;
        Error = null;
        _pending = Pending.Consoles;
        return EngineCommand.ListConsoles;
    }

    public EngineCommand OnSignedOut()
    {
        if (Screen == Screen.Stream) return EngineCommand.None;
        if (Screen == Screen.Checking) Screen = Screen.Login;
        else if (_pending == Pending.SignOut) ResetToLogin();
        return EngineCommand.None;
    }

    public EngineCommand OnConsoles(string json)
    {
        if (_abandoned > 0) { _abandoned--; return EngineCommand.None; } // the dropped refresh answered; it is done
        if (Screen != Screen.Consoles || _pending != Pending.Consoles) return EngineCommand.None;
        _pending = Pending.None;
        if (ConsoleJson.TryParse(json, out var parsed))
        {
            Consoles = parsed;
            ConsolesLoaded = true;
        }
        else
        {
            Error = "Couldn't read the console list.";
        }
        return EngineCommand.None;
    }

    /// <summary>True (once per call) when an Error is owed to a console refresh that <see cref="PlayClicked"/> dropped.</summary>
    public bool TakeAbandonedError()
    {
        if (_abandoned == 0) return false;
        _abandoned--;
        return true;
    }

    /// <summary>The engine's Error event carries no origin, so route it by what is pending.</summary>
    public EngineCommand OnError(string message)
    {
        if (Screen == Screen.Stream) return EngineCommand.None;
        var pending = _pending;
        if (pending == Pending.None && Screen == Screen.Login) return EngineCommand.None; // abandoned sign-in
        if (pending == Pending.None && Screen == Screen.Checking) Screen = Screen.Login; // the startup check failed
        _pending = Pending.None;
        Error = message;
        if (pending == Pending.SignIn) Screen = Screen.SignInFailed;
        else if (pending == Pending.SignOut) ResetToLogin(); // 1.x resets locally even when the backend fails
        return EngineCommand.None;
    }

    public void BrowserOpenFailed()
    {
        if (Screen == Screen.Waiting) Error = "Couldn't open the browser automatically — use \"Copy link\" and open it manually.";
    }

    /// <summary>A manual open worked: drop the stale "couldn't open" hint.</summary>
    public void BrowserOpened()
    {
        if (Screen == Screen.Waiting) Error = null;
    }

    private void ResetToLogin()
    {
        _pending = Pending.None;
        _abandoned = 0;
        Screen = Screen.Login;
        Consoles = [];
        ConsolesLoaded = false;
        SignInUrl = null;
    }
}
