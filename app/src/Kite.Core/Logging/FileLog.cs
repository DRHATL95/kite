namespace Kite.Core.Logging;

/// <summary>Daily app log: <c>kite-app.yyyy-MM-dd.log</c>, one line per call, newest 7 files kept.</summary>
public sealed class FileLog(string dir)
{
    const int Keep = 7;
    readonly object _gate = new();

    public void Info(string msg) => Write("INFO", msg);

    public void Error(string msg, Exception? e = null) => Write("ERROR", e is null ? msg : $"{msg}: {e}");

    void Write(string level, string msg)
    {
        var now = DateTime.UtcNow;
        var line = $"{now:O} {level} {msg.ReplaceLineEndings(" | ")}{Environment.NewLine}";
        // Logging must never take the app down.
        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, $"kite-app.{now:yyyy-MM-dd}.log");
                var isNew = !File.Exists(path);
                File.AppendAllText(path, line);
                if (isNew) Prune();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // Date-stamped names sort chronologically, so the newest 7 are the last 7 by name.
    void Prune()
    {
        foreach (var old in Directory.GetFiles(dir, "kite-app.*.log").Order(StringComparer.Ordinal).SkipLast(Keep))
            File.Delete(old);
    }
}
