//! THROWAWAY Phase 0 spike 2: H.264 decode through D3D11VA with the frame copied back
//! to CPU memory (NV12), falling back to software (I420) when the device or the
//! format is not available. Follows FFmpeg's doc/examples/hw_decode.c.

use std::ptr;

use ffmpeg::ffi;
use ffmpeg::format::Pixel;
use ffmpeg_the_third as ffmpeg;

use crate::rtc::media::{DecodedFrame, FramePixels, PixelFormat};

pub struct HwDecoder {
    decoder: ffmpeg::decoder::Video,
    /// True when a D3D11VA device was created (frames may still fall back per stream).
    pub device: bool,
    logged: bool,
}

unsafe extern "C" fn get_format(
    ctx: *mut ffi::AVCodecContext,
    fmts: *const ffi::AVPixelFormat,
) -> ffi::AVPixelFormat {
    unsafe {
        let mut p = fmts;
        while *p != ffi::AVPixelFormat::NONE {
            if *p == ffi::AVPixelFormat::D3D11 {
                return *p;
            }
            p = p.add(1);
        }
        eprintln!("[spike] decoder did not offer AV_PIX_FMT_D3D11: software decode");
        ffi::avcodec_default_get_format(ctx, fmts)
    }
}

impl HwDecoder {
    pub fn new_h264() -> Result<Self, String> {
        ffmpeg::init().map_err(|e| format!("ffmpeg init: {e}"))?;
        let codec = ffmpeg::decoder::find(ffmpeg::codec::Id::H264).ok_or("no H264 decoder")?;
        let mut ctx = ffmpeg::codec::context::Context::new_with_codec(codec);
        let mut device = false;
        // SAFETY: `ctx` is a freshly allocated, unopened codec context; the device
        // reference is handed to it and freed with it.
        unsafe {
            let mut dev: *mut ffi::AVBufferRef = ptr::null_mut();
            let r = ffi::av_hwdevice_ctx_create(
                &mut dev,
                ffi::AVHWDeviceType::D3D11VA,
                ptr::null(),
                ptr::null_mut(),
                0,
            );
            if r >= 0 {
                (*ctx.as_mut_ptr()).hw_device_ctx = dev;
                (*ctx.as_mut_ptr()).get_format = Some(get_format);
                device = true;
            } else {
                eprintln!("[spike] no D3D11VA device (error {r}): software decode");
            }
        }
        let decoder = ctx.decoder().video().map_err(|e| format!("open: {e}"))?;
        Ok(Self { decoder, device, logged: false })
    }

    pub fn feed(&mut self, data: &[u8], pts_micros: u64) {
        let mut packet = ffmpeg::codec::packet::Packet::copy(data);
        packet.set_pts(Some(pts_micros as i64));
        let _ = self.decoder.send_packet(&packet);
    }

    pub fn poll(&mut self) -> Option<DecodedFrame> {
        let mut frame = ffmpeg::frame::Video::empty();
        self.decoder.receive_frame(&mut frame).ok()?;
        let hw = frame.format() == Pixel::D3D11;
        let frame = if hw {
            let mut sw = ffmpeg::frame::Video::empty();
            // SAFETY: both are valid AVFrames; `frame` holds a D3D11 hardware surface.
            let r = unsafe { ffi::av_hwframe_transfer_data(sw.as_mut_ptr(), frame.as_ptr(), 0) };
            if r < 0 {
                eprintln!("[spike] av_hwframe_transfer_data failed: {r}");
                return None;
            }
            sw.set_pts(frame.pts());
            sw
        } else {
            frame
        };
        if !self.logged {
            self.logged = true;
            eprintln!(
                "[spike] decode path: {} -> {:?} {}x{}",
                if hw { "D3D11VA (hardware)" } else { "software" },
                frame.format(),
                frame.width(),
                frame.height()
            );
        }
        let (w, h) = (frame.width() as usize, frame.height() as usize);
        let (cw, ch) = (w.div_ceil(2), h.div_ceil(2));
        let (format, planes, strides) = match frame.format() {
            Pixel::NV12 => (
                PixelFormat::Nv12,
                vec![pack(&frame, 0, w, h), pack(&frame, 1, cw * 2, ch)],
                vec![w, cw * 2],
            ),
            Pixel::YUV420P | Pixel::YUVJ420P => (
                PixelFormat::I420,
                vec![pack(&frame, 0, w, h), pack(&frame, 1, cw, ch), pack(&frame, 2, cw, ch)],
                vec![w, cw, cw],
            ),
            other => {
                eprintln!("[spike] unsupported pixel format {other:?}");
                return None;
            }
        };
        Some(DecodedFrame {
            width: w as u32,
            height: h as u32,
            pts_micros: frame.pts().unwrap_or(0).max(0) as u64,
            pixels: FramePixels::Cpu { format, planes, strides },
        })
    }
}

/// Copy one plane row by row, stripping the stride padding.
fn pack(frame: &ffmpeg::frame::Video, plane: usize, width: usize, height: usize) -> Vec<u8> {
    let stride = frame.stride(plane);
    let data = frame.data(plane);
    let mut out = Vec::with_capacity(width * height);
    for row in 0..height {
        out.extend_from_slice(&data[row * stride..row * stride + width]);
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn fixture_decodes_through_d3d11va() {
        let raw = std::fs::read(concat!(
            env!("CARGO_MANIFEST_DIR"),
            "/../../tests/fixtures/test_h264.h264"
        ))
        .unwrap();
        let sc = [0u8, 0, 0, 1];
        let mut starts: Vec<usize> =
            raw.windows(4).enumerate().filter(|(_, w)| *w == sc).map(|(i, _)| i).collect();
        starts.push(raw.len());
        let mut dec = HwDecoder::new_h264().unwrap();
        let mut frames = Vec::new();
        for w in starts.windows(2) {
            dec.feed(&raw[w[0]..w[1]], 0);
            while let Some(f) = dec.poll() {
                frames.push(f);
            }
        }
        eprintln!("[spike] device={} frames={}", dec.device, frames.len());
        let f = frames.first().expect("at least one frame");
        assert_eq!((f.width, f.height), (320, 240));
        let FramePixels::Cpu { format, planes, .. } = &f.pixels;
        if cfg!(windows) {
            assert!(dec.device, "D3D11VA device");
            assert_eq!(*format, PixelFormat::Nv12, "hardware path yields NV12");
            assert_eq!(planes[1].len(), 320 * 120);
        }
    }
}
