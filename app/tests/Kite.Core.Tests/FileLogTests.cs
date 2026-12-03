using Kite.Core.Logging;

namespace Kite.Core.Tests;

public sealed class FileLogTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "kite-filelog-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Writes_one_line_per_call()
    {
        var log = new FileLog(_dir);
        log.Info("hello");
        log.Error("bad", new InvalidOperationException("boom"));

        var file = Assert.Single(Directory.GetFiles(_dir, "kite-app.*.log"));
        var lines = File.ReadAllLines(file);
        Assert.Equal(2, lines.Length);
        Assert.EndsWith("INFO hello", lines[0]);
        Assert.Contains("ERROR bad", lines[1]);
        Assert.Contains("boom", lines[1]);
        Assert.True(DateTimeOffset.TryParse(lines[0].Split(' ')[0], out var ts));
        Assert.Equal(TimeSpan.Zero, ts.Offset);
    }

    [Fact]
    public void Multi_line_messages_stay_on_one_line()
    {
        new FileLog(_dir).Error("bad", new Exception("a\r\nb"));
        Assert.Single(File.ReadAllLines(Directory.GetFiles(_dir, "kite-app.*.log")[0]));
    }

    [Fact]
    public void Keeps_seven_newest_files()
    {
        Directory.CreateDirectory(_dir);
        for (var i = 1; i <= 9; i++)
            File.WriteAllText(Path.Combine(_dir, $"kite-app.2020-01-{i:00}.log"), "x");

        new FileLog(_dir).Info("now");

        var names = Directory.GetFiles(_dir, "kite-app.*.log").Select(p => Path.GetFileName(p)!).Order().ToList();
        var expected = Enumerable.Range(4, 6).Select(i => $"kite-app.2020-01-{i:00}.log")
            .Append($"kite-app.{DateTime.UtcNow:yyyy-MM-dd}.log").Order().ToList();
        Assert.Equal(expected, names);
    }

    [Fact]
    public void Redactor_applies_to_whole_line()
    {
        var log = new FileLog(_dir) { Redact = s => s.Replace("secret", "[R]") };
        log.Error("x", new Exception("secret"));
        var text = File.ReadAllText(Directory.GetFiles(_dir, "kite-app.*.log")[0]);
        Assert.Contains("[R]", text);
        Assert.DoesNotContain("secret", text);
    }

    [Fact]
    public void Throwing_redactor_still_writes()
    {
        var log = new FileLog(_dir) { Redact = _ => throw new InvalidOperationException() };
        log.Info("kept");
        Assert.Contains("kept", File.ReadAllText(Directory.GetFiles(_dir, "kite-app.*.log")[0]));
    }

    [Fact]
    public void Invalid_directory_never_throws()
    {
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "afile");
        File.WriteAllText(file, "x");
        var log = new FileLog(Path.Combine(file, "sub"));
        log.Info("hi");
        log.Error("bad", new Exception("e"));
        new FileLog("").Info("hi");
        log.Info(null!);
    }
}
