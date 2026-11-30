using Avalonia;
using Avalonia.Controls;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Kite.Engine;

namespace Kite.App.Views;

/// <summary>
/// Draws libkite's video. Avalonia makes the control's context current only inside the three
/// overrides, all on one thread, which is what kite_gl_init/render/deinit require.
/// It lives only on the stream screen (attach inits, detach deinits). Collapsed (no video shown),
/// it stops asking for frames; showing it again restarts the loop.
/// </summary>
public sealed class VideoControl : OpenGlControlBase
{
    /// <summary>The app's one engine; set before the window shows.</summary>
    public static KiteEngine? Engine { get; set; }

    private KiteEngine? _ready;
    private bool _renderFailed;

    protected override void OnOpenGlInit(GlInterface gl)
    {
        Program.Log.Info("video GL init");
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
        if (_ready is null || !IsVisible) return;
        // The FBO's size, computed as OpenGlControlBase.GetPixelSize does in 12.2.0 (truncated, at least 1).
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        var w = Math.Max(1, (int)(Bounds.Width * scale));
        var h = Math.Max(1, (int)(Bounds.Height * scale));
        try { _ready.GlRender((uint)fb, w, h); }
        catch (Exception e)
        {
            if (!_renderFailed) Program.Log.Error("video render failed", e); // once, not per frame
            _renderFailed = true;
        }
        RequestNextFrameRendering();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && IsVisible) RequestNextFrameRendering();
    }

    protected override void OnOpenGlDeinit(GlInterface gl)
    {
        Program.Log.Info("video GL deinit");
        if (_ready is null) return;
        _ready = null;
        try { KiteEngine.GlDeinit(); }
        catch (Exception e) { Program.Log.Error("video GL deinit failed", e); }
    }
}
