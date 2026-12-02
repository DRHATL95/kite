using System.Globalization;
using System.Text.RegularExpressions;
using Kite.App.Controls;
using Kite.App.Tests.Render;
using Kite.App.ViewModels;
using Kite.App.Views;
using Kite.Core.Controller;
using Kite.Core.Settings;

namespace Kite.App.Tests;

[Collection(AvaloniaCollection.Name)]
public sealed partial class IconTests
{
    // The test binary runs from app/tests/Kite.App.Tests/bin/<cfg>/<tfm>; the views are under app/src/Kite.App.
    private static string AppSourceDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var src = Path.Combine(dir.FullName, "src", "Kite.App");
            if (Directory.Exists(src)) return src;
        }
        throw new DirectoryNotFoundException("app/src/Kite.App not found above " + AppContext.BaseDirectory);
    }

    [GeneratedRegex(@"Glyph=""([^""{][^""]*)""")]
    private static partial Regex GlyphLiteral();

    [Fact]
    public void Every_glyph_used_by_views_and_view_models_exists()
    {
        var used = new Dictionary<string, string>(); // glyph -> where it is used
        var files = Directory.GetFiles(AppSourceDir(), "*.axaml", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        foreach (var file in files)
            foreach (Match m in GlyphLiteral().Matches(File.ReadAllText(file)))
                used.TryAdd(m.Groups[1].Value, Path.GetFileName(file));

        RenderHost.Run(() =>
        {
            var vm = Fixtures.StreamHud();
            foreach (var pct in new[] { 0, 1, 49, 50, 100 })
            {
                vm.VolumePct = pct;
                used.TryAdd(vm.MuteIcon, "StreamViewModel.MuteIcon");
                used.TryAdd(StreamViewModel.VolumeIcon(pct), "StreamViewModel.VolumeIcon");
            }
            for (var i = 0; i < 2; i++) // both states of each toggle
            {
                used.TryAdd(vm.HideVideoIcon, "StreamViewModel.HideVideoIcon");
                vm.ToggleVideoCommand.Execute(null);
            }
            foreach (var fs in new[] { false, true })
            {
                vm.IsFullscreen = fs;
                used.TryAdd(vm.FullscreenIcon, "StreamViewModel.FullscreenIcon");
            }
            // SettingsView's converters pick a glyph per nav label and remap group in code.
            foreach (var c in SettingsNav.Categories)
                used.TryAdd((string)SettingsView.NavIcon.Convert(c.Label, typeof(string), null, CultureInfo.InvariantCulture)!, "SettingsView.NavIcon");
            foreach (var g in RemapCatalog.Groups)
                used.TryAdd((string)SettingsView.GroupIcon.Convert(g, typeof(string), null, CultureInfo.InvariantCulture)!, "SettingsView.GroupIcon");
        });

        Assert.True(used.Count >= 7, "expected every icon source to be collected: " + string.Join(", ", used.Keys));
        var missing = RenderHost.Run(() => used.Where(u => !Icon.Names.Contains(u.Key)).Select(u => $"{u.Key} ({u.Value})").ToList());
        Assert.Empty(missing);
    }

    [Fact]
    public void Duotone_glyphs_have_a_faint_layer()
    {
        RenderHost.Run(() =>
        {
            var duotone = Icon.Names.Where(n => n.EndsWith("-duotone", StringComparison.Ordinal)).ToList();
            Assert.NotEmpty(duotone);
            foreach (var name in duotone)
                Assert.True(Icon.PartOpacities(name).Count(o => o == 0.2) == 1, name + " needs exactly one part at opacity 0.2");
        });
    }

    [Fact]
    public void The_1x_glyphs_are_gone_and_every_key_names_a_weight()
    {
        RenderHost.Run(() =>
        {
            Assert.DoesNotContain("volume-off", Icon.Names);
            Assert.DoesNotContain("immersive", Icon.Names);
            foreach (var name in Icon.Names)
                Assert.Matches("-(regular|bold|fill|duotone)$", name);
        });
    }
}
