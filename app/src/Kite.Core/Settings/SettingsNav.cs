namespace Kite.Core.Settings;

public sealed record SettingsCategory(string Id, string Label);

public static class SettingsNav
{
    public static IReadOnlyList<SettingsCategory> Categories { get; } =
    [
        new("general", "General"), new("stream", "Stream"), new("controller", "Controller"),
        new("about", "About"), new("diagnostics", "Diagnostics"),
    ];

    public const string Default = "general";

    public static bool IsValid(string id) => Categories.Any(c => c.Id == id);
}
