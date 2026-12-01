using System.Windows.Input;
using Kite.App.Mvvm;
using Kite.Core.Controller;

namespace Kite.App.ViewModels;

/// <summary>One ComboBox entry: a source, or a group header (1.x's optgroup label), which is never a choice.</summary>
public sealed record RemapOption(string Key, string Label, bool IsHeader)
{
    public bool IsChoice => !IsHeader;

    /// <summary>1.x's grouped source list, flattened: each group's header, then its sources.</summary>
    public static IReadOnlyList<RemapOption> All { get; } =
    [
        .. RemapCatalog.SourceOptionGroups.SelectMany(g => (IEnumerable<RemapOption>)
        [
            new("", g.Label, true),
            .. g.Sources.Select(s => new RemapOption(RemapCatalog.SourceToOptionKey(s), RemapCatalog.DescribeSource(s), false)),
        ]),
    ];
}

public sealed record RemapGroupViewModel(string Name, IReadOnlyList<RemapRowViewModel> Rows)
{
    /// <summary>1.x uppercases the group heading in CSS.</summary>
    public string Heading => Name.ToUpperInvariant();
}

/// <summary>One output's row: its label, the source it reads, and a reset when that source is overridden.</summary>
public sealed class RemapRowViewModel : ObservableObject
{
    private readonly RemapOutput _output;
    private readonly SettingsViewModel _owner;

    public RemapRowViewModel(RemapOutput output, SettingsViewModel owner)
    {
        _output = output;
        _owner = owner;
        ResetCommand = new RelayCommand(() => _owner.Remap(m => m.Reset(_output.Id)));
    }

    public string Id => _output.Id;
    public string Label => _output.Label;
    public IReadOnlyList<RemapOption> Options => RemapOption.All;

    public RemapOption? Selected
    {
        get
        {
            var key = RemapCatalog.SourceToOptionKey(_owner.Mapping.SourceFor(_output.Id));
            return Options.FirstOrDefault(o => o.IsChoice && o.Key == key);
        }
        set
        {
            if (value is { IsChoice: true }) _owner.Remap(m => m.With(_output.Id, RemapCatalog.OptionKeyToSource(value.Key)));
            else Raise(); // a header or a cleared selection: show the current source again
        }
    }

    public bool IsOverridden => _owner.Mapping.IsOverridden(_output.Id);
    public ICommand ResetCommand { get; }

    public void Refresh() => Raise(string.Empty);
}
