using Kite.Core.Settings;

namespace Kite.Core.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "kite-settings-" + Guid.NewGuid().ToString("N"));
    string Own => Path.Combine(_dir, "own", "settings.json");
    string Legacy => Path.Combine(_dir, "legacy", "settings.json");

    public SettingsStoreTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    void WriteLegacy(string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Legacy)!);
        File.WriteAllText(Legacy, json);
    }

    [Fact]
    public void Clipping_while_hidden_requires_explicit_opt_in_and_round_trips()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Own)!);
        File.WriteAllText(Own, """{"ClipEnabled":true}""");
        var store = new SettingsStore(Own, Legacy);
        var settings = store.Load().Settings;
        Assert.False(settings.ClipWhileHidden);
        store.Save(settings with { ClipWhileHidden = true });
        Assert.True(store.Load().Settings.ClipWhileHidden);
    }

    [Fact]
    public void Load_imports_when_no_own_file()
    {
        WriteLegacy("""{"kite-theme":"carbon","kite-volume":"0.5"}""");
        var s = new SettingsStore(Own, Legacy).Load().Settings;
        Assert.Equal("carbon", s.Theme);
        Assert.Equal(0.5, s.Volume);
        Assert.True(File.Exists(Own));
    }

    [Fact]
    public void Load_does_not_reimport_when_own_file_exists()
    {
        WriteLegacy("""{"kite-theme":"carbon"}""");
        var store = new SettingsStore(Own, Legacy);
        store.Save(new KiteSettings { Theme = "ember" });
        Assert.Equal("ember", store.Load().Settings.Theme);
    }

    [Fact]
    public void Load_defaults_when_neither_exists() =>
        Assert.Equal(new KiteSettings(), new SettingsStore(Own, Legacy).Load().Settings);

    [Fact]
    public void Load_returns_defaults_for_corrupt_own_file_without_overwriting()
    {
        WriteLegacy("""{"kite-theme":"carbon"}""");
        Directory.CreateDirectory(Path.GetDirectoryName(Own)!);
        File.WriteAllText(Own, "{not json");
        Assert.Equal(new KiteSettings(), new SettingsStore(Own, Legacy).Load().Settings);
        Assert.Equal("{not json", File.ReadAllText(Own));
    }

    [Fact]
    public void First_save_after_corrupt_own_file_backs_it_up()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Own)!);
        File.WriteAllText(Own, "{not json");
        var original = File.ReadAllBytes(Own);
        File.WriteAllText(Own + ".unreadable", "older backup");
        var backups = new List<string>();
        var store = new SettingsStore(Own, Legacy) { OnBackedUp = backups.Add };
        Assert.Equal(SettingsSource.OwnUnreadable, store.Load().Source);

        Assert.True(store.Save(new KiteSettings { Theme = "paper" }));
        Assert.Equal(original, File.ReadAllBytes(Own + ".unreadable"));
        Assert.Equal("paper", store.Load().Settings.Theme);
        Assert.Equal([Own + ".unreadable"], backups);

        Assert.True(store.Save(new KiteSettings { Theme = "ember" }));
        Assert.Equal(original, File.ReadAllBytes(Own + ".unreadable"));
        Assert.Single(backups);
    }

    [Fact]
    public void A_new_install_follows_stable() =>
        Assert.Equal("stable", new SettingsStore(Own, Legacy).Load().Settings.UpdateChannel);

    // A 1.x nightly user reaches 2.0 through the nightly feed and must stay on nightly; a stable user on stable.
    [Theory]
    [InlineData("nightly")]
    [InlineData("stable")]
    public void Import_keeps_the_1x_update_channel(string channel)
    {
        WriteLegacy($$"""{"kite-theme":"carbon","kite:update-channel":"{{channel}}"}""");
        var store = new SettingsStore(Own, Legacy);
        Assert.Equal(channel, store.Load().Settings.UpdateChannel);
        Assert.Equal(channel, store.Load().Settings.UpdateChannel); // and it was saved that way
    }

    [Theory]
    [InlineData("nightly")]
    [InlineData("stable")]
    public void Import_at_the_own_path_keeps_the_1x_update_channel(string channel)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Own)!);
        File.WriteAllText(Own, $$"""{"kite-theme":"carbon","kite:update-channel":"{{channel}}"}""");
        var store = new SettingsStore(Own, Own);
        Assert.Equal(channel, store.Load().Settings.UpdateChannel);
        Assert.Equal(channel, store.Load().Settings.UpdateChannel);
    }

    [Fact]
    public void Load_reports_source()
    {
        var store = new SettingsStore(Own, Legacy);
        Assert.Equal(SettingsSource.Defaults, store.Load().Source);
        WriteLegacy("""{"kite-theme":"carbon"}""");
        Assert.Equal(SettingsSource.Imported, store.Load().Source);
        Assert.Equal(SettingsSource.Own, store.Load().Source);
    }

    [Fact]
    public void Corrupt_legacy_file_is_not_persisted_and_import_retries()
    {
        var store = new SettingsStore(Own, Legacy);
        WriteLegacy("""{"kite-theme":"car""");
        var (s, source) = store.Load();
        Assert.Equal(new KiteSettings(), s);
        Assert.Equal(SettingsSource.LegacyUnreadable, source);
        Assert.False(File.Exists(Own));

        WriteLegacy("""{"kite-theme":"carbon"}""");
        var (s2, source2) = store.Load();
        Assert.Equal("carbon", s2.Theme);
        Assert.Equal(SettingsSource.Imported, source2);
        Assert.True(File.Exists(Own));
    }

    [Fact]
    public void Save_replaces_atomically()
    {
        var store = new SettingsStore(Own, Legacy);
        Directory.CreateDirectory(Path.GetDirectoryName(Own)!);
        File.WriteAllText(Own, new string('x', 5000));
        var s = new KiteSettings { Theme = "paper", Volume = 0.1, ControllerMappingJson = "{\"a\":1}" };
        store.Save(s);
        Assert.Equal(s, store.Load().Settings);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(Own)!, "*.tmp"));
        Assert.DoesNotContain("xxxx", File.ReadAllText(Own));
    }

    [Fact]
    public void Legacy_file_is_never_written()
    {
        WriteLegacy("""{"kite-theme":"carbon"}""");
        File.SetLastWriteTimeUtc(Legacy, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var bytes = File.ReadAllBytes(Legacy);
        var mtime = File.GetLastWriteTimeUtc(Legacy);
        var store = new SettingsStore(Own, Legacy);
        store.Save(store.Load().Settings with { Theme = "paper" });
        _ = store.Load();
        Assert.Equal(bytes, File.ReadAllBytes(Legacy));
        Assert.Equal(mtime, File.GetLastWriteTimeUtc(Legacy));
    }

    [Fact]
    public void Load_returns_imported_values_when_own_file_cannot_be_written()
    {
        WriteLegacy("""{"kite-theme":"carbon"}""");
        var blocker = Path.Combine(_dir, "blocker");
        File.WriteAllText(blocker, "x");
        var s = new SettingsStore(Path.Combine(blocker, "settings.json"), Legacy).Load().Settings;
        Assert.Equal("carbon", s.Theme);
    }

    [Fact]
    public void Load_defaults_when_own_file_is_locked()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Own)!);
        File.WriteAllText(Own, "{}");
        using var held = new FileStream(Own, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(new KiteSettings(), new SettingsStore(Own, Legacy).Load().Settings);
    }

    [Fact]
    public void Load_defaults_when_legacy_file_is_locked()
    {
        WriteLegacy("""{"kite-theme":"carbon"}""");
        using var held = new FileStream(Legacy, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(new KiteSettings(), new SettingsStore(Own, Legacy).Load().Settings);
        Assert.False(File.Exists(Own));
    }

    [Fact]
    public void Load_normalizes_own_file()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Own)!);
        File.WriteAllText(Own, """{"Theme":"neon","Volume":5,"ClipSeconds":7}""");
        var s = new SettingsStore(Own, Legacy).Load().Settings;
        Assert.Equal("midnight", s.Theme);
        Assert.Equal(1.0, s.Volume);
        Assert.Equal(30, s.ClipSeconds);
    }

    [Fact]
    public void Io_failures_are_reported()
    {
        var errors = new List<string>();
        var store = new SettingsStore(Own, Legacy) { OnIoError = (op, _) => errors.Add(op) };

        // Load: the own file is held open without sharing.
        Directory.CreateDirectory(Path.GetDirectoryName(Own)!);
        File.WriteAllText(Own, "{}");
        using (new FileStream(Own, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(SettingsSource.OwnUnreadable, store.Load().Source);
        Assert.Single(errors);

        // Save: the target path is a directory, so the move fails.
        File.Delete(Own);
        Directory.CreateDirectory(Own);
        Assert.False(store.Save(new KiteSettings()));
        Assert.Equal(2, errors.Count);
        Directory.Delete(Own);
        Assert.True(store.Save(new KiteSettings()));
    }

    // At general release 2.0 takes over the 1.x identifier, so its own settings path is the 1.x store's path.
    [Fact]
    public void Load_imports_a_1x_store_found_at_the_own_path()
    {
        const string tauri = """{"kite-theme":"carbon","kite-volume":"0.5","kite:minimize-to-tray":"true"}""";
        Directory.CreateDirectory(Path.GetDirectoryName(Own)!);
        File.WriteAllText(Own, tauri);
        var store = new SettingsStore(Own, Own);

        var (s, source) = store.Load();
        Assert.Equal(SettingsSource.Imported, source);
        Assert.Equal("carbon", s.Theme);
        Assert.Equal(0.5, s.Volume);
        Assert.True(s.MinimizeToTray);
        Assert.Equal(tauri, File.ReadAllText(Own + ".kite1")); // the 1.x store is kept beside it

        var (again, againSource) = store.Load();
        Assert.Equal(SettingsSource.Own, againSource);
        Assert.Equal(s, again);
    }

    [Fact]
    public void A_1x_store_at_the_own_path_is_left_alone_when_it_cannot_be_copied_aside()
    {
        const string tauri = """{"kite-theme":"carbon"}""";
        Directory.CreateDirectory(Path.GetDirectoryName(Own)!);
        File.WriteAllText(Own, tauri);
        Directory.CreateDirectory(Own + ".kite1"); // a folder where the copy should go
        var errors = new List<string>();

        var store = new SettingsStore(Own, Own) { OnIoError = (op, _) => errors.Add(op) };
        var (s, source) = store.Load();
        Assert.Equal(SettingsSource.Imported, source);
        Assert.Equal("carbon", s.Theme);
        Assert.Equal(tauri, File.ReadAllText(Own));
        Assert.Equal(["backup"], errors);

        // The first save still keeps the 1.x store, through the corrupt-file backup.
        Assert.True(store.Save(s));
        Assert.Equal(tauri, File.ReadAllText(Own + ".unreadable"));
        Assert.Equal("carbon", store.Load().Settings.Theme);
    }

    [Fact]
    public void Own_file_missing_a_key_keeps_that_key_default()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Own)!);
        File.WriteAllText(Own, """{"Theme":"carbon"}""");
        Assert.Equal(new KiteSettings().Volume, new SettingsStore(Own, Legacy).Load().Settings.Volume);
    }
}
