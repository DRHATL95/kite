using System.Globalization;
using System.Windows.Input;
using Avalonia;
using Avalonia.Media;
using Kite.App.Mvvm;
using Kite.Core.Consoles;
using Kite.Core.Settings;
using Kite.Core.Stream;
using Kite.Engine;

namespace Kite.App.ViewModels;

/// <summary>
/// One stream, from Play to its end: routes engine events to <see cref="StreamSession"/> and sends the
/// session's commands to the engine. Every engine call is guarded (logged, never thrown).
/// </summary>
public sealed class StreamViewModel : ObservableObject
{
    private const int FallbackVolume = 80;

    private readonly IStreamEngine? _engine;
    private readonly XboxConsole _console;
    private readonly KiteSettings _settings;
    private readonly Action<double> _saveVolume;
    private readonly Action<string, Exception?> _logError;
    private readonly StreamSession _session;
    private readonly RelayCommand _clip, _toggleVideo;
    private bool _finished, _connected, _clipPending, _hudOpen, _immersive, _fullscreen, _controlsVisible = true;
    private int _volumePct, _lastNonZero;
    private double _savedVolume;

    /// <param name="saveVolume">Persists the volume (0–1); called on slider release, mute and at the end.</param>
    /// <param name="logError">Where failures go (the app log in the app).</param>
    public StreamViewModel(IStreamEngine? engine, XboxConsole console, KiteSettings settings, Action<double> saveVolume,
        Action<string, Exception?> logError)
    {
        _engine = engine;
        _console = console;
        _settings = settings;
        _saveVolume = saveVolume;
        _logError = logError;
        _session = new StreamSession(console, settings.AudioOnly);
        _savedVolume = settings.Volume;
        _volumePct = (int)Math.Round(Math.Clamp(settings.Volume, 0, 1) * 100);
        _lastNonZero = _volumePct > 0 ? _volumePct : FallbackVolume;
        _clip = new(Clip, () => ShowClip && !_clipPending);
        DisconnectCommand = new RelayCommand(() => End(_session.DisconnectClicked()));
        CancelCommand = new RelayCommand(() => End(_session.CancelClicked()));
        _toggleVideo = new(ToggleVideo, () => _session.CanToggleVideo);
        ToggleVideoCommand = _toggleVideo;
        MuteCommand = new RelayCommand(Mute);
        ImmersiveCommand = new RelayCommand(() => IsImmersive = !IsImmersive);
        FullscreenCommand = new RelayCommand(() => ToggleFullscreen?.Invoke());
        HudCommand = new RelayCommand(ToggleHud);
    }

    /// <summary>Called once, when the session reaches Ended (failed: false) or Failed (failed: true).</summary>
    public Action<string?, bool>? Finished { get; init; }

    /// <summary>Raises a toast: text, the saved file's path (offers Reveal), and whether it is an error.</summary>
    public Action<string, string?, bool>? RaiseToast { get; init; }

    public Action? ToggleFullscreen { get; init; }

    public static string ClipDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Kite Clips");

    // Splash
    public bool ShowSplash => _session.ShowSplash;
    public string Title => _session.Title;
    public string Subtitle => _session.Subtitle;
    public ConsoleModel Model => ConsolePresentation.Model(_console.ConsoleType);
    public string SessionStepName => "session";
    public string HandshakeStepName => "handshake";
    public string VideoStepName => "video";
    public StepState SessionStep => _session.SessionStep;
    public StepState HandshakeStep => _session.HandshakeStep;
    public StepState VideoStep => _session.VideoStep;

    // Status strip
    public string StatusLabel => StreamText.StatusLabel(_session.Phase);
    public IBrush DotBrush => _session.Phase switch
    {
        StreamPhase.Streaming => Token("Accent"),
        StreamPhase.Connecting or StreamPhase.Reconnecting => Token("Warn"),
        StreamPhase.Failed => Token("Bad"),
        _ => Token("TextDim"),
    };
    public bool ShowAttempt => _session.Phase == StreamPhase.Reconnecting;
    public string AttemptText => StreamText.AttemptText(_session.Attempt);
    public bool HasStats => _session.Stats is not null;
    public bool ShowVideoStats => _session.ShowVideoStats;
    public string FpsText => StreamText.FormatFps(_session.Stats?.Fps);
    public string LossText => StreamText.FormatLoss(_session.Stats?.LossPct);
    public IBrush LossBrush => StreamText.LossTone(_session.Stats?.LossPct ?? 0) switch
    {
        PowerTone.Success => Token("Accent"),
        PowerTone.Warn => Token("Warn"),
        _ => Token("Bad"),
    };
    public string RttText => StreamText.FormatRtt(_session.Stats?.RttMs);

    // The live theme's brush ("success" is Accent, as in 1.x). Read on each get; the theme can't change mid-stream.
    private static IBrush Token(string key) =>
        Application.Current?.TryGetResource(key, null, out var v) == true && v is IBrush brush ? brush : Brushes.Gray;

    // Audio-only panel
    public bool ShowAudioPanel => (_session.AudioOnly || _session.VideoHidden) && !_session.ShowSplash;
    public string ConsoleName => string.IsNullOrWhiteSpace(_console.DeviceName) ? "Xbox" : _console.DeviceName;

    // Controls
    public int VolumePct
    {
        get => _volumePct;
        set
        {
            value = Math.Clamp(value, 0, 100);
            if (!SetField(ref _volumePct, value)) return;
            if (value > 0) _lastNonZero = value;
            // libkite refuses it until the stream is connected; Connected applies the current level.
            if (_connected) Call("set volume", e => e.SetVolume(value / 100f));
            Raise(nameof(VolumeText));
            Raise(nameof(MuteTip));
            Raise(nameof(MuteIcon));
        }
    }
    public string VolumeText => $"{_volumePct}%";
    public string MuteTip => _volumePct == 0 ? "Unmute" : "Mute";
    public string MuteIcon => VolumeIcon(_volumePct);
    /// <summary>1.x's rule: off at 0, low under 50, high otherwise.</summary>
    public static string VolumeIcon(int pct) => pct == 0 ? "speaker-x-duotone" : pct < 50 ? "speaker-low-duotone" : "speaker-high-duotone";
    public string HideVideoIcon => _session.VideoHidden ? "eye-duotone" : "eye-slash-duotone";
    public string FullscreenIcon => _fullscreen ? "corners-in-duotone" : "corners-out-duotone";
    public bool ShowHideVideo => !_session.AudioOnly;
    public bool VideoHidden => _session.VideoHidden;
    public string HideVideoLabel => _session.VideoHidden ? "Show Video" : "Hide Video";
    private bool KeepClipping => _settings.ClipEnabled && _settings.ClipWhileHidden && !_session.AudioOnly;
    public string AudioPanelLabel => _session.AudioOnly ? "AUDIO ONLY"
        : KeepClipping ? "VIDEO HIDDEN · CLIPPING ON" : "VIDEO HIDDEN";
    public string HideVideoTip => _session.VideoHidden ? "Show video"
        : KeepClipping ? "Hide video and keep buffering clips"
        : _settings.ClipEnabled ? "Hide video and clear the clip buffer. Audio keeps playing."
        : "Hide video to save CPU and GPU. Audio keeps playing.";
    public bool IsImmersive
    {
        get => _immersive;
        set
        {
            if (!SetField(ref _immersive, value)) return;
            Raise(nameof(ImmersiveLabel));
            Raise(nameof(ImmersiveTip));
            Raise(nameof(ShowStatusStrip));
            Raise(nameof(AutoHide));
        }
    }
    public string ImmersiveLabel => _immersive ? "Exit Immersive" : "Immersive";
    public string ImmersiveTip => _immersive
        ? "Exit immersive mode (Esc) — bring back the app controls"
        : "Immersive mode — hide the app controls for a distraction-free view (Esc to exit)";
    public bool ShowStatusStrip => !_immersive;
    public bool ShowImmersive => !_session.AudioOnly && !_session.VideoHidden;
    /// <summary>The video control is collapsed (its frame loop stopped) when no video is shown.</summary>
    public bool ShowVideo => !_session.AudioOnly && !_session.VideoHidden;

    /// <summary>Set by the window after it changes its state.</summary>
    public bool IsFullscreen
    {
        get => _fullscreen;
        set
        {
            if (!SetField(ref _fullscreen, value)) return;
            Raise(nameof(FullscreenLabel));
            Raise(nameof(FullscreenIcon));
            Raise(nameof(FullscreenTip));
        }
    }
    public string FullscreenLabel => _fullscreen ? "Exit FS" : "Fullscreen";
    public string FullscreenTip => _fullscreen ? "Exit fullscreen (F11)" : "Fullscreen (F11) — make the window fill your whole screen";
    public bool ShowClip => _settings.ClipEnabled && _session.Phase == StreamPhase.Streaming && !_session.AudioOnly && (!_session.VideoHidden || KeepClipping);

    /// <summary>The bar hides after the pointer rests while Streaming or immersive.</summary>
    public bool AutoHide => _session.Phase == StreamPhase.Streaming || _immersive;
    public bool ControlsVisible
    {
        get => _controlsVisible;
        set { if (SetField(ref _controlsVisible, value)) Raise(nameof(ControlsOpacity)); }
    }
    public double ControlsOpacity => _controlsVisible ? 1 : 0;

    // HUD
    public bool ShowHudPill => _settings.ShowDiagnosticsHud;
    public bool HudOpen => _settings.ShowDiagnosticsHud && _hudOpen;
    public string HudFps => Stat(s => s.Fps.ToString(CultureInfo.InvariantCulture));
    public string HudResolution => Stat(s => s.Width == 0 ? "—" : $"{s.Width}×{s.Height}");
    public string HudDecoded => Stat(s => s.FramesDecoded.ToString(CultureInfo.InvariantCulture));
    public string HudFreezes => Stat(s => s.FreezeCount.ToString(CultureInfo.InvariantCulture));
    public string HudBitrate => Stat(s => s.BitrateKbps.ToString(CultureInfo.InvariantCulture));
    public string HudLoss => Stat(s => s.LossPct.ToString("0.0", CultureInfo.InvariantCulture));
    public string HudJitter => Stat(s => s.JitterMs.ToString("0.0", CultureInfo.InvariantCulture));
    public string HudRtt => Stat(s => s.RttMs.ToString(CultureInfo.InvariantCulture));
    public string HudNack => Stat(s => s.Nacks.ToString(CultureInfo.InvariantCulture));
    public string HudPli => Stat(s => s.Plis.ToString(CultureInfo.InvariantCulture));

    public ICommand DisconnectCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand ToggleVideoCommand { get; }

    /// <summary>True while a Hide/Show Video click would be accepted.</summary>
    public bool CanToggleVideo => _session.CanToggleVideo;

    /// <summary>A clip save is awaiting its ClipSaved or Error.</summary>
    public bool ClipPending => _clipPending;
    public ICommand MuteCommand { get; }
    public ICommand ImmersiveCommand { get; }
    public ICommand FullscreenCommand { get; }
    public ICommand ClipCommand => _clip;
    public ICommand HudCommand { get; }

    /// <summary>Play: the controller mapping, then Connect with the options from settings.</summary>
    public void Start()
    {
        Call("set controller mapping", e => e.SetControllerMapping(_settings.ControllerMappingJson));
        if (Call("connect", e => e.Connect(_console.ServerId, Options(_settings))) is { } error) _session.OnError(error);
        Changed();
    }

    public void OnEvent(KiteEvent e)
    {
        switch (e.Kind)
        {
            case KiteEventKind.Connecting:
                _connected = false;
                _session.OnConnecting();
                break;
            case KiteEventKind.Connected:
                _connected = true;
                _session.OnConnected();
                Call("set volume", x => x.SetVolume(_volumePct / 100f)); // a change made during the splash
                break;
            case KiteEventKind.FirstFrame: _session.OnFirstFrame(); break;
            case KiteEventKind.Reconnecting:
                _connected = false;
                _session.OnReconnecting((int)e.Attempt);
                break;
            case KiteEventKind.Stats when e.Stats is { } s:
                _session.OnStats(new StreamStats(s.BitrateKbps, s.Fps, s.FreezeCount, s.FramesDecoded,
                    s.LossPct, s.JitterMs, s.RttMs, s.Nacks, s.Plis, s.Width, s.Height));
                break;
            case KiteEventKind.Disconnected: _session.OnDisconnected((EndReason)e.EndReason, e.Text); break;
            case KiteEventKind.ClipSaved when _clipPending:
                _clipPending = false;
                Toast("Clip saved", e.Text, false);
                break;
            case KiteEventKind.Error when _clipPending: // the engine's Error carries no origin: a pending clip owns it
                _clipPending = false;
                Toast($"Clip failed: {ClipText(e.Text)}", null, true);
                break;
            case KiteEventKind.Error:
                var wasFailed = _session.Phase == StreamPhase.Failed;
                _session.OnError(e.Text ?? "");
                // The stream may still be alive underneath: end it. Its HostClosed lands on a finished session.
                if (!wasFailed && _session.Phase == StreamPhase.Failed) Call("disconnect after error", x => x.Disconnect(), expectNotConnected: true);
                break;
            default: return;
        }
        Changed();
    }

    /// <summary>Forwards a key to the console; true when the engine mapped it.</summary>
    public bool Key(string physicalKey, bool down)
    {
        if (_finished || _engine is null || KeyMap.ToW3c(physicalKey) is not { } code) return false;
        try { return _engine.Key(code, down); }
        catch (Exception ex)
        {
            _logError($"key {code} failed", ex);
            return false;
        }
    }

    public void ReleaseKeys() => Call("release keys", e => e.ReleaseKeys());

    public void ToggleHud()
    {
        _hudOpen = !_hudOpen;
        Raise(nameof(HudOpen));
    }

    /// <summary>Persists the volume if it changed since the last save.</summary>
    public void SaveVolume()
    {
        var v = _volumePct / 100.0;
        if (Math.Abs(v - _savedVolume) < 0.001) return;
        try
        {
            _saveVolume(v);
            _savedVolume = v;
        }
        catch (Exception ex) { _logError("saving the volume failed", ex); }
    }

    private static StreamOptions Options(KiteSettings s) => new(
        (uint)(s.StreamQuality switch { "high" => KiteQuality.High, "medium" => KiteQuality.Medium, "low" => KiteQuality.Low, _ => KiteQuality.Auto }),
        s.AudioOnly,
        (float)Math.Clamp(s.Volume, 0, 1),
        s.ClipEnabled && !s.AudioOnly ? (uint)Math.Clamp(s.ClipSeconds, 0, 60) : 0,
        s.AudioDevice);

    private void End(StreamCommand cmd)
    {
        if (cmd == StreamCommand.Disconnect) Call("disconnect", e => e.Disconnect(), expectNotConnected: true);
        Changed();
    }

    private void ToggleVideo()
    {
        if (_session.ToggleVideo() != StreamCommand.SetVideo) return;
        if (Call("set video", e => e.SetVideoEnabled(!_session.VideoHidden, _session.VideoHidden && KeepClipping)) is not null) _session.ToggleVideo(); // refused: flip back
        if (_session.VideoHidden) IsImmersive = false; // its button is gone with the video
        Changed();
    }

    private void Mute()
    {
        VolumePct = _volumePct > 0 ? 0 : _lastNonZero;
        SaveVolume();
    }

    private void Clip()
    {
        if (!ShowClip || _clipPending) return;
        _clipPending = true;
        if (Call("save clip", e => e.SaveClip(ClipDir)) is { } error)
        {
            _clipPending = false;
            Toast($"Clip failed: {ClipText(error)}", null, true);
        }
        _clip.RaiseCanExecuteChanged();
    }

    private void Toast(string text, string? path, bool bad)
    {
        RaiseToast?.Invoke(text, path, bad);
        _clip.RaiseCanExecuteChanged();
    }

    /// <summary>Runs an engine call; returns null on success, else the failure (already logged).</summary>
    private string? Call(string what, Action<IStreamEngine> call, bool expectNotConnected = false)
    {
        if (_engine is null)
        {
            _logError($"{what}: no engine", null);
            return "Kite couldn't start its engine.";
        }
        try
        {
            call(_engine);
            return null;
        }
        catch (KiteException ex) when (expectNotConnected && ex.Status == KiteStatus.NotConnected)
        {
            return null; // nothing to end: the connect never took
        }
        catch (Exception ex)
        {
            _logError($"{what} failed", ex);
            return ex.Message;
        }
    }

    /// <summary>libkite prefixes clip errors with "clip: "; the toast already says "Clip failed".</summary>
    private static string? ClipText(string? text) => text is not null && text.StartsWith("clip: ", StringComparison.Ordinal) ? text[6..] : text;

    /// <summary>Refreshes every binding and, once, reports the end.</summary>
    private void Changed()
    {
        if (!_finished && _session.Phase is StreamPhase.Ended or StreamPhase.Failed)
        {
            _finished = true;
            ReleaseKeys();
            SaveVolume();
            Finished?.Invoke(_session.EndMessage, _session.Phase == StreamPhase.Failed);
        }
        Raise(string.Empty);
        _clip.RaiseCanExecuteChanged();
        _toggleVideo.RaiseCanExecuteChanged();
    }

    private string Stat(Func<StreamStats, string> f) => _session.Stats is { } s ? f(s) : "—";
}
