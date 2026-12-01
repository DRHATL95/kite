using System.Windows.Input;
using Avalonia.Threading;
using Kite.App.Mvvm;
using Kite.Core;
using Kite.Core.Consoles;
using Kite.Core.SignIn;
using Kite.Engine;

namespace Kite.App.ViewModels;

/// <summary>Owns the engine and the sign-in flow; every flow call is followed by Refresh().</summary>
public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly KiteEngine? _engine;
    private readonly SignInFlow _flow;
    private readonly RelayCommand _signIn, _tryAgain, _back, _refresh, _openPage, _copy, _dismissBanner;
    private bool _settingsOpen;
    private string _copyLabel = "Copy link";
    private int _copyGen;

    /// <summary>Set by the window: opens a URL in the browser, false on failure.</summary>
    public Func<string, Task<bool>>? OpenUrl { get; set; }

    /// <summary>Set by the window: puts text on the clipboard.</summary>
    public Func<string, Task>? CopyText { get; set; }

    /// <summary>Set by the window: toggles fullscreen.</summary>
    public Action? ToggleFullscreen { get; set; }

    /// <summary>Set by the app: shows a saved clip in the file manager.</summary>
    public Action<string>? RevealFile { get; set; }

    /// <summary>The app's one toast, shown above every screen.</summary>
    public ToastViewModel Toast { get; }

    /// <summary>The update banner's state, shown above every screen except the stream.</summary>
    public UpdateViewModel Update { get; }

    /// <summary>Lives as long as the app, so the picked category is kept between visits.</summary>
    public SettingsViewModel Settings { get; }

    /// <summary>The full-window Settings overlay; shown only on the console list, and closed by leaving it.</summary>
    public bool SettingsOpen { get => _settingsOpen && IsConsoles; private set => SetField(ref _settingsOpen, value); }

    /// <summary>The current stream; null off the stream screen.</summary>
    public StreamViewModel? Stream { get; private set; }

    /// <param name="engine">Null when libkite failed to load; every engine command then reports that.</param>
    public MainViewModel(KiteEngine? engine, UpdateViewModel update) : this(engine, update, new SignInFlow(), false) { }

    /// <summary>Test seam: starts from the given flow's state, refreshed so the screen shows it.</summary>
    internal MainViewModel(KiteEngine? engine, UpdateViewModel update, SignInFlow flow) : this(engine, update, flow, true) { }

    private MainViewModel(KiteEngine? engine, UpdateViewModel update, SignInFlow flow, bool refresh)
    {
        _engine = engine;
        _flow = flow;
        Update = update;
        Toast = new ToastViewModel(path => RevealFile?.Invoke(path));
        _signIn = new(() => Run(_flow.SignInClicked()), () => !_flow.IsBusy);
        _tryAgain = new(() => Run(_flow.TryAgainClicked()), () => !_flow.IsBusy);
        _back = new(() => Run(_flow.BackToStartClicked()), () => !_flow.IsBusy);
        _refresh = new(() => Run(_flow.RefreshClicked()), () => !_flow.IsBusy);
        _openPage = new(() => _ = OpenAsync(), () => _flow.SignInUrl is not null);
        _copy = new(() => _ = CopyAsync(), () => _flow.SignInUrl is not null);
        _dismissBanner = new(() =>
        {
            _flow.DismissBanner();
            Refresh();
        });
        Settings = new SettingsViewModel(() => Program.Settings, Program.UpdateSettings, _engine is not null,
            () => Run(_flow.SignOutClicked()), CloseSettings, update);
        OpenSettingsCommand = new RelayCommand(OpenSettings);
        if (_engine is not null) _engine.Event += e => Dispatcher.UIThread.Post(() => OnEngineEvent(e));
        if (refresh) Refresh();
    }

    public Screen Screen => _flow.Screen;
    public bool IsChecking => Screen == Screen.Checking;
    public bool IsLogin => Screen is Screen.Login or Screen.Checking;
    public bool IsWaiting => Screen == Screen.Waiting;
    public bool IsFailed => Screen == Screen.SignInFailed;
    public bool IsConsoles => Screen == Screen.Consoles;
    public bool IsStream => Screen == Screen.Stream;
    public string? Banner => _flow.Banner;
    public bool HasBanner => _flow.Banner is not null;
    public bool CanSignIn => Screen == Screen.Login;
    public string? SignInUrl => _flow.SignInUrl;
    public string? Error => _flow.Error;
    public bool HasError => _flow.Error is not null;
    public bool IsBusy => _flow.IsBusy;
    // Exactly one of loading / error / empty / list shows on the console screen (error wins). A refresh keeps the list; loading is the first load only.
    public bool ShowError => IsConsoles && HasError;
    public bool ShowLoading => IsConsoles && !HasError && _flow.ConsolesLoading && _flow.Consoles.Count == 0;
    public bool ShowEmpty => IsConsoles && !HasError && !_flow.ConsolesLoading && _flow.Consoles.Count == 0 && _flow.ShowEmptyConsoles;
    public bool ShowList => IsConsoles && !HasError && _flow.Consoles.Count > 0; // stays up while a refresh runs (IsRefreshing)
    public string DisplayName => AppPaths.DisplayName;
    public string CopyLabel { get => _copyLabel; private set => SetField(ref _copyLabel, value); }
    public IReadOnlyList<ConsoleItemViewModel> Consoles { get; private set; } = [];
    public ConsoleItemViewModel? HeroConsole { get; private set; }
    public IReadOnlyList<ConsoleItemViewModel> OtherConsoles { get; private set; } = [];
    public bool HasOtherConsoles => OtherConsoles.Count > 0;
    /// <summary>A refresh while a list is shown.</summary>
    public bool IsRefreshing => _flow.ConsolesLoading && Consoles.Count > 0;

    public ICommand SignInCommand => _signIn;
    public ICommand TryAgainCommand => _tryAgain;
    public ICommand BackCommand => _back;
    public ICommand RefreshCommand => _refresh;
    public ICommand OpenSettingsCommand { get; }
    public ICommand OpenPageCommand => _openPage;
    public ICommand CopyCommand => _copy;
    public ICommand DismissBannerCommand => _dismissBanner;

    public void Start() => Run(_flow.Start());

    private void Run(EngineCommand cmd)
    {
        try
        {
            if (cmd == EngineCommand.Connect)
            {
                StartStream(); // reports its own failures to the stream screen
                Refresh();
                return;
            }
            if (_engine is null)
            {
                if (cmd != EngineCommand.None) _flow.OnError("Kite couldn't start its engine. Reinstall Kite, or check the log.");
                Refresh();
                return;
            }
            switch (cmd)
            {
                case EngineCommand.CheckSignIn: _engine.CheckSignIn(); break;
                case EngineCommand.SignIn: _engine.SignIn(); break;
                case EngineCommand.SignOut: _engine.SignOut(); break;
                case EngineCommand.ListConsoles: _engine.ListConsoles(); break;
            }
        }
        catch (Exception e)
        {
            Program.Log.Error($"engine command {cmd} failed", e);
            _flow.OnError(e.Message);
        }
        Refresh();
    }

    private IReadOnlyList<XboxConsole>? _consolesSource;
    private bool _swallowClipError;

    private void OnEngineEvent(KiteEvent e)
    {
        try
        {
            if (e.Kind == KiteEventKind.Error && _flow.TakeAbandonedError())
            {
                Program.Log.Info($"ignored the error of an abandoned console refresh: {e.Text}");
                return;
            }
            if (e.Kind == KiteEventKind.Error && Stream is null && _swallowClipError && e.Text?.StartsWith("clip:", StringComparison.Ordinal) == true)
            {
                _swallowClipError = false;
                Program.Log.Info($"ignored a clip error after the stream ended: {e.Text}");
                return;
            }
            if (Stream is { } stream && e.Kind is KiteEventKind.Connecting or KiteEventKind.Connected or KiteEventKind.FirstFrame
                    or KiteEventKind.Reconnecting or KiteEventKind.Stats or KiteEventKind.Disconnected or KiteEventKind.ClipSaved or KiteEventKind.Error)
            {
                if (e.Kind == KiteEventKind.Error) Program.Log.Error($"engine error: {e.Text}");
                if (e.Kind is KiteEventKind.Connected or KiteEventKind.FirstFrame) Program.Log.Info($"stream {e.Kind}"); // once per (re)connect
                stream.OnEvent(e);
                return;
            }
            var cmd = EngineCommand.None;
            switch (e.Kind)
            {
                case KiteEventKind.SignInUrl:
                    cmd = _flow.OnSignInUrl(e.Text ?? "");
                    if (_flow.Screen == Screen.Waiting) _ = OpenAsync();
                    break;
                case KiteEventKind.SignedIn: cmd = _flow.OnSignedIn(); break;
                case KiteEventKind.SignedOut: cmd = _flow.OnSignedOut(); break;
                case KiteEventKind.Consoles: cmd = _flow.OnConsoles(e.Text ?? ""); break;
                case KiteEventKind.AudioOutputs: Settings.SetAudioOutputs(e.Text); break;
                case KiteEventKind.Error:
                    Program.Log.Error($"engine error: {e.Text}");
                    cmd = _flow.OnError(e.Text ?? "Something went wrong.");
                    break;
            }
            Run(cmd);
        }
        catch (Exception ex)
        {
            Program.Log.Error("engine event handling failed", ex);
        }
    }

    private async Task OpenAsync()
    {
        var url = _flow.SignInUrl;
        if (url is null) return;
        try
        {
            if (OpenUrl is null || !await OpenUrl(url)) _flow.BrowserOpenFailed();
            else _flow.BrowserOpened();
        }
        catch (Exception ex)
        {
            Program.Log.Error("opening the browser failed", ex);
            _flow.BrowserOpenFailed();
        }
        Refresh();
    }

    private async Task CopyAsync()
    {
        var url = _flow.SignInUrl;
        if (url is null || CopyText is null) return;
        try
        {
            await CopyText(url);
            var gen = ++_copyGen;
            CopyLabel = "Copied!";
            await Task.Delay(2000);
            if (gen == _copyGen) CopyLabel = "Copy link";
        }
        catch (Exception ex)
        {
            Program.Log.Error("copying the link failed", ex);
        }
    }

    private void OpenSettings()
    {
        if (!IsConsoles) return;
        Settings.Opened();
        SettingsOpen = true;
        try { _engine?.ListAudioOutputs(); } // answers with an AudioOutputs event
        catch (Exception e) { Program.Log.Error("listing audio outputs failed", e); }
    }

    public void CloseSettings() => SettingsOpen = false;

    private void Play(XboxConsole console) => Run(_flow.PlayClicked(console));

    private void StartStream()
    {
        if (_flow.StreamTarget is not { } target) return;
        _swallowClipError = false;
        Program.Log.Info($"stream start {target.ServerId}");
        StreamViewModel? stream = null;
        stream = new StreamViewModel(_engine, target, Program.Settings, SaveVolume, (m, e) => Program.Log.Error(m, e))
        {
            Finished = (message, failed) => OnStreamFinished(stream!, message, failed),
            ToggleFullscreen = () => ToggleFullscreen?.Invoke(),
            RaiseToast = Toast.Show,
        };
        Stream = stream;
        stream.Start();
    }

    /// <summary>Failed keeps the stream screen (its "Failed" label) for 3 s first, as 1.x does.</summary>
    private void OnStreamFinished(StreamViewModel stream, string? message, bool failed)
    {
        Program.Log.Info($"stream {(failed ? "failed" : "ended")}: {message}");
        if (!failed)
        {
            LeaveStream(stream, message);
            return;
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            LeaveStream(stream, message);
        };
        timer.Start();
    }

    private void LeaveStream(StreamViewModel stream, string? message)
    {
        if (Stream != stream) return;
        _swallowClipError = stream.ClipPending;
        Stream = null;
        Run(_flow.StreamEnded(message));
    }

    private static void SaveVolume(double volume) => Program.UpdateSettings(s => s with { Volume = volume });

    private void Refresh()
    {
        if (!ReferenceEquals(_consolesSource, _flow.Consoles)) // a refresh in flight keeps the rows (and their entrance) as they are
        {
            _consolesSource = _flow.Consoles;
            Consoles = _consolesSource.Select(c => new ConsoleItemViewModel(c, Play)).ToList();
            HeroConsole = Consoles.FirstOrDefault(c => c.Tone == PowerTone.Success) ?? Consoles.FirstOrDefault();
            OtherConsoles = Consoles.Where(c => c != HeroConsole).ToList();
        }
        if (!IsConsoles) _settingsOpen = false; // e.g. an unsolicited sign-out: don't reopen after the next sign-in
        Raise(string.Empty); // every property
        _signIn.RaiseCanExecuteChanged();
        _tryAgain.RaiseCanExecuteChanged();
        _back.RaiseCanExecuteChanged();
        _refresh.RaiseCanExecuteChanged();
        _openPage.RaiseCanExecuteChanged();
        _copy.RaiseCanExecuteChanged();
    }

    public void Dispose()
    {
        Stream?.SaveVolume();
        _engine?.Dispose();
    }
}
