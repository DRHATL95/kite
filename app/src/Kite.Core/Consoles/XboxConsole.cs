namespace Kite.Core.Consoles;

public sealed record XboxConsole(
    string ServerId,
    string DeviceName,
    string ConsoleType,
    string PowerState,
    bool IsDevKit,
    string PlayPath);
