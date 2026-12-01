namespace Kite.App.Tests.Render;

/// <summary>
/// Avalonia has one UI thread per process, and it belongs to the first thread that touches it. So every test
/// that creates Avalonia objects (controls, brushes, resource dictionaries, themes) must be in this collection
/// ([Collection(AvaloniaCollection.Name)]) and do its work inside <see cref="RenderHost.Run(Action)"/>, which
/// runs it on the shared headless session's thread. Tests outside it must not touch Avalonia objects.
/// </summary>
[CollectionDefinition(Name)]
public sealed class AvaloniaCollection
{
    public const string Name = "Avalonia";
}
