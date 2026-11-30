using System.Windows.Input;
using Kite.App.Mvvm;
using Kite.Core.Consoles;

namespace Kite.App.ViewModels;

public sealed class ConsoleItemViewModel(XboxConsole console, Action<string> play)
{
    public string DeviceName => console.DeviceName;
    public bool IsDevKit => console.IsDevKit;
    public string TypeLabel => ConsolePresentation.TypeLabel(console.ConsoleType);
    public string PowerBadge => ConsolePresentation.PowerBadge(console.PowerState);
    public string StatusLine => ConsolePresentation.StatusLine(console.PowerState);
    public ICommand Play { get; } = new RelayCommand(() => play(console.ServerId), () => ConsolePresentation.IsConnectable(console.PowerState));
}
