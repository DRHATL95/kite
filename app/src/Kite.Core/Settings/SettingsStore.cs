using System.Text.Json;

namespace Kite.Core.Settings;

public enum SettingsSource { Own, Imported, Defaults, OwnUnreadable, LegacyUnreadable }

public sealed class SettingsStore(string ownFile, string legacyFile)
{
    /// <summary>
    /// Reads the own file. Only when it does not exist, imports the 1.x file once (read-only)
    /// and writes the own file. A corrupt own file yields defaults and is left untouched; an
    /// unreadable 1.x file yields defaults without writing, so the next launch retries.
    /// Never throws.
    /// </summary>
    /// <summary>Called with the operation ("load", "import", "save") and the exception for every swallowed IO failure.</summary>
    public Action<string, Exception>? OnIoError { get; set; }

    public (KiteSettings Settings, SettingsSource Source) Load()
    {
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
                return (new KiteSettings(), SettingsSource.OwnUnreadable);
            }
        }

        if (!File.Exists(legacyFile)) return (new KiteSettings(), SettingsSource.Defaults);
        KiteSettings? imported;
        try
        {
            if (!LegacyImport.TryFromTauriStore(File.ReadAllText(legacyFile), out imported))
                return (new KiteSettings(), SettingsSource.LegacyUnreadable);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            OnIoError?.Invoke("import", e);
            return (new KiteSettings(), SettingsSource.LegacyUnreadable);
        }
        imported = SettingsRules.Normalize(imported);
        Save(imported); // a failed write only means the import is retried next launch
        return (imported, SettingsSource.Imported);
    }

    /// <summary>False when the write failed (reported via <see cref="OnIoError"/>); never throws on IO.</summary>
    public bool Save(KiteSettings s)
    {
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
