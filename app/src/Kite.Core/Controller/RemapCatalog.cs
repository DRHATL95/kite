namespace Kite.Core.Controller;

public abstract record Source
{
    public sealed record None : Source;
    public sealed record Button(int Index) : Source;
    public sealed record Axis(int Index, int Sign) : Source;

    internal bool IsValid => this switch
    {
        Button b => b.Index is >= 0 and <= 16,
        Axis a => a.Index is >= 0 and <= 3 && a.Sign is 1 or -1,
        _ => true,
    };
}

public sealed record RemapOutput(string Id, string Label, string Group, Source Default);

public sealed record SourceOptionGroup(string Label, IReadOnlyList<Source> Sources);

/// <summary>1.x's controllerMapping.ts catalog. libkite applies the remap; this is only the editing model.</summary>
public static class RemapCatalog
{
    public static IReadOnlyList<string> Groups { get; } =
        ["Face Buttons", "Bumpers & Triggers", "D-Pad", "Left Stick", "Right Stick", "System"];

    static RemapOutput B(string id, string label, string group, int i) => new(id, label, group, new Source.Button(i));
    static RemapOutput A(string id, string label, string group, int axis, int sign) => new(id, label, group, new Source.Axis(axis, sign));

    public static IReadOnlyList<RemapOutput> Outputs { get; } =
    [
        B("a", "A", "Face Buttons", 0), B("b", "B", "Face Buttons", 1),
        B("x", "X", "Face Buttons", 2), B("y", "Y", "Face Buttons", 3),
        B("lb", "Left Bumper (LB)", "Bumpers & Triggers", 4), B("rb", "Right Bumper (RB)", "Bumpers & Triggers", 5),
        B("lt", "Left Trigger (LT)", "Bumpers & Triggers", 6), B("rt", "Right Trigger (RT)", "Bumpers & Triggers", 7),
        B("dpadUp", "D-Pad Up", "D-Pad", 12), B("dpadDown", "D-Pad Down", "D-Pad", 13),
        B("dpadLeft", "D-Pad Left", "D-Pad", 14), B("dpadRight", "D-Pad Right", "D-Pad", 15),
        A("lsUp", "Left Stick ↑", "Left Stick", 1, -1), A("lsDown", "Left Stick ↓", "Left Stick", 1, 1),
        A("lsLeft", "Left Stick ←", "Left Stick", 0, -1), A("lsRight", "Left Stick →", "Left Stick", 0, 1),
        B("ls", "Left Stick (Click)", "Left Stick", 10),
        A("rsUp", "Right Stick ↑", "Right Stick", 3, -1), A("rsDown", "Right Stick ↓", "Right Stick", 3, 1),
        A("rsLeft", "Right Stick ←", "Right Stick", 2, -1), A("rsRight", "Right Stick →", "Right Stick", 2, 1),
        B("rs", "Right Stick (Click)", "Right Stick", 11),
        B("view", "View", "System", 8), B("menu", "Menu", "System", 9), B("guide", "Guide", "System", 16),
    ];

    public static RemapOutput? Find(string id) => Outputs.FirstOrDefault(o => o.Id == id);

    static IReadOnlyList<Source> Buttons(params int[] i) => [.. i.Select(x => new Source.Button(x))];
    static IReadOnlyList<Source> Axes(params (int, int)[] a) => [.. a.Select(x => new Source.Axis(x.Item1, x.Item2))];

    public static IReadOnlyList<SourceOptionGroup> SourceOptionGroups { get; } =
    [
        new("None", [new Source.None()]),
        new("Buttons", Buttons(0, 1, 2, 3, 4, 5, 8, 9, 10, 11, 12, 13, 14, 15, 16)),
        new("Triggers", Buttons(6, 7)),
        new("Left Stick", Axes((0, 1), (0, -1), (1, 1), (1, -1))),
        new("Right Stick", Axes((2, 1), (2, -1), (3, 1), (3, -1))),
    ];

    static readonly string[] ButtonLabels =
    [
        "A", "B", "X", "Y", "Left Bumper", "Right Bumper", "Left Trigger", "Right Trigger", "View", "Menu",
        "Left Stick (Click)", "Right Stick (Click)", "D-Pad Up", "D-Pad Down", "D-Pad Left", "D-Pad Right", "Guide",
    ];

    static readonly Dictionary<(int, int), string> AxisLabels = new()
    {
        [(0, 1)] = "Left Stick →", [(0, -1)] = "Left Stick ←", [(1, 1)] = "Left Stick ↓", [(1, -1)] = "Left Stick ↑",
        [(2, 1)] = "Right Stick →", [(2, -1)] = "Right Stick ←", [(3, 1)] = "Right Stick ↓", [(3, -1)] = "Right Stick ↑",
    };

    public static string DescribeSource(Source s) => s switch
    {
        Source.Button b => b.Index >= 0 && b.Index < ButtonLabels.Length ? ButtonLabels[b.Index] : $"Button {b.Index}",
        Source.Axis a => AxisLabels.GetValueOrDefault((a.Index, a.Sign)) ?? $"Axis {a.Index}{(a.Sign > 0 ? "+" : "-")}",
        _ => "None",
    };

    public static string SourceToOptionKey(Source s) => s switch
    {
        Source.Button b => $"button:{b.Index}",
        Source.Axis a => $"axis:{a.Index}:{a.Sign}",
        _ => "none",
    };

    /// <summary>Unparseable or out-of-range keys give None, as 1.x does.</summary>
    public static Source OptionKeyToSource(string key)
    {
        var p = key.Split(':');
        Source? s = p switch
        {
            ["button", var i] when int.TryParse(i, out var n) => new Source.Button(n),
            ["axis", var a, var sg] when int.TryParse(a, out var n) && int.TryParse(sg, out var m) => new Source.Axis(n, m),
            _ => null,
        };
        return s is { IsValid: true } ? s : new Source.None();
    }
}
