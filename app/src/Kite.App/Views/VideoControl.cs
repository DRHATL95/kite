using Avalonia.Controls;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Kite.Engine;

namespace Kite.App.Views;

/// <summary>
/// Draws libkite's video. Avalonia makes the control's context current only inside the three
/// overrides, all on one thread, which is what kite_gl_init/render/deinit require.
/// Hidden (the stream screen not shown), Avalonia does not render it, so the frame loop stops.
/// </summary>
public sealed class VideoControl : OpenGlControlBase
{
    /// <summary>The app's one engine; set before the window shows.</summary>
    public static KiteEngine? Engine { get; set; }

    private KiteEngine? _ready;
    private bool _renderFailed;

    protected override void OnOpenGlInit(GlInterface gl)
    {
        _ready = null;
        if (Engine is not { } engine) return;
        try
        {
            engine.GlInit(gl.GetProcAddress);
            _ready = engine;
            Program.Log.Info($"video GL: {GlVersion.Type} {GlVersion.Major}.{GlVersion.Minor}");
        }
        catch (Exception e) { Program.Log.Error("video GL init failed", e); }
    }

    protected override void OnOpenGlRender(GlInterface gl, int fb)
    {
        if (_ready is null) return;
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        try { _ready.GlRender((uint)fb, (int)(Bounds.Width * scale), (int)(Bounds.Height * scale)); }
        catch (Exception e)
        {
            if (!_renderFailed) Program.Log.Error("video render failed", e); // once, not per frame
            _renderFailed = true;
        }
        RequestNextFrameRendering();
    }

    protected override void OnOpenGlDeinit(GlInterface gl)
    {
        if (_ready is null) return;
        _ready = null;
        try { KiteEngine.GlDeinit(); }
        catch (Exception e) { Program.Log.Error("video GL deinit failed", e); }
    }
}
