using System.Text;
using System.Text.Json;

namespace Kite.Core.Controller;

/// <summary>Sparse, immutable override map in 1.x's JSON shape: absent id means the output's default source.</summary>
public sealed class RemapMapping
{
    public static RemapMapping Empty { get; } = new(new Dictionary<string, Source>());

    readonly IReadOnlyDictionary<string, Source> _entries;

    RemapMapping(IReadOnlyDictionary<string, Source> entries) => _entries = entries;

    /// <summary>Keeps every structurally valid entry, including ids this build doesn't know. Bad JSON gives empty.</summary>
    public static RemapMapping Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Empty;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return Empty;
            var map = new Dictionary<string, Source>();
            foreach (var p in doc.RootElement.EnumerateObject())
                if (ReadSource(p.Value) is { } s) map[p.Name] = s;
            return new(map);
        }
        catch (JsonException) { return Empty; }
    }

    static Source? ReadSource(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("kind", out var k) || k.ValueKind != JsonValueKind.String) return null;
        Source? s = k.GetString() switch
        {
            "none" => new Source.None(),
            "button" when Int(e, "index") is { } i => new Source.Button(i),
            "axis" when Int(e, "axis") is { } a && Int(e, "sign") is { } sg => new Source.Axis(a, sg),
            _ => null,
        };
        return s is { IsValid: true } ? s : null;
    }

    static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;

    public bool IsOverridden(string outputId) => _entries.ContainsKey(outputId);

    public Source SourceFor(string outputId) =>
        _entries.TryGetValue(outputId, out var s) ? s : RemapCatalog.Find(outputId)?.Default ?? new Source.None();

    public RemapMapping With(string outputId, Source source)
    {
        var map = new Dictionary<string, Source>(_entries);
        if (RemapCatalog.Find(outputId)?.Default == source) map.Remove(outputId);
        else map[outputId] = source;
        return new(map);
    }

    public RemapMapping Reset(string outputId)
    {
        var map = new Dictionary<string, Source>(_entries);
        map.Remove(outputId);
        return new(map);
    }

    public RemapMapping ResetAll() => Empty;

    /// <summary>1.x's shape, or null when there are no overrides.</summary>
    public string? ToJson()
    {
        if (_entries.Count == 0) return null;
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            foreach (var (id, s) in _entries)
            {
                w.WriteStartObject(id);
                switch (s)
                {
                    case Source.Button b: w.WriteString("kind", "button"); w.WriteNumber("index", b.Index); break;
                    case Source.Axis a: w.WriteString("kind", "axis"); w.WriteNumber("axis", a.Index); w.WriteNumber("sign", a.Sign); break;
                    default: w.WriteString("kind", "none"); break;
                }
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
