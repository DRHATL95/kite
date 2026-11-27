# Avalonia OpenGL video control: research

Checked 2026-11-26/27 against primary sources. Source links point at the Avalonia `12.2.0` tag unless stated.
"Unconfirmed" means no primary source was found; "inferred" means read out of the source code, not stated in docs.

## Short answers

| Question | Answer |
|---|---|
| Latest stable | **12.2.0**, released 2026-11-23. 12.1.6 (2026-11-09) is the last 12.1 patch. |
| Minimal packages | `Avalonia`, `Avalonia.Desktop`, a theme (`Avalonia.Themes.Fluent`, or the new `Avalonia.Themes.Fluent2`), optionally `Avalonia.Fonts.Inter`. `Avalonia.OpenGL` types come with `Avalonia`. |
| Render callback | `protected abstract void OnOpenGlRender(GlInterface gl, int fb)`; redraw with `RequestNextFrameRendering()`. |
| Callback thread | The **UI thread** (the compositor's dispatcher thread), not the render thread. Inferred from source. |
| Native loader | `gl.GetProcAddress(string proc)` returns `IntPtr`. |
| Windows default | ANGLE (EGL) over **Direct3D 11**, requesting **OpenGL ES 3.0**, then ES 2.0. Not desktop GL. |
| Extra copy? | The control draws into an FBO whose colour attachment is a compositor texture. No CPU copy, but it is composited by Avalonia afterwards, so it is not a direct-to-screen path. |
| Linux default | X11 with **GLX**, falling back to software. EGL and Vulkan are opt-in. |
| Wayland | Separate `Avalonia.Wayland` package since 12.1.0, opt-in via `UseWayland()`. Docs call it "early stage". |
| GPU interop | `ICompositionGpuInterop` / `CompositionDrawingSurface` imports D3D11, Vulkan, dma-buf and IOSurface images. 12.2 adds a simpler GL layer on top (`ICompositionGlContext`). |
| NativeAOT | Documented as supported; platform support defers to Microsoft's table (Windows and Linux x64/Arm64). |

## 1. Version and packages

- Releases: 12.2.0 published 2026-11-23, 12.1.6 on 2026-11-09, 12.0.0 on 2026-04-07, 12.1.0 on 2026-07-09. All marked non-prerelease.
  Source: <https://github.com/AvaloniaUI/Avalonia/releases> (GitHub releases API), NuGet index <https://api.nuget.org/v3-flatcontainer/avalonia/index.json>.
- The official app template references `Avalonia`, `Avalonia.Desktop`, `Avalonia.Themes.Fluent2`, `Avalonia.Fonts.Inter`, and `AvaloniaUI.DiagnosticsSupport` (Debug only).
  Source: <https://github.com/AvaloniaUI/avalonia-dotnet-templates/blob/main/templates/csharp/app/AvaloniaAppTemplate.csproj> (template `main` branch, not version-pinned).
- `Avalonia.Themes.Fluent2` exists on NuGet only from 12.2.0. `Avalonia.Themes.Fluent` is still published at 12.2.0. Use `Fluent` if the spike must also build on 12.1.x.
  Sources: <https://api.nuget.org/v3-flatcontainer/avalonia.themes.fluent2/index.json>, <https://api.nuget.org/v3-flatcontainer/avalonia.themes.fluent/index.json>.
- `Avalonia.Desktop` pulls in Win32, Skia, Avalonia.Native (macOS), X11 and HarfBuzz. It does **not** reference `Avalonia.Wayland`.
  Source: <https://github.com/AvaloniaUI/Avalonia/blob/12.2.0/src/Avalonia.Desktop/Avalonia.Desktop.csproj>.
- Template `Program.cs`: `AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace()` then `StartWithClassicDesktopLifetime(args)`; `Main` is `[STAThread]`.
  Source: <https://github.com/AvaloniaUI/avalonia-dotnet-templates/blob/main/templates/csharp/app/Program.cs>.
- Template `App.axaml`: `<Application.Styles><Fluent2Theme /></Application.Styles>` with `RequestedThemeVariant="Default"`.
  Source: <https://github.com/AvaloniaUI/avalonia-dotnet-templates/blob/main/templates/csharp/app/App.axaml>.

### Breaking changes from 11.x that touch a minimal app

All from <https://docs.avaloniaui.net/docs/avalonia12-breaking-changes> (applies to 12.0 and later):

- Only .NET 8 and later are supported; .NET Framework and .NET Standard are dropped. Recommended target is .NET 10.
- `Avalonia.Diagnostics` is removed. Replacement is `AvaloniaUI.DiagnosticsSupport`, and `AttachDevTools()` becomes `AttachDeveloperTools()`. The replacement Dev Tools belong to the paid "Avalonia Plus" tier.
- Compiled bindings are enabled by default.
- Window decorations were reworked: `TitleBar`, `CaptionButtons`, `ChromeOverlayLayer` and `Window.ExtendClientAreaChromeHints` are removed in favour of `WindowDrawnDecorations` and `WindowDecorations`. Relevant if Kite draws its own title bar.
- `Avalonia.Direct2D1` is removed; Skia is the only renderer.
- `ISkiaGpu` is now internal and render-target interfaces were merged. Only matters for custom rendering backends.
- The docs page lists no change to `App.axaml` or `Program.cs` structure itself.

## 2. `OpenGlControlBase` in 12.2.0

Source for the whole section: <https://github.com/AvaloniaUI/Avalonia/blob/12.2.0/src/Avalonia.OpenGL/Controls/OpenGlControlBase.cs>.

```csharp
public abstract class OpenGlControlBase : Control
{
    protected GlVersion GlVersion { get; }
    public void RequestNextFrameRendering();
    protected virtual  void OnOpenGlInit(GlInterface gl);
    protected virtual  void OnOpenGlDeinit(GlInterface gl);
    protected virtual  void OnOpenGlLost();
    protected abstract void OnOpenGlRender(GlInterface gl, int fb);
}
```

- **Continuous redraw**: call `RequestNextFrameRendering()` (for example at the end of `OnOpenGlRender`, or when a new frame arrives). `InvalidateVisual()` on this class is `[Obsolete("Use RequestNextFrameRendering()")]` and just forwards.
- **Thread**: `RequestNextFrameRendering` queues the update through `Compositor.RequestCompositionUpdate`, which starts with `Dispatcher.VerifyAccess()` and runs the callback "before the next scheduled commit". So `OnOpenGlRender` runs on the UI thread, and `RequestNextFrameRendering` must also be called from the UI thread. A decoder thread has to post to the dispatcher. Inferred from source.
  Source: <https://github.com/AvaloniaUI/Avalonia/blob/12.2.0/src/Avalonia.Base/Rendering/Composition/Compositor.cs> (`RequestCompositionUpdate`).
- **Context is current only inside the callbacks.** The class doc says GL calls outside `OnOpenGlInit`, `OnOpenGlDeinit` and `OnOpenGlRender` "may result in undefined behavior, crashes, or rendering corruption". Native code must not keep using the context from another thread.
- **Loader for native code**: `public IntPtr GetProcAddress(string proc)` on `GlInterface`. The class doc says to use it "to get GL procedures you need, or integrate it with third-party GL wrappers". It is a managed delegate, so to hand it to Rust wrap it in an `[UnmanagedCallersOnly]` function or resolve the needed symbols in C# and pass pointers.
  Source: <https://github.com/AvaloniaUI/Avalonia/blob/12.2.0/src/Avalonia.OpenGL/GlInterface.cs>.
- **Framebuffer pixel size**: there is no public property. The base class computes it privately as `max(1, (int)(Bounds.Width * RenderScaling))` by the same for height, where `RenderScaling` comes from the presentation source. A subclass has to repeat that calculation (for example `TopLevel.GetTopLevel(this).RenderScaling`). The exact public accessor to use in 12.2 is unconfirmed; the ControlCatalog OpenGL page is the place to copy from: <https://github.com/AvaloniaUI/Avalonia/tree/12.2.0/samples/ControlCatalog/Pages/OpenGl>.
- **`fb` is not 0.** It is an FBO the control owns. Bind `fb` before drawing and set the viewport yourself.
- **Depth buffer**: a depth renderbuffer is attached (`GL_DEPTH_COMPONENT16` on GLES). No stencil attachment.
  Source: <https://github.com/AvaloniaUI/Avalonia/blob/12.2.0/src/Avalonia.OpenGL/Controls/OpenGlControlResources.cs>.
- **`OnOpenGlLost`**: called when the compositor context is no longer valid for interop; resources are dropped and init runs again on the next frame.

## 3. Windows

- **Default backend**: `Win32PlatformOptions.RenderingMode` defaults to `[AngleEgl, Software]`. Other values are `Wgl` and `Vulkan`.
  Source: <https://github.com/AvaloniaUI/Avalonia/blob/12.2.0/src/Windows/Avalonia.Win32/Win32PlatformOptions.cs>.
- **ANGLE API**: when `AngleOptions.AllowedPlatformApis` is null the factory uses `DirectX11` only. `DirectX9` is available on request.
  Source: <https://github.com/AvaloniaUI/Avalonia/blob/12.2.0/src/Windows/Avalonia.Win32/OpenGl/Angle/AngleWin32PlatformGraphicsFactory.cs>.
- **GL version requested**: `AngleOptions.GlProfiles` defaults to OpenGL ES 3.0, then ES 2.0. So `GlVersion.Type` is `GlProfileType.OpenGLES` with `Major = 3, Minor = 0` on a normal machine.
  Source: <https://github.com/AvaloniaUI/Avalonia/blob/12.2.0/src/Windows/Avalonia.Win32/AngleOptions.cs>, `GlVersion`/`GlProfileType` in <https://github.com/AvaloniaUI/Avalonia/blob/12.2.0/src/Avalonia.OpenGL/GlVersion.cs>.
- **GLSL**: ES 3.0 means `#version 300 es` with precision qualifiers. That follows from the GLES spec, not from an Avalonia doc; the string the context actually reports is **unconfirmed** until the spike prints `glGetString(GL_VERSION)` and `GL_SHADING_LANGUAGE_VERSION`. The existing Kite renderer's `#version 330 core` shader will not compile on this path.
- **Selecting it**:
  ```csharp
  .With(new Win32PlatformOptions { RenderingMode = new[] { Win32RenderingMode.AngleEgl, Win32RenderingMode.Software } })
  .With(new AngleOptions { GlProfiles = { new GlVersion(GlProfileType.OpenGLES, 3, 0) } })
  ```
  For desktop GL instead: `Win32RenderingMode.Wgl`, whose `WglProfiles` default to OpenGL 4.0 then 3.2. Note `Win32CompositionMode.WinUIComposition`, `DirectComposition` and `LowLatencyDxgiSwapChain` are documented as "can only be applied with `RenderingMode = AngleEgl`", so WGL loses them.
- **Composition path**: the control creates a `CompositionDrawingSurface` and a `CompositionSurfaceVisual`, sets it as its child visual, and each frame leases a texture from an internal swapchain, attaches it to `fb` as `GL_COLOR_ATTACHMENT0`, then presents it. Presentation "will happen when the next composition commit is processed by the render thread" and the returned task "completes when the texture can be drawn to again, NOT when the frame becomes visible on the screen".
  Sources: `OpenGlControlResources.cs` and `CompositionOpenGlSwapchain.cs` at <https://github.com/AvaloniaUI/Avalonia/tree/12.2.0/src/Avalonia.OpenGL/Controls>, API docs in PR <https://github.com/AvaloniaUI/Avalonia/pull/21853>.
- **Copy or share**: the context is created with `IOpenGlTextureSharingRenderInterfaceContextFeature.CreateSharedContext` when the renderer supports it; otherwise it falls back to a separate context and a `D3D11TextureGlobalSharedHandle` shared texture. Either way the frame stays on the GPU. Which branch ANGLE takes on a given machine is unconfirmed; the "OpenGL" log area reports failures.
  Source: <https://github.com/AvaloniaUI/Avalonia/blob/12.2.0/src/Avalonia.OpenGL/Composition/OpenGlCompositionInterop.cs>.
- **Latency**: no doc states a figure. From the source, a frame is drawn on the UI thread, committed, then composited by the render thread into the window, so at least one compositor pass sits between `OnOpenGlRender` and the screen. Whether that costs a whole display frame is **unconfirmed** and is exactly what the latency spike should measure.
- **Latency options that exist**:
  - `Win32CompositionMode.LowLatencyDxgiSwapChain`: "only recommended if low input latency is desirable", needs D3D feature level 11_3, loses transparency and blur.
  - `Win32PlatformOptions.UseCompositionSwapChain` (bool?, default null meaning disabled): renders into a DXGI flip-model swapchain so "DWM [can] use optimized presentation modes (independent flip) for fullscreen windows and reduces latency", at the cost of two full-size buffers per window.
  Source: `Win32PlatformOptions.cs` as above.
- **Vsync and pacing**: no documented vsync control for `OpenGlControlBase` was found. **Unconfirmed.** Updates are driven by compositor commits, so the control cannot present faster than the compositor.
- **Controls above the video**: the GL output is an ordinary composition visual in the tree, so a `Button` later in z-order composites over it with normal alpha blending. No airspace problem. Inferred from `ElementComposition.SetElementChildVisual(this, _visual)` in `OpenGlControlBase.cs`.

## 4. Linux

- **X11 default**: `X11PlatformOptions.RenderingMode` defaults to `[Glx, Software]`. `Egl` ("native Linux EGL rendering") and `Vulkan` are opt-in.
- **X11 GL profiles**: default list is OpenGL 4.0, 3.2, 3.0, then OpenGL ES 3.2, 3.0, 2.0. So on Linux the control normally gets a **desktop** GL context, unlike Windows. The shader must handle both, keyed on `GlVersion.Type`.
- `GlxRendererBlacklist` contains `llvmpipe` by default, so software GL falls through to the software renderer and `OpenGlControlBase` will not initialise there.
  Source for all three: <https://github.com/AvaloniaUI/Avalonia/blob/12.2.0/src/Avalonia.X11/X11Platform.cs>.
- **Wayland**: "Starting with Avalonia 12.1.0, you can instead opt into the native Wayland backend." By default Avalonia apps on Wayland desktops run through XWayland.
  - Opt in: add package `Avalonia.Wayland`, call `.UseWayland()`. That has no fallback and fails without a compositor. 12.2.0 source also has `.UsePlatformDetect().UseWaylandWithFallback()`.
  - Rendering: "OpenGL or OpenGL ES through EGL, with an optional dma-buf swapchain path". `WaylandPlatformOptions.GlProfiles` defaults to "OpenGL 4.0 down to OpenGL ES 2.0".
  - Status: "at an early stage of development and does not yet provide the same features as other backends", which is why `UsePlatformDetect()` does not pick it.
  - Documented gaps: KDE global menu, window icons, blur-behind.
  - The Wayland worker thread is also the render thread, and the render timer is driven by compositor frame callbacks with a 20 FPS fallback timer for missed cases. That fallback is a pacing risk for video.
  Sources: <https://docs.avaloniaui.net/docs/platform-specific-guides/linux> (docs `main`), <https://github.com/AvaloniaUI/Avalonia/blob/12.2.0/src/Avalonia.Wayland/README.md>, <https://github.com/AvaloniaUI/Avalonia/blob/12.2.0/src/Avalonia.Wayland/AvaloniaWaylandPlatformExtensions.cs>, NuGet <https://api.nuget.org/v3-flatcontainer/avalonia.wayland/index.json> (versions 12.1.0 to 12.2.0).
  - Whether `OpenGlControlBase` works on the Wayland backend is **unconfirmed**; no doc says either way.

## 5. GPU interop composition API

- **What it is**: `Compositor.TryGetCompositionGpuInterop()` gives an `ICompositionGpuInterop` that imports externally created GPU images (and semaphores) and shows them on a `CompositionDrawingSurface` via `UpdateWithKeyedMutexAsync`, `UpdateWithSemaphoresAsync` or `UpdateWithTimelineSemaphoresAsync`. The docs name it for "video playback, 3D engine integration, or cross-process GPU texture sharing".
- **Handle types** (docs table):

  | Platform | Images | Semaphores |
  |---|---|---|
  | Windows | `D3D11TextureNtHandle`, `VulkanOpaqueNtHandle` | `D3D11Fence`, `VulkanOpaqueNtHandle` |
  | macOS | `IOSurfaceRef` | `MetalSharedEvent` |
  | Linux | `DmaBuf`, `VulkanOpaqueFd` | `VulkanOpaqueFd` |

  Source: <https://docs.avaloniaui.net/docs/graphics-animation/custom-rendering> (section "GPU interop with composition surfaces"), implementation <https://github.com/AvaloniaUI/Avalonia/blob/12.2.0/src/Avalonia.Base/Rendering/Composition/CompositionInterop.cs>.
- **When it beats `OpenGlControlBase` for video**: when frames already live in a D3D11 texture (D3D11VA decode output) or a dma-buf (VAAPI). The decoder's texture can be handed to the compositor without a GL upload. With Kite's current plan (decode, copy to CPU as NV12, upload) there is no such texture, so `OpenGlControlBase` is the simpler fit; interop becomes worthwhile only if the CPU readback proves too slow. 12.2.0 added dma-buf import for the EGL backend (PR #21611 in the 12.2.0 notes).
- **New in 12.2.0**: `compositor.TryCreateCompatibleGlContextAsync()` returns an `ICompositionGlContext` with `CreateTexture(surface, size)`, `BeginDraw()` and `PresentAsync()`. It allows a long-lived GL context not tied to one control. Still restricted to the compositor's thread.
  Source: <https://github.com/AvaloniaUI/Avalonia/pull/21853>, <https://github.com/AvaloniaUI/Avalonia/blob/12.2.0/src/Avalonia.OpenGL/Composition/ICompositionGlContext.cs>.
- **Official sample**: <https://github.com/AvaloniaUI/Avalonia/tree/12.2.0/samples/GpuInterop> (`D3DDemo/D3D11DemoControl.cs`, `VulkanDemo/`, `VulkanDmaBufDemoControl.cs`, `DrawingSurfaceDemoBase.cs`). GL examples are in <https://github.com/AvaloniaUI/Avalonia/tree/12.2.0/samples/ControlCatalog/Pages/OpenGl>.

## 6. NativeAOT

- Avalonia documents NativeAOT as supported: set `<PublishAot>true</PublishAot>` and `<IsAotCompatible>true</IsAotCompatible>`. `BuiltInComInteropSupport=false` was "necessary before Avalonia 12.0" only.
- Requirements listed: compiled bindings, no runtime XAML loading, assets as `AvaloniaResource`, no reflection-based service location.
- "Platform support": the page defers to Microsoft's restrictions table.
  Source: <https://docs.avaloniaui.net/docs/deployment/native-aot> (docs `main`, not version-pinned).
- Microsoft's table for .NET 9+: Windows x64, Arm64, x86; Linux x64, Arm64, Arm; macOS x64, Arm64.
  Source: <https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/#platformarchitecture-restrictions>.
- The Avalonia page does not list Windows and Linux by name, and says nothing about `Avalonia.Wayland` or `OpenGlControlBase` under AOT. Both are **unconfirmed** until a spike publishes with `PublishAot`.
- NativeAOT cannot cross-compile between operating systems; see `velopack.md` for the Microsoft citation.

## Open items for the spike

1. Print `GL_VERSION`, `GL_SHADING_LANGUAGE_VERSION` and `GlVersion` on Windows and on Linux; write the shader for both `300 es` and desktop core.
2. Confirm the public way to read the render scaling for the framebuffer size.
3. Measure glass-to-glass latency with default composition, `UseCompositionSwapChain = true`, and `LowLatencyDxgiSwapChain`.
4. Check whether a decoder thread can drive redraws smoothly through `Dispatcher.UIThread.Post(RequestNextFrameRendering)` at 60 fps.
5. Try `OpenGlControlBase` under `UseWaylandWithFallback()` on the Fedora boot.
