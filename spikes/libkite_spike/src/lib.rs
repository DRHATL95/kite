//! THROWAWAY Phase 0 spike 1a: Rust draws video into a GL context owned by an
//! Avalonia `OpenGlControlBase` (the libmpv model). Frames are synthetic; the
//! question is whether Avalonia's compositor can present them at a steady 60 fps.
#![allow(unexpected_cfgs, dead_code)]

mod hwdec;
mod rtc;

use std::cell::RefCell;
use std::ffi::{CString, c_char, c_void};
use std::num::NonZeroU32;
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Mutex, OnceLock};
use std::time::{Duration, Instant};

use glow::HasContext as _;
use rtc::media::frame_sink::SharedFrame;
use rtc::media::{DecodedFrame, FramePixels, PixelFormat};

const W: u32 = 1920;
const H: u32 = 1080;

static FRAMES: OnceLock<Arc<SharedFrame>> = OnceLock::new();
static STARTED: AtomicBool = AtomicBool::new(false);
static PRODUCED: AtomicU64 = AtomicU64::new(0);
static TIMES: Mutex<Times> = Mutex::new(Times::new());

fn frames() -> &'static Arc<SharedFrame> {
    FRAMES.get_or_init(SharedFrame::new)
}

/// Render-callback and new-frame timestamps since the last stats reset.
struct Times {
    last_cb: Option<Instant>,
    last_present: Option<Instant>,
    cb_ms: Vec<f32>,
    present_ms: Vec<f32>,
    since: Option<Instant>,
    produced_at_reset: u64,
}

impl Times {
    const fn new() -> Self {
        Self {
            last_cb: None,
            last_present: None,
            cb_ms: Vec::new(),
            present_ms: Vec::new(),
            since: None,
            produced_at_reset: 0,
        }
    }
}

#[repr(C)]
pub struct Stats {
    pub seconds: f64,
    pub produced: u64,
    pub presented: u64,
    pub callbacks: u64,
    pub present_fps: f64,
    pub present_p50_ms: f32,
    pub present_p95_ms: f32,
    pub present_p99_ms: f32,
    pub present_max_ms: f32,
    pub callback_p95_ms: f32,
    pub callback_max_ms: f32,
}

fn pct(sorted: &[f32], p: f32) -> f32 {
    if sorted.is_empty() {
        return 0.0;
    }
    sorted[(((sorted.len() - 1) as f32) * p).round() as usize]
}

/// Start the synthetic 1080p60 source. `jitter != 0` delivers frames in the bursty
/// pattern measured from the Xbox on 2026-11-16 (short and long gaps alternating)
/// while keeping their timestamps even, which is what `take_due` exists to smooth.
#[unsafe(no_mangle)]
pub extern "C" fn kite_spike_start(jitter: i32) {
    if STARTED.swap(true, Ordering::AcqRel) {
        return;
    }
    let sink = frames().clone();
    std::thread::spawn(move || {
        let (w, h) = (W as usize, H as usize);
        let base_y: Vec<u8> = (0..w * h).map(|i| 16 + ((i % w) * 180 / w) as u8).collect();
        let start = Instant::now();
        for n in 0u64.. {
            let mut due = start + Duration::from_micros(16_667 * n);
            if jitter != 0 && n % 2 == 1 {
                due += Duration::from_millis(10); // gaps of ~26.7 ms and ~6.7 ms
            }
            // Sleep most of the way, spin the rest: the source must not be the jitter.
            if let Some(d) = due.checked_duration_since(Instant::now()) {
                if d > Duration::from_millis(2) {
                    std::thread::sleep(d - Duration::from_millis(2));
                }
                while Instant::now() < due {
                    std::hint::spin_loop();
                }
            }
            let mut y = base_y.clone();
            let x = (n as usize * 8) % (w - 16); // bar moves 8 px a frame: judder is visible
            for row in y.chunks_exact_mut(w) {
                row[x..x + 16].fill(235);
            }
            sink.put(DecodedFrame {
                width: W,
                height: H,
                pts_micros: n * 16_667,
                pixels: FramePixels::Cpu {
                    format: PixelFormat::I420,
                    planes: vec![y, vec![110; w * h / 4], vec![150; w * h / 4]],
                    strides: vec![w, w / 2, w / 2],
                },
            });
            PRODUCED.fetch_add(1, Ordering::Relaxed);
        }
    });
}

struct Gl {
    gl: glow::Context,
    program: glow::Program,
    vao: glow::VertexArray,
    tex: [glow::Texture; 3],
    dims: Option<(u32, u32)>,
}

thread_local! {
    static GL: RefCell<Option<Gl>> = const { RefCell::new(None) };
}

// Same shader as src/rtc/media/render_gtk.rs, with the header chosen at run time:
// Avalonia on Windows gives an OpenGL ES context (ANGLE), on Linux desktop GL.
const VS: &str = r#"
    out vec2 v_uv;
    void main() {
        vec2 p = vec2(float((gl_VertexID << 1) & 2), float(gl_VertexID & 2));
        v_uv = vec2(p.x, 1.0 - p.y);
        gl_Position = vec4(p * 2.0 - 1.0, 0.0, 1.0);
    }"#;
const FS: &str = r#"
    in vec2 v_uv;
    out vec4 FragColor;
    uniform sampler2D y_tex;
    uniform sampler2D u_tex;
    uniform sampler2D v_tex;
    void main() {
        float y = (texture(y_tex, v_uv).r - 0.0627) * 1.1644;
        float u = texture(u_tex, v_uv).r - 0.5;
        float v = texture(v_tex, v_uv).r - 0.5;
        vec3 rgb = vec3(y + 1.7927 * v, y - 0.2132 * u - 0.5329 * v, y + 2.1124 * u);
        FragColor = vec4(clamp(rgb, 0.0, 1.0), 1.0);
    }"#;

unsafe fn build(gl: glow::Context) -> Result<Gl, String> {
    unsafe {
        let version = gl.get_parameter_string(glow::VERSION);
        let renderer = gl.get_parameter_string(glow::RENDERER);
        let glsl = gl.get_parameter_string(glow::SHADING_LANGUAGE_VERSION);
        eprintln!("[spike] GL_VERSION={version} | GL_RENDERER={renderer} | GLSL={glsl}");
        let header = if gl.version().is_embedded {
            "#version 300 es\nprecision highp float;\n"
        } else {
            "#version 330 core\n"
        };
        let program = gl.create_program()?;
        for (kind, src) in [(glow::VERTEX_SHADER, VS), (glow::FRAGMENT_SHADER, FS)] {
            let sh = gl.create_shader(kind)?;
            gl.shader_source(sh, &format!("{header}{src}"));
            gl.compile_shader(sh);
            if !gl.get_shader_compile_status(sh) {
                return Err(format!("shader: {}", gl.get_shader_info_log(sh)));
            }
            gl.attach_shader(program, sh);
        }
        gl.link_program(program);
        if !gl.get_program_link_status(program) {
            return Err(format!("link: {}", gl.get_program_info_log(program)));
        }
        gl.use_program(Some(program));
        let vao = gl.create_vertex_array()?;
        let mut tex = Vec::new();
        for (i, name) in ["y_tex", "u_tex", "v_tex"].iter().enumerate() {
            let t = gl.create_texture()?;
            gl.active_texture(glow::TEXTURE0 + i as u32);
            gl.bind_texture(glow::TEXTURE_2D, Some(t));
            for (k, v) in [
                (glow::TEXTURE_MIN_FILTER, glow::LINEAR),
                (glow::TEXTURE_MAG_FILTER, glow::LINEAR),
                (glow::TEXTURE_WRAP_S, glow::CLAMP_TO_EDGE),
                (glow::TEXTURE_WRAP_T, glow::CLAMP_TO_EDGE),
            ] {
                gl.tex_parameter_i32(glow::TEXTURE_2D, k, v as i32);
            }
            gl.uniform_1_i32(gl.get_uniform_location(program, name).as_ref(), i as i32);
            tex.push(t);
        }
        Ok(Gl {
            gl,
            program,
            vao,
            tex: [tex[0], tex[1], tex[2]],
            dims: None,
        })
    }
}

/// Call with the control's GL context current. `loader` resolves GL entry points.
/// Returns 0 on success.
///
/// # Safety
/// `loader` must be a valid GL proc-address function for the current context.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn kite_spike_gl_init(
    loader: unsafe extern "C" fn(*const c_char) -> *const c_void,
) -> i32 {
    let gl = unsafe {
        glow::Context::from_loader_function(|s| {
            CString::new(s).map_or(std::ptr::null(), |c| loader(c.as_ptr()))
        })
    };
    match unsafe { build(gl) } {
        Ok(state) => {
            GL.with(|g| *g.borrow_mut() = Some(state));
            0
        }
        Err(e) => {
            eprintln!("[spike] gl init failed: {e}");
            1
        }
    }
}

/// Draw the frame that is due (or the previous one again) into `fbo`, letterboxed
/// into `w` x `h` device pixels. Call with the control's GL context current.
#[unsafe(no_mangle)]
pub extern "C" fn kite_spike_render(fbo: u32, w: i32, h: i32) {
    let now = Instant::now();
    let frame = frames().take_due(now);
    {
        let mut t = TIMES.lock().unwrap();
        if let Some(prev) = t.last_cb.replace(now) {
            let gap = (now - prev).as_secs_f32() * 1000.0;
            if gap > 30.0 {
                let at = t.since.map_or(0.0, |s| s.elapsed().as_secs_f32());
                eprintln!("[spike] HITCH: {gap:.1} ms between render callbacks at t={at:.2}s");
            }
            t.cb_ms.push(gap);
        }
        if frame.is_some()
            && let Some(prev) = t.last_present.replace(now)
        {
            t.present_ms.push((now - prev).as_secs_f32() * 1000.0);
        }
        t.since.get_or_insert(now);
    }
    GL.with(|g| {
        let mut g = g.borrow_mut();
        let Some(st) = g.as_mut() else { return };
        // SAFETY: the caller made the context `st` was built with current.
        unsafe {
            let gl = &st.gl;
            gl.bind_framebuffer(
                glow::FRAMEBUFFER,
                NonZeroU32::new(fbo).map(glow::NativeFramebuffer),
            );
            gl.pixel_store_i32(glow::UNPACK_ALIGNMENT, 1);
            if let Some(f) = &frame {
                let FramePixels::Cpu { planes, .. } = &f.pixels;
                let realloc = st.dims != Some((f.width, f.height));
                st.dims = Some((f.width, f.height));
                let (cw, ch) = (f.width / 2, f.height / 2);
                let sizes = [(f.width, f.height), (cw, ch), (cw, ch)];
                for i in 0..3 {
                    let (pw, ph) = (sizes[i].0 as i32, sizes[i].1 as i32);
                    gl.active_texture(glow::TEXTURE0 + i as u32);
                    gl.bind_texture(glow::TEXTURE_2D, Some(st.tex[i]));
                    let px = glow::PixelUnpackData::Slice(Some(&planes[i]));
                    if realloc {
                        gl.tex_image_2d(
                            glow::TEXTURE_2D,
                            0,
                            glow::R8 as i32,
                            pw,
                            ph,
                            0,
                            glow::RED,
                            glow::UNSIGNED_BYTE,
                            px,
                        );
                    } else {
                        gl.tex_sub_image_2d(
                            glow::TEXTURE_2D,
                            0,
                            0,
                            0,
                            pw,
                            ph,
                            glow::RED,
                            glow::UNSIGNED_BYTE,
                            px,
                        );
                    }
                }
            }
            gl.viewport(0, 0, w, h);
            gl.clear_color(0.0, 0.0, 0.0, 1.0);
            gl.clear(glow::COLOR_BUFFER_BIT);
            let Some((fw, fh)) = st.dims else { return };
            // Letterbox: largest fw:fh rectangle centred in w x h.
            let scale = (w as f32 / fw as f32).min(h as f32 / fh as f32);
            let (vw, vh) = ((fw as f32 * scale) as i32, (fh as f32 * scale) as i32);
            gl.viewport((w - vw) / 2, (h - vh) / 2, vw, vh);
            gl.use_program(Some(st.program));
            gl.bind_vertex_array(Some(st.vao));
            for i in 0..3 {
                gl.active_texture(glow::TEXTURE0 + i as u32);
                gl.bind_texture(glow::TEXTURE_2D, Some(st.tex[i]));
            }
            gl.draw_arrays(glow::TRIANGLES, 0, 3);
        }
    });
}

#[unsafe(no_mangle)]
pub extern "C" fn kite_spike_gl_deinit() {
    GL.with(|g| *g.borrow_mut() = None);
}

/// Fill `out` with the numbers since the last reset; `reset != 0` starts a new window.
///
/// # Safety
/// `out` must point to a writable `Stats`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn kite_spike_stats(out: *mut Stats, reset: i32) {
    let mut t = TIMES.lock().unwrap();
    let produced_now = PRODUCED.load(Ordering::Relaxed);
    let seconds = t.since.map_or(0.0, |s| s.elapsed().as_secs_f64());
    let mut p = t.present_ms.clone();
    let mut c = t.cb_ms.clone();
    p.sort_by(f32::total_cmp);
    c.sort_by(f32::total_cmp);
    let stats = Stats {
        seconds,
        produced: produced_now - t.produced_at_reset,
        presented: p.len() as u64,
        callbacks: c.len() as u64,
        present_fps: if seconds > 0.0 {
            p.len() as f64 / seconds
        } else {
            0.0
        },
        present_p50_ms: pct(&p, 0.50),
        present_p95_ms: pct(&p, 0.95),
        present_p99_ms: pct(&p, 0.99),
        present_max_ms: p.last().copied().unwrap_or(0.0),
        callback_p95_ms: pct(&c, 0.95),
        callback_max_ms: c.last().copied().unwrap_or(0.0),
    };
    unsafe { out.write(stats) };
    if reset != 0 {
        *t = Times::new();
        t.produced_at_reset = produced_now;
    }
}
