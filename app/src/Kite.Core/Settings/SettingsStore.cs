using System.Text.Json;

namespace Kite.Core.Settings;

public enum SettingsSource { Own, Imported, Defaults, OwnUnreadable, LegacyUnreadable }

public sealed class SettingsStore(string ownFile, string legacyFile)
{
    /// <summary>Called with the operation ("load", "import", "backup", "save") and the exception for every swallowed IO failure.</summary>
    public Action<string, Exception>? OnIoError { get; set; }

    /// <summary>Called with the backup path once an unreadable own file has been copied aside.</summary>
    public Action<string>? OnBackedUp { get; set; }

    /// <summary>The update channel of settings not read from the own file (new, imported or unreadable), so a build can default to a channel other than <see cref="KiteSettings"/>'s.</summary>
    public string DefaultChannel { get; init; } = "stable";

    KiteSettings Fresh => new() { UpdateChannel = DefaultChannel };

    // Set by a Load that found the own file unreadable: the next save copies it aside first.
    bool _backupPending;

    /// <summary>
    /// Reads the own file. Only when it does not exist, imports the 1.x file once (read-only)
    /// and writes the own file. A corrupt own file yields defaults and is left untouched until the
    /// first save, which copies it to <c>&lt;ownFile&gt;.unreadable</c> before replacing it. An
    /// unreadable 1.x file yields defaults without writing, so the import retries only until the
    /// first save writes the own file.
    /// Never throws.
    /// </summary>
    public (KiteSettings Settings, SettingsSource Source) Load()
    {
        _backupPending = false;
        if (File.Exists(ownFile))
        {
            try
            {
                var own = JsonSerializer.Deserialize(File.ReadAllText(ownFile), SettingsJsonContext.Default.KiteSettings);
                return (SettingsRules.Normalize(own ?? new KiteSettings()), SettingsSource.Own);
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
            {
                OnIoError?.Invoke("load", e);
                _backupPending = true;
                return (Fresh, SettingsSource.OwnUnreadable);
            }
        }

        if (!File.Exists(legacyFile)) return (Fresh, SettingsSource.Defaults);
        KiteSettings? imported;
        try
        {
            if (!LegacyImport.TryFromTauriStore(File.ReadAllText(legacyFile), out imported))
                return (Fresh, SettingsSource.LegacyUnreadable);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            OnIoError?.Invoke("import", e);
            return (Fresh, SettingsSource.LegacyUnreadable);
        }
        imported = SettingsRules.Normalize(imported with { UpdateChannel = DefaultChannel });
        Save(imported); // a failed write only means the import is retried next launch
        return (imported, SettingsSource.Imported);
    }

    /// <summary>
    /// False when the write failed (reported via <see cref="OnIoError"/>); never throws on IO.
    /// After a Load found the own file unreadable, the first save copies it to
    /// <c>&lt;ownFile&gt;.unreadable</c> (replacing an older backup) and does not write if that copy fails.
    /// </summary>
    public bool Save(KiteSettings s)
    {
        if (_backupPending)
        {
            var backup = ownFile + ".unreadable";
            try
            {
                if (File.Exists(ownFile))
                {
                    File.Copy(ownFile, backup, overwrite: true);
                    OnBackedUp?.Invoke(backup);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                OnIoError?.Invoke("backup", e);
                return false;
            }
            _backupPending = false;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(ownFile))!);
            var tmp = ownFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(s, SettingsJsonContext.Default.KiteSettings));
            File.Move(tmp, ownFile, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            OnIoError?.Invoke("save", e);
            return false;
        }
    }
}
