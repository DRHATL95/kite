using System.Windows.Input;
using Kite.App.Mvvm;
using Kite.Core.Consoles;

namespace Kite.App.ViewModels;

public sealed class ConsoleItemViewModel(XboxConsole console, Action<XboxConsole> play)
{
    public string DeviceName => console.DeviceName;
    public bool IsDevKit => console.IsDevKit;
    public string TypeLabel => ConsolePresentation.TypeLabel(console.ConsoleType);
    public ConsoleModel Model => ConsolePresentation.Model(console.ConsoleType);
    /// <summary>1.x dims the art of a console that can't be reached.</summary>
    public double ArtOpacity => ConsolePresentation.IsConnectable(console.PowerState) ? 1 : 0.55;
    public PowerTone Tone => ConsolePresentation.Tone(console.PowerState);
    public bool IsOff => Tone == PowerTone.Danger;
    /// <summary>A console that can't be reached dims to 60%.</summary>
    public double RowOpacity => IsOff ? 0.6 : 1;
    public string StateLabel => PowerBadge;
    public string PowerBadge => ConsolePresentation.PowerBadge(console.PowerState);
    public string StatusLine => ConsolePresentation.StatusLine(console.PowerState);
    public ICommand Play { get; } = new RelayCommand(() => play(console), () => ConsolePresentation.IsConnectable(console.PowerState));
}
