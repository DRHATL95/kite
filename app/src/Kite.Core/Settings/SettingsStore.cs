using System.Text.Json;

namespace Kite.Core.Settings;

public sealed class SettingsStore(string ownFile, string legacyFile)
{
    /// <summary>
    /// Reads the own file. Only when it does not exist, imports the 1.x file once (read-only)
    /// and writes the own file. A corrupt own file yields defaults and is left untouched.
    /// </summary>
    public KiteSettings Load()
    {
        if (File.Exists(ownFile))
        {
            try
            {
                return JsonSerializer.Deserialize(File.ReadAllText(ownFile), SettingsJsonContext.Default.KiteSettings)
                    ?? new KiteSettings();
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
            {
                return new KiteSettings();
            }
        }

        if (!File.Exists(legacyFile)) return new KiteSettings();
        KiteSettings imported;
        try { imported = LegacyImport.FromTauriStore(File.ReadAllText(legacyFile)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new KiteSettings(); }
        // A failed write only means the import is retried next launch.
        try { Save(imported); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return imported;
    }

    public void Save(KiteSettings s)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(ownFile))!);
        var tmp = ownFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, SettingsJsonContext.Default.KiteSettings));
        File.Move(tmp, ownFile, overwrite: true);
    }
}
