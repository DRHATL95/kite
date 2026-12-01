using Kite.Core.Controller;

namespace Kite.Core.Tests;

public sealed class RemapTests
{
    [Fact]
    public void Remap_default_source_removes_entry()
    {
        var m = RemapMapping.Empty.With("lb", new Source.Button(5));
        Assert.True(m.IsOverridden("lb"));
        Assert.Equal(new Source.Button(5), m.SourceFor("lb"));
        m = m.With("lb", new Source.Button(4));
        Assert.False(m.IsOverridden("lb"));
        Assert.Equal(new Source.Button(4), m.SourceFor("lb"));
        Assert.Null(m.ToJson());
    }

    [Fact]
    public void Remap_reset_all_empties()
    {
        var m = RemapMapping.Empty.With("a", new Source.None()).With("b", new Source.Button(7));
        Assert.True(m.Reset("a").IsOverridden("b"));
        Assert.False(m.Reset("a").IsOverridden("a"));
        Assert.Null(m.ResetAll().ToJson());
    }

    [Fact]
    public void Remap_round_trips_1x_json()
    {
        const string json = """{"lb":{"kind":"button","index":5}}""";
        Assert.Equal(json, RemapMapping.Parse(json).ToJson());
        var m = RemapMapping.Empty.With("a", new Source.None()).With("lsUp", new Source.Axis(3, 1));
        var back = RemapMapping.Parse(m.ToJson());
        Assert.Equal(new Source.None(), back.SourceFor("a"));
        Assert.Equal(new Source.Axis(3, 1), back.SourceFor("lsUp"));
        Assert.Contains("""{"kind":"axis","axis":3,"sign":1}""", m.ToJson());
        Assert.Contains("""{"kind":"none"}""", m.ToJson());
    }

    [Fact]
    public void Remap_keeps_unknown_ids()
    {
        var m = RemapMapping.Parse("""{"future":{"kind":"button","index":3},"lb":{"kind":"button","index":99},"rb":"x"}""");
        Assert.Equal(new Source.Button(3), m.SourceFor("future"));
        Assert.False(m.IsOverridden("lb"));
        Assert.False(m.IsOverridden("rb"));
        Assert.Contains("future", m.ToJson());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{not json")]
    [InlineData("[1,2]")]
    public void Remap_bad_json_is_empty(string? json) => Assert.Null(RemapMapping.Parse(json).ToJson());

    [Fact]
    public void Option_keys_round_trip()
    {
        foreach (var s in RemapCatalog.SourceOptionGroups.SelectMany(g => g.Sources))
            Assert.Equal(s, RemapCatalog.OptionKeyToSource(RemapCatalog.SourceToOptionKey(s)));
        Assert.Equal("none", RemapCatalog.SourceToOptionKey(new Source.None()));
        Assert.Equal("button:4", RemapCatalog.SourceToOptionKey(new Source.Button(4)));
        Assert.Equal("axis:1:-1", RemapCatalog.SourceToOptionKey(new Source.Axis(1, -1)));
        Assert.Equal(new Source.None(), RemapCatalog.OptionKeyToSource("button:17"));
        Assert.Equal(new Source.None(), RemapCatalog.OptionKeyToSource("axis:4:1"));
        Assert.Equal(new Source.None(), RemapCatalog.OptionKeyToSource("garbage"));
    }

    static readonly string[] ButtonLabels =
    [
        "A", "B", "X", "Y", "Left Bumper", "Right Bumper", "Left Trigger", "Right Trigger", "View", "Menu",
        "Left Stick (Click)", "Right Stick (Click)", "D-Pad Up", "D-Pad Down", "D-Pad Left", "D-Pad Right", "Guide",
    ];

    public static TheoryData<Source, string> DescribeCases()
    {
        var d = new TheoryData<Source, string>();
        for (var i = 0; i < ButtonLabels.Length; i++) d.Add(new Source.Button(i), ButtonLabels[i]);
        d.Add(new Source.Axis(0, 1), "Left Stick →");
        d.Add(new Source.Axis(0, -1), "Left Stick ←");
        d.Add(new Source.Axis(1, 1), "Left Stick ↓");
        d.Add(new Source.Axis(1, -1), "Left Stick ↑");
        d.Add(new Source.Axis(2, 1), "Right Stick →");
        d.Add(new Source.Axis(2, -1), "Right Stick ←");
        d.Add(new Source.Axis(3, 1), "Right Stick ↓");
        d.Add(new Source.Axis(3, -1), "Right Stick ↑");
        d.Add(new Source.None(), "None");
        d.Add(new Source.Button(20), "Button 20");
        d.Add(new Source.Axis(5, 1), "Axis 5+");
        d.Add(new Source.Axis(5, -1), "Axis 5-");
        return d;
    }

    [Theory]
    [MemberData(nameof(DescribeCases))]
    public void Describe_source_matches_1x(Source s, string label) => Assert.Equal(label, RemapCatalog.DescribeSource(s));

    [Fact]
    public void Catalog_matches_1x()
    {
        Assert.Equal(["Face Buttons", "Bumpers & Triggers", "D-Pad", "Left Stick", "Right Stick", "System"], RemapCatalog.Groups);
        Assert.Equal(["None", "Buttons", "Triggers", "Left Stick", "Right Stick"], RemapCatalog.SourceOptionGroups.Select(g => g.Label));
        Assert.Equal(15, RemapCatalog.SourceOptionGroups[1].Sources.Count);
        string[] expected =
        [
            "a|A|Face Buttons|b0", "b|B|Face Buttons|b1", "x|X|Face Buttons|b2", "y|Y|Face Buttons|b3",
            "lb|Left Bumper (LB)|Bumpers & Triggers|b4", "rb|Right Bumper (RB)|Bumpers & Triggers|b5",
            "lt|Left Trigger (LT)|Bumpers & Triggers|b6", "rt|Right Trigger (RT)|Bumpers & Triggers|b7",
            "dpadUp|D-Pad Up|D-Pad|b12", "dpadDown|D-Pad Down|D-Pad|b13", "dpadLeft|D-Pad Left|D-Pad|b14", "dpadRight|D-Pad Right|D-Pad|b15",
            "lsUp|Left Stick ↑|Left Stick|a1:-1", "lsDown|Left Stick ↓|Left Stick|a1:1",
            "lsLeft|Left Stick ←|Left Stick|a0:-1", "lsRight|Left Stick →|Left Stick|a0:1", "ls|Left Stick (Click)|Left Stick|b10",
            "rsUp|Right Stick ↑|Right Stick|a3:-1", "rsDown|Right Stick ↓|Right Stick|a3:1",
            "rsLeft|Right Stick ←|Right Stick|a2:-1", "rsRight|Right Stick →|Right Stick|a2:1", "rs|Right Stick (Click)|Right Stick|b11",
            "view|View|System|b8", "menu|Menu|System|b9", "guide|Guide|System|b16",
        ];
        Assert.Equal(expected, RemapCatalog.Outputs.Select(o => $"{o.Id}|{o.Label}|{o.Group}|" + o.Default switch
        {
            Source.Button b => $"b{b.Index}",
            Source.Axis a => $"a{a.Index}:{a.Sign}",
            _ => "none",
        }));
    }
}
