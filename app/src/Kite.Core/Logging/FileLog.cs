namespace Kite.Core.Logging;

/// <summary>Daily app log: <c>kite-app.yyyy-MM-dd.log</c>, one line per call, newest 7 files kept.</summary>
public sealed class FileLog(string dir)
{
    const int Keep = 7;
    readonly object _gate = new();

    /// <summary>Applied to each whole formatted line; if it throws the line is written as-is.</summary>
    public Func<string, string>? Redact { get; set; }

    public void Info(string msg) => Write("INFO", msg);

    public void Error(string msg, Exception? e = null) => Write("ERROR", e is null ? msg : $"{msg}: {e}");

    void Write(string level, string msg)
    {
        var now = DateTime.UtcNow;
        // Logging must never take the app down, so formatting is inside the try too.
        try
        {
            var line = $"{now:O} {level} {(msg ?? "").ReplaceLineEndings(" | ")}";
            try { if (Redact is { } r) line = r(line); }
            catch (Exception) { }
            line += Environment.NewLine;
            lock (_gate)
            {
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, $"kite-app.{now:yyyy-MM-dd}.log");
                var isNew = !File.Exists(path);
                File.AppendAllText(path, line);
                if (isNew) Prune();
            }
        }
        catch (Exception) { }
    }

    // Date-stamped names sort chronologically, so the newest 7 are the last 7 by name.
    void Prune()
    {
        foreach (var old in Directory.GetFiles(dir, "kite-app.*.log").Order(StringComparer.Ordinal).SkipLast(Keep))
            File.Delete(old);
    }
}
