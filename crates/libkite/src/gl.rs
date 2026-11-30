//! Draws the video into an OpenGL context the host owns (the libmpv model): the
//! host's video control calls in with its context current, and the frame is uploaded
//! and drawn here, so no pixel crosses the C ABI.
//!
//! Works on desktop GL 3.3 and on GLES 3.0, which is what Avalonia gives on Windows
//! through ANGLE. Proven in the Phase 0 spike, from which this is ported.

use std::num::NonZeroU32;

use glow::HasContext as _;
use kite_core::rtc::media::{DecodedFrame, FramePixels, PixelFormat};

// A full-screen triangle from the vertex index: no vertex buffer.
const VERTEX: &str = r#"
    out vec2 v_uv;
    void main() {
        vec2 p = vec2(float((gl_VertexID << 1) & 2), float(gl_VertexID & 2));
        v_uv = vec2(p.x, 1.0 - p.y);
        gl_Position = vec4(p * 2.0 - 1.0, 0.0, 1.0);
    }"#;
// BT.709, limited range: what the console sends.
const FRAGMENT: &str = r#"
    in vec2 v_uv;
    out vec4 color;
    uniform sampler2D y_tex;
    uniform sampler2D u_tex;
    uniform sampler2D v_tex;
    // NV12: U and V share u_tex, as its red and green.
    uniform bool nv12;
    void main() {
        float y = (texture(y_tex, v_uv).r - 0.0627) * 1.1644;
        vec2 uv = nv12 ? texture(u_tex, v_uv).rg
                       : vec2(texture(u_tex, v_uv).r, texture(v_tex, v_uv).r);
        float u = uv.x - 0.5020;
        float v = uv.y - 0.5020;
        vec3 rgb = vec3(y + 1.7927 * v, y - 0.2132 * u - 0.5329 * v, y + 2.1124 * u);
        color = vec4(clamp(rgb, 0.0, 1.0), 1.0);
    }"#;

/// One plane to upload: (width, height, bytes per texel, bytes).
type Plane<'a> = (u32, u32, u32, &'a [u8]);

/// The planes of an I420 (Y, U, V) or NV12 (Y, UV) frame, or `None` if the frame
/// is neither or a plane is shorter than its size says. GL reads exactly
/// width x height x texel bytes from each, so a short plane must never reach it.
fn frame_planes(frame: &DecodedFrame) -> Option<Vec<Plane<'_>>> {
    let FramePixels::Cpu { format, planes, .. } = &frame.pixels;
    let (chroma_w, chroma_h) = (frame.width.div_ceil(2), frame.height.div_ceil(2));
    let sized = match (format, planes.as_slice()) {
        (PixelFormat::I420, [y, u, v]) => vec![
            (frame.width, frame.height, 1, y.as_slice()),
            (chroma_w, chroma_h, 1, u.as_slice()),
            (chroma_w, chroma_h, 1, v.as_slice()),
        ],
        (PixelFormat::Nv12, [y, uv]) => vec![
            (frame.width, frame.height, 1, y.as_slice()),
            (chroma_w, chroma_h, 2, uv.as_slice()),
        ],
        _ => return None,
    };
    sized
        .iter()
        .all(|(w, h, texel, bytes)| {
            *w > 0 && *h > 0 && bytes.len() >= *w as usize * *h as usize * *texel as usize
        })
        .then_some(sized)
}

/// Where a `frame`-sized picture goes in a `target`-sized area, keeping its shape:
/// (x, y, width, height), centred, with bars on the sides or top and bottom.
fn fit(target: (i32, i32), frame: (u32, u32)) -> (i32, i32, i32, i32) {
    let scale = (target.0 as f32 / frame.0 as f32).min(target.1 as f32 / frame.1 as f32);
    let (w, h) = (
        (frame.0 as f32 * scale).round() as i32,
        (frame.1 as f32 * scale).round() as i32,
    );
    ((target.0 - w) / 2, (target.1 - h) / 2, w, h)
}

pub(crate) struct Renderer {
    gl: glow::Context,
    program: glow::Program,
    vao: glow::VertexArray,
    textures: [glow::Texture; 3],
    nv12: Option<glow::UniformLocation>,
    /// Size of the picture held in the textures, and whether they hold NV12.
    /// `None`: nothing to show.
    picture: Option<(u32, u32, bool)>,
}

impl Renderer {
    /// # Safety
    /// `gl` must wrap the context that is current on this thread.
    pub(crate) unsafe fn new(gl: glow::Context) -> Result<Self, String> {
        // SAFETY: the caller's context is current; every call below is plain GL on it.
        unsafe {
            let header = if gl.version().is_embedded {
                "#version 300 es\nprecision highp float;\n"
            } else {
                "#version 330 core\n"
            };
            let program = gl.create_program()?;
            for (kind, source) in [
                (glow::VERTEX_SHADER, VERTEX),
                (glow::FRAGMENT_SHADER, FRAGMENT),
            ] {
                let shader = match gl.create_shader(kind) {
                    Ok(shader) => shader,
                    Err(e) => {
                        gl.delete_program(program);
                        return Err(e);
                    }
                };
                gl.shader_source(shader, &format!("{header}{source}"));
                gl.compile_shader(shader);
                let compiled = gl.get_shader_compile_status(shader);
                let log = gl.get_shader_info_log(shader);
                gl.attach_shader(program, shader);
                // Flagged for deletion; freed with the program.
                gl.delete_shader(shader);
                if !compiled {
                    gl.delete_program(program);
                    return Err(format!("video shader did not compile: {log}"));
                }
            }
            gl.link_program(program);
            if !gl.get_program_link_status(program) {
                let log = gl.get_program_info_log(program);
                gl.delete_program(program);
                return Err(format!("video shader did not link: {log}"));
            }
            gl.use_program(Some(program));
            let mut textures = Vec::with_capacity(3);
            // On failure, free what was made: the context may well live on.
            let undo = |gl: &glow::Context, vao, textures: &[glow::Texture], e: String| {
                for texture in textures {
                    gl.delete_texture(*texture);
                }
                if let Some(vao) = vao {
                    gl.delete_vertex_array(vao);
                }
                gl.delete_program(program);
                e
            };
            let vao = gl
                .create_vertex_array()
                .map_err(|e| undo(&gl, None, &textures, e))?;
            for (unit, name) in ["y_tex", "u_tex", "v_tex"].into_iter().enumerate() {
                let texture = gl
                    .create_texture()
                    .map_err(|e| undo(&gl, Some(vao), &textures, e))?;
                gl.active_texture(glow::TEXTURE0 + unit as u32);
                gl.bind_texture(glow::TEXTURE_2D, Some(texture));
                for (key, value) in [
                    (glow::TEXTURE_MIN_FILTER, glow::LINEAR),
                    (glow::TEXTURE_MAG_FILTER, glow::LINEAR),
                    (glow::TEXTURE_WRAP_S, glow::CLAMP_TO_EDGE),
                    (glow::TEXTURE_WRAP_T, glow::CLAMP_TO_EDGE),
                ] {
                    gl.tex_parameter_i32(glow::TEXTURE_2D, key, value as i32);
                }
                gl.uniform_1_i32(gl.get_uniform_location(program, name).as_ref(), unit as i32);
                textures.push(texture);
            }
            let nv12 = gl.get_uniform_location(program, "nv12");
            Ok(Self {
                gl,
                program,
                vao,
                nv12,
                textures: [textures[0], textures[1], textures[2]],
                picture: None,
            })
        }
    }

    /// Show black until the next frame: the stream ended or video was turned off.
    pub(crate) fn forget(&mut self) {
        self.picture = None;
    }

    /// Fill a `width` x `height` framebuffer: black, with the picture centred in it.
    /// `frame` replaces the picture; without one the last picture is drawn again.
    ///
    /// # Safety
    /// The context this renderer was made on must be current on this thread, and
    /// `fbo` must name a framebuffer of that context (0 for the default one). The
    /// state that decides how much GL reads from a plane is set here, not assumed.
    pub(crate) unsafe fn draw(
        &mut self,
        frame: Option<&DecodedFrame>,
        fbo: u32,
        width: i32,
        height: i32,
    ) {
        let gl = &self.gl;
        // SAFETY: the caller's context is current, and each plane is at least as long
        // as the size GL is told to read (`frame_planes` checked it).
        unsafe {
            gl.bind_framebuffer(
                glow::FRAMEBUFFER,
                NonZeroU32::new(fbo).map(glow::NativeFramebuffer),
            );
            if let Some(frame) = frame
                && let Some(planes) = frame_planes(frame)
            {
                let shape = (frame.width, frame.height, planes.len() == 2);
                let resized = self.picture != Some(shape);
                self.picture = Some(shape);
                // Rows are packed tight and read from the slice itself. Anything
                // else left in this state would make GL read past the plane.
                gl.bind_buffer(glow::PIXEL_UNPACK_BUFFER, None);
                gl.pixel_store_i32(glow::UNPACK_ALIGNMENT, 1);
                gl.pixel_store_i32(glow::UNPACK_ROW_LENGTH, 0);
                gl.pixel_store_i32(glow::UNPACK_SKIP_ROWS, 0);
                gl.pixel_store_i32(glow::UNPACK_SKIP_PIXELS, 0);
                for (unit, (w, h, texel, bytes)) in planes.into_iter().enumerate() {
                    let (w, h) = (w as i32, h as i32);
                    let (internal, format) = if texel == 2 {
                        (glow::RG8, glow::RG)
                    } else {
                        (glow::R8, glow::RED)
                    };
                    gl.active_texture(glow::TEXTURE0 + unit as u32);
                    gl.bind_texture(glow::TEXTURE_2D, Some(self.textures[unit]));
                    let pixels = glow::PixelUnpackData::Slice(Some(bytes));
                    if resized {
                        gl.tex_image_2d(
                            glow::TEXTURE_2D,
                            0,
                            internal as i32,
                            w,
                            h,
                            0,
                            format,
                            glow::UNSIGNED_BYTE,
                            pixels,
                        );
                    } else {
                        gl.tex_sub_image_2d(
                            glow::TEXTURE_2D,
                            0,
                            0,
                            0,
                            w,
                            h,
                            format,
                            glow::UNSIGNED_BYTE,
                            pixels,
                        );
                    }
                }
            }
            // Nothing may clip, blend away or discard the picture.
            for switch in [
                glow::SCISSOR_TEST,
                glow::BLEND,
                glow::DEPTH_TEST,
                glow::STENCIL_TEST,
                glow::CULL_FACE,
            ] {
                gl.disable(switch);
            }
            gl.color_mask(true, true, true, true);
            gl.viewport(0, 0, width, height);
            gl.clear_color(0.0, 0.0, 0.0, 1.0);
            gl.clear(glow::COLOR_BUFFER_BIT);
            let Some((picture_w, picture_h, nv12)) = self.picture else {
                return;
            };
            if width <= 0 || height <= 0 {
                return;
            }
            let (x, y, w, h) = fit((width, height), (picture_w, picture_h));
            gl.viewport(x, y, w, h);
            gl.use_program(Some(self.program));
            gl.uniform_1_i32(self.nv12.as_ref(), i32::from(nv12));
            gl.bind_vertex_array(Some(self.vao));
            for (unit, texture) in self.textures.into_iter().enumerate() {
                gl.active_texture(glow::TEXTURE0 + unit as u32);
                gl.bind_texture(glow::TEXTURE_2D, Some(texture));
            }
            gl.draw_arrays(glow::TRIANGLES, 0, 3);
        }
    }

    /// Free the GL objects.
    ///
    /// # Safety
    /// The context this renderer was made on must be current on this thread.
    pub(crate) unsafe fn destroy(self) {
        // SAFETY: the caller's context is current and owns these objects.
        unsafe {
            for texture in self.textures {
                self.gl.delete_texture(texture);
            }
            self.gl.delete_vertex_array(self.vao);
            self.gl.delete_program(self.program);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn frame(width: u32, height: u32, planes: Vec<Vec<u8>>, format: PixelFormat) -> DecodedFrame {
        DecodedFrame {
            width,
            height,
            pts_micros: 0,
            pixels: FramePixels::Cpu {
                format,
                planes,
                strides: Vec::new(),
            },
        }
    }

    #[test]
    fn a_wide_window_gets_bars_at_the_sides_and_a_tall_one_above_and_below() {
        assert_eq!(fit((1920, 1080), (1920, 1080)), (0, 0, 1920, 1080));
        assert_eq!(fit((2560, 1080), (1920, 1080)), (320, 0, 1920, 1080));
        assert_eq!(fit((1280, 1024), (1920, 1080)), (0, 152, 1280, 720));
        assert_eq!(fit((640, 360), (1280, 720)), (0, 0, 640, 360));
    }

    #[test]
    fn odd_sizes_round_the_chroma_planes_up() {
        let f = frame(
            5,
            3,
            vec![vec![0; 15], vec![0; 6], vec![0; 6]],
            PixelFormat::I420,
        );
        let planes = frame_planes(&f).unwrap();
        assert_eq!((planes[0].0, planes[0].1), (5, 3));
        assert_eq!((planes[1].0, planes[1].1), (3, 2));
        assert_eq!((planes[2].0, planes[2].1), (3, 2));
        let f = frame(5, 3, vec![vec![0; 15], vec![0; 12]], PixelFormat::Nv12);
        let planes = frame_planes(&f).unwrap();
        assert_eq!((planes[1].0, planes[1].1, planes[1].2), (3, 2, 2));
    }

    #[test]
    fn a_frame_gl_could_read_past_is_refused() {
        let full = || vec![vec![0; 16], vec![0; 4], vec![0; 4]];
        assert!(frame_planes(&frame(4, 4, full(), PixelFormat::I420)).is_some());
        let mut short_chroma = full();
        short_chroma[2].pop();
        assert!(frame_planes(&frame(4, 4, short_chroma, PixelFormat::I420)).is_none());
        let mut two_planes = full();
        two_planes.pop();
        assert!(frame_planes(&frame(4, 4, two_planes, PixelFormat::I420)).is_none());
        assert!(frame_planes(&frame(4, 4, full(), PixelFormat::Nv12)).is_none());
        assert!(frame_planes(&frame(0, 4, full(), PixelFormat::I420)).is_none());
        assert!(frame_planes(&frame(4, 4, full(), PixelFormat::Rgba)).is_none());

        let nv12 = || vec![vec![0; 16], vec![0; 8]];
        assert!(frame_planes(&frame(4, 4, nv12(), PixelFormat::Nv12)).is_some());
        // One byte per chroma texel is I420-sized: half what NV12 needs.
        let mut short_uv = nv12();
        short_uv[1].truncate(4);
        assert!(frame_planes(&frame(4, 4, short_uv, PixelFormat::Nv12)).is_none());
    }
}
