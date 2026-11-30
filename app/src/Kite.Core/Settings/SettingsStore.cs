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
    public (KiteSettings Settings, SettingsSource Source) Load()
    {
        if (File.Exists(ownFile))
        {
            try
            {
                return (JsonSerializer.Deserialize(File.ReadAllText(ownFile), SettingsJsonContext.Default.KiteSettings)
                    ?? new KiteSettings(), SettingsSource.Own);
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
            {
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
            return (new KiteSettings(), SettingsSource.LegacyUnreadable);
        }
        // A failed write only means the import is retried next launch.
        try { Save(imported); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return (imported, SettingsSource.Imported);
    }

    public void Save(KiteSettings s)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(ownFile))!);
        var tmp = ownFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, SettingsJsonContext.Default.KiteSettings));
        File.Move(tmp, ownFile, overwrite: true);
    }
}
