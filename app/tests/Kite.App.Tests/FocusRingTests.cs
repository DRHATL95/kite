using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Kite.App.Controls;
using Kite.App.Tests.Render;
using Kite.App.Views;

namespace Kite.App.Tests;

/// <summary>
/// One keyboard focus ring for every button: 2 px, Text, 2 px outside, Tab/arrow focus only. The flat, toggle, dropdown and chip buttons draw it in
/// their own templates (SettingsChromeTests); every other Button (primary, hero, cta, round, rowplay, chrome, cancel, copy, soft, hud, quiet) gets it from
/// App.axaml's shared template instead of Fluent's Accent adorner, which vanishes on an Accent fill.
/// </summary>
[Collection(AvaloniaCollection.Name)]
public sealed class FocusRingTests
{
    // Where each button is, and the surface its ring sits on ("Video" = straight on the video: black, with a fixed light ring).
    private sealed record Case(Func<Control> View, Func<object> Data, Func<Control, Control> Pick, string Under);

    private static Control Find(Control root, string cls) => SettingsChromeTests.Shown<Button>(root, b => b.Classes.Contains(cls) && b.IsEnabled).First();

    private static readonly Dictionary<string, Case> Cases = new()
    {
        ["hero"] = new(() => new ConsoleListView(), Fixtures.ConsoleListDefault, v => Find(v, "hero"), "Surface"),
        ["rowplay"] = new(() => new ConsoleListView(), Fixtures.ConsoleListDefault, v => Find(v, "rowplay"), "Surface"),
        ["round"] = new(() => new ConsoleListView(), Fixtures.ConsoleListDefault, v => Find(v, "round"), "Bg"),
        ["primary"] = new(() => new ConsoleListView(), Fixtures.ConsoleListError, v => Find(v, "primary"), "Surface"),
        ["cta"] = new(() => new LoginView(), Fixtures.Login, v => Find(v, "cta"), "Surface"),
        ["copy"] = new(() => new WaitingView(), Fixtures.Waiting, v => Find(v, "copy"), "Surface2"),
        ["soft"] = new(() => new SignInFailedView(), Fixtures.SignInFailed, v => Find(v, "soft"), "Surface"),
        ["cancel"] = new(() => new StreamView(), Fixtures.Connecting, v => Find(v, "cancel"), "Bg"),
        ["chrome"] = new(() => new StreamView(), Fixtures.StreamHud, v => Find(v, "chrome"), "Pill"),
        ["disconnect"] = new(() => new StreamView(), Fixtures.StreamHud, v => Find(v, "disconnect"), "Pill"),
        ["quiet"] = new(() => new StreamView(), Fixtures.StreamHud, v => Find(v, "quiet"), "Pill"),
        ["hud"] = new(() => new StreamView(), Fixtures.StreamHud, v => Find(v, "hud"), "Video"),
    };

    public static TheoryData<string, string> Matrix()
    {
        var data = new TheoryData<string, string>();
        foreach (var theme in new[] { "midnight", "carbon", "synth", "ember", "paper" })
            foreach (var name in Cases.Keys) data.Add(theme, name);
        return data;
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public void Every_button_shows_the_same_Text_ring_2_px_outside(string theme, string name)
    {
        var c = Cases[name];
        var (ring, text, under, grown, radius) = SettingsChromeTests.FocusedIn(theme, c.View, c.Data, c.Pick, (v, b, r) =>
        {
            var button = (Button)b;
            var pill = SettingsChromeTests.Token(v, "Surface");
            var onVideo = Color.FromRgb((byte)(pill.R * 0.85), (byte)(pill.G * 0.85), (byte)(pill.B * 0.85)); // ChromePill: Surface at 85% over the black video
            return (SettingsChromeTests.Solid(r.BorderBrush), SettingsChromeTests.Token(v, "Text"),
                    c.Under switch { "Video" => Colors.Black, "Pill" => onVideo, _ => SettingsChromeTests.Token(v, c.Under) },
                    new Size(r.Bounds.Width - button.Bounds.Width, r.Bounds.Height - button.Bounds.Height), (r.CornerRadius.TopLeft, button.CornerRadius.TopLeft));
        }, $"focus-btn-{name}");
        Assert.Equal(c.Under == "Video" ? Color.Parse("#e7edf6") : text, ring);
        Assert.Equal(new Size(8, 8), grown); // 2 px gap + 2 px ring on each side
        Assert.Equal(radius.Item2 + 4, radius.Item1);
        Assert.True(SettingsChromeTests.Contrast(ring, under) >= 3, $"{theme} {name}: ring {ring} on {under} is {SettingsChromeTests.Contrast(ring, under):0.0}:1");
    }
}
