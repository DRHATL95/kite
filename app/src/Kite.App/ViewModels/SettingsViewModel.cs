using System.Reflection;
using System.Text.Json;
using System.Windows.Input;
using Kite.App.Mvvm;
using Kite.Core.Controller;
using Kite.Core.Settings;

namespace Kite.App.ViewModels;

/// <summary>A pickable chip (nav item, quality, clip length...): on when its value is the current one.</summary>
public sealed class ChipViewModel : ObservableObject
{
    private readonly Func<bool> _isOn;
    private readonly RelayCommand _pick;

    public ChipViewModel(string label, Func<bool> isOn, Action pick, Func<bool>? enabled = null)
    {
        Label = label;
        _isOn = isOn;
        _pick = new(pick, enabled);
    }

    public string Label { get; }
    public bool IsOn => _isOn();
    public ICommand Command => _pick;

    public void Refresh()
    {
        Raise(nameof(IsOn));
        _pick.RaiseCanExecuteChanged();
    }
}

/// <summary>
/// 1.x's settings screens. Reads the live settings through <c>current</c> and saves every change
/// through <c>update</c> (the app's one save path), so it holds no copy of its own.
/// </summary>
public sealed class SettingsViewModel : ObservableObject
{
    public const string SystemDefault = "System default";

    private static readonly string[] QualityIds = ["auto", "high", "medium", "low"];
    private static readonly int[] ClipLengths = [15, 30, 60];

    private readonly Func<KiteSettings> _current;
    private readonly Action<Func<KiteSettings, KiteSettings>> _update;
    private readonly Action _signOut;
    private readonly RelayCommand _signOutCommand, _resetAll;
    private string _active = SettingsNav.Default;
    private bool _signingOut;
    private IReadOnlyList<string> _outputs = [];

    /// <param name="hasEngine">False without libkite: there are no devices to list, so the Audio output row is hidden.</param>
    public SettingsViewModel(Func<KiteSettings> current, Action<Func<KiteSettings, KiteSettings>> update,
        bool hasEngine, Action signOut, Action close, UpdateViewModel updates)
    {
        Update = updates;
        _current = current;
        _update = update;
        _signOut = signOut;
        ShowAudioOutput = hasEngine;
        CloseCommand = new RelayCommand(close);
        _signOutCommand = new(() =>
        {
            _signingOut = true;
            Raise(nameof(SignOutLabel));
            _signOutCommand!.RaiseCanExecuteChanged();
            _signOut();
            close();
        }, () => !_signingOut);
        _resetAll = new(() => Save(s => s with { ControllerMappingJson = null }), () => Mapping.ToJson() is not null);
        OpenLogsCommand = new RelayCommand(() => OpenLogDir?.Invoke());

        Nav = [.. SettingsNav.Categories.Select(c => new ChipViewModel(c.Label, () => _active == c.Id, () => Show(c.Id)))];
        QualityChips = [.. QualityIds.Select((id, i) => new ChipViewModel(StreamQualities.Labels[i],
            () => S.StreamQuality == id, () => Save(s => s with { StreamQuality = id }), () => !S.AudioOnly))];
        ClipLengthChips = [.. ClipLengths.Select(n => new ChipViewModel($"{n}s",
            () => S.ClipSeconds == n, () => Save(s => s with { ClipSeconds = n })))];
        RemapGroups = [.. RemapCatalog.Groups.Select(g => new RemapGroupViewModel(g,
            [.. RemapCatalog.Outputs.Where(o => o.Group == g).Select(o => new RemapRowViewModel(o, this))]))];
        Version = typeof(SettingsViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            is { } v ? $"Version {v}" : "Version unavailable";
        SetAudioOutputs(null);
    }

    private KiteSettings S => _current();

    /// <summary>The shared update state: General's "Check for updates" row binds to it.</summary>
    public UpdateViewModel Update { get; }

    /// <summary>Set by the app: opens the log folder.</summary>
    public Action? OpenLogDir { get; set; }

    public IReadOnlyList<ChipViewModel> Nav { get; }
    public bool IsGeneral => _active == "general";
    public bool IsStream => _active == "stream";
    public bool IsController => _active == "controller";
    public bool IsAbout => _active == "about";
    public bool IsDiagnostics => _active == "diagnostics";
    /// <summary>1.x's 640 px reading width; the remap grid takes the full pane.</summary>
    public double ContentMaxWidth => IsController ? double.PositiveInfinity : 640;

    // General
    public bool MinimizeToTray { get => S.MinimizeToTray; set => Save(s => s with { MinimizeToTray = value }); }
    public bool NightlyBuilds
    {
        get => S.UpdateChannel == "nightly";
        set
        {
            var channel = value ? "nightly" : "stable";
            Save(s => s with { UpdateChannel = channel });
            _ = Update.SwitchChannel(channel);
        }
    }

    // Stream
    public IReadOnlyList<ChipViewModel> QualityChips { get; }
    public bool AudioOnly { get => S.AudioOnly; set => Save(s => s with { AudioOnly = value }); }
    public bool ShowAudioOutput { get; }
    /// <summary>Rebuilt only by <see cref="SetAudioOutputs"/>, so a save never swaps the list under the ComboBox.</summary>
    public IReadOnlyList<string> AudioOutputs => _outputs;
    public string AudioOutput
    {
        get => S.AudioDevice is { Length: > 0 } d ? d : SystemDefault;
        // null when the ComboBox's list is swapped under it: not a choice.
        set { if (value is not null) Save(s => s with { AudioDevice = value == SystemDefault ? "" : value }); }
    }
    public bool ClipEnabled { get => S.ClipEnabled; set => Save(s => s with { ClipEnabled = value }); }
    public bool CanToggleClip => !S.AudioOnly;
    public bool ShowClipOptions => S.ClipEnabled;
    public IReadOnlyList<ChipViewModel> ClipLengthChips { get; }

    // Controller
    public RemapMapping Mapping => RemapMapping.Parse(S.ControllerMappingJson);
    public IReadOnlyList<RemapGroupViewModel> RemapGroups { get; }
    public ICommand ResetAllCommand => _resetAll;

    // About
    public string Version { get; }
    public string SignOutLabel => _signingOut ? "Signing out…" : "Sign out";
    public ICommand SignOutCommand => _signOutCommand;

    // Diagnostics
    public bool ShowDiagnosticsHud { get => S.ShowDiagnosticsHud; set => Save(s => s with { ShowDiagnosticsHud = value }); }
    public bool LogVerbose { get => S.LogVerbose; set => Save(s => s with { LogVerbose = value }); }
    public ICommand OpenLogsCommand { get; }

    public ICommand CloseCommand { get; }

    /// <summary>Called each time Settings opens: a finished sign-out's label doesn't linger.</summary>
    public void Opened()
    {
        _signingOut = false;
        Refresh();
    }

    /// <summary>
    /// The engine's AudioOutputs event text: a JSON array of device names (null or bad JSON lists none).
    /// A saved device that isn't listed (unplugged) stays as an option, so the choice still shows.
    /// </summary>
    public void SetAudioOutputs(string? json)
    {
        var names = new List<string> { SystemDefault };
        if (json is not null)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    foreach (var e in doc.RootElement.EnumerateArray())
                        if (e.ValueKind == JsonValueKind.String && e.GetString() is { Length: > 0 } n && !names.Contains(n)) names.Add(n);
            }
            catch (JsonException) { }
        }
        if (S.AudioDevice is { Length: > 0 } saved && !names.Contains(saved)) names.Add(saved);
        _outputs = names;
        Raise(nameof(AudioOutputs));
        Raise(nameof(AudioOutput));
    }

    internal void Remap(Func<RemapMapping, RemapMapping> change) =>
        Save(s => s with { ControllerMappingJson = change(RemapMapping.Parse(s.ControllerMappingJson)).ToJson() });

    private void Show(string id)
    {
        _active = id;
        Refresh();
    }

    private void Save(Func<KiteSettings, KiteSettings> change)
    {
        _update(change);
        Refresh();
    }

    private void Refresh()
    {
        Raise(string.Empty);
        foreach (var c in Nav.Concat(QualityChips).Concat(ClipLengthChips)) c.Refresh();
        foreach (var r in RemapGroups.SelectMany(g => g.Rows)) r.Refresh();
        _signOutCommand.RaiseCanExecuteChanged();
        _resetAll.RaiseCanExecuteChanged();
    }
}
