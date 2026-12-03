//! H.264 (Annex-B) decoder over ffmpeg-the-third, emitting CPU-side frames.
//!
//! On Windows it decodes on the GPU through D3D11VA and copies each frame back as
//! NV12 (spike 2 of Phase 0). Elsewhere it tries CUDA (NVDEC) the same way, but only
//! once the host has called [`allow_hardware_decode`]. Otherwise, or when the device
//! is unavailable, it decodes in software to I420. `KITE_HW_DECODE=0` forces
//! software. VA-API and zero-copy output are later work.

use std::ptr;
use std::sync::atomic::{AtomicBool, Ordering};

use ffmpeg::ffi;
use ffmpeg::format::Pixel;
use ffmpeg_the_third as ffmpeg;

use crate::rtc::media::{AccessUnit, DecodedFrame, FramePixels, PixelFormat, VideoDecoder};
use crate::rtc::{Result, RtcError};

/// This platform's hardware device, its surface format, and its name for logs.
#[cfg(windows)]
const HW: (ffi::AVHWDeviceType, ffi::AVPixelFormat, &str) = (
    ffi::AVHWDeviceType::D3D11VA,
    ffi::AVPixelFormat::D3D11,
    "D3D11VA",
);
#[cfg(not(windows))]
const HW: (ffi::AVHWDeviceType, ffi::AVPixelFormat, &str) =
    (ffi::AVHWDeviceType::CUDA, ffi::AVPixelFormat::CUDA, "CUDA");

/// The host draws NV12, so hardware decode may be tried off Windows.
// shortcut: process-wide flag because the 1.x GTK renderer draws I420 only and
// shares this decoder; drop it with the Tauri app in Phase 5.
static NV12_HOST: AtomicBool = AtomicBool::new(false);

/// Let decoders created from now on use the GPU off Windows (Windows always may).
/// Only a host whose renderer draws NV12 may call this.
pub fn allow_hardware_decode() {
    NV12_HOST.store(true, Ordering::Relaxed);
}

pub struct FfmpegDecoder {
    decoder: ffmpeg::decoder::Video,
    /// A hardware device is attached; frames may still come back in software.
    hardware: bool,
    /// Fell back to software mid-stream: it shows nothing until a keyframe.
    wants_keyframe: bool,
}

/// Take the hardware surface format when the decoder offers it, else its default
/// (software) choice.
unsafe extern "C" fn get_format(
    ctx: *mut ffi::AVCodecContext,
    fmts: *const ffi::AVPixelFormat,
) -> ffi::AVPixelFormat {
    // SAFETY: FFmpeg passes a list ending in AV_PIX_FMT_NONE and its own context.
    unsafe {
        let mut p = fmts;
        while *p != ffi::AVPixelFormat::NONE {
            if *p == HW.1 {
                return *p;
            }
            p = p.add(1);
        }
        tracing::warn!(
            "video decode: {} not offered for this stream, software",
            HW.2
        );
        ffi::avcodec_default_get_format(ctx, fmts)
    }
}

impl FfmpegDecoder {
    /// Build an H.264 decoder: hardware on Windows, or where the host allowed it,
    /// unless `KITE_HW_DECODE=0`; software otherwise or when the hardware one
    /// cannot be opened.
    pub fn new_h264() -> Result<Self> {
        let want = (cfg!(windows) || NV12_HOST.load(Ordering::Relaxed))
            && std::env::var("KITE_HW_DECODE").as_deref() != Ok("0");
        Self::with_hardware(want)
    }

    fn with_hardware(want: bool) -> Result<Self> {
        if want {
            match Self::open(true) {
                Ok(dec) => {
                    tracing::info!("video decode: {}", HW.2);
                    return Ok(dec);
                }
                Err(e) => tracing::warn!("video decode: no {} ({e}), software", HW.2),
            }
        } else {
            tracing::info!("video decode: software");
        }
        Self::open(false)
    }

    fn open(hardware: bool) -> Result<Self> {
        ffmpeg::init().map_err(|e| RtcError::Decode(format!("ffmpeg init: {e}")))?;
        let codec = ffmpeg::decoder::find(ffmpeg::codec::Id::H264)
            .ok_or_else(|| RtcError::Decode("no H264 decoder in this ffmpeg build".into()))?;
        let mut ctx = ffmpeg::codec::context::Context::new_with_codec(codec);
        if hardware {
            let mut dev: *mut ffi::AVBufferRef = ptr::null_mut();
            // SAFETY: `ctx` is freshly allocated and not yet opened; it takes the
            // device reference and frees it with itself.
            unsafe {
                let r =
                    ffi::av_hwdevice_ctx_create(&mut dev, HW.0, ptr::null(), ptr::null_mut(), 0);
                if r < 0 {
                    return Err(RtcError::Decode(format!("{} device: error {r}", HW.2)));
                }
                (*ctx.as_mut_ptr()).hw_device_ctx = dev;
                (*ctx.as_mut_ptr()).get_format = Some(get_format);
            }
        }
        let decoder = ctx
            .decoder()
            .video()
            .map_err(|e| RtcError::Decode(format!("open H264 decoder: {e}")))?;
        Ok(Self {
            decoder,
            hardware,
            wants_keyframe: false,
        })
    }

    /// Whether the stream needs a keyframe to show anything again; true once
    /// per mid-stream fallback.
    pub fn take_keyframe_request(&mut self) -> bool {
        std::mem::take(&mut self.wants_keyframe)
    }
}

impl VideoDecoder for FfmpegDecoder {
    fn feed(&mut self, au: AccessUnit<'_>) -> Result<()> {
        let mut packet = ffmpeg::codec::packet::Packet::copy(au.data);
        // Carry the RTP-derived timestamp so decoded frames keep their PTS
        // (needed for A/V sync in Phase 5; without it every frame reads 0µs).
        packet.set_pts(Some(au.pts_micros as i64));
        // TODO(phase-3 hardening): distinguish EAGAIN ("need more data", normal
        // before the first keyframe) from fatal errors (AVERROR_INVALIDDATA, etc.)
        // and surface the latter as Err(RtcError::Decode(..)). Mirrors the spike's
        // tolerant pattern for now.
        let _ = self.decoder.send_packet(&packet);
        Ok(())
    }

    fn poll(&mut self) -> Option<DecodedFrame> {
        let mut frame = ffmpeg::frame::Video::empty();
        self.decoder.receive_frame(&mut frame).ok()?;
        if frame.format() == Pixel::from(HW.1) {
            let mut cpu = ffmpeg::frame::Video::empty();
            // SAFETY: both are valid AVFrames, and `frame` holds a hardware surface.
            let r = unsafe { ffi::av_hwframe_transfer_data(cpu.as_mut_ptr(), frame.as_ptr(), 0) };
            if r < 0 {
                // The GPU went away (driver reset, device removed). Go on in
                // software, from the next keyframe. Tried once: if software will
                // not open either, the media watchdog ends the session.
                if self.hardware {
                    self.hardware = false;
                    tracing::warn!("video decode: {} readback failed ({r}), software", HW.2);
                    match Self::open(false) {
                        Ok(sw) => {
                            *self = sw;
                            self.wants_keyframe = true;
                        }
                        Err(e) => tracing::warn!("video decode: no software decoder: {e}"),
                    }
                }
                return None;
            }
            cpu.set_pts(frame.pts());
            frame = cpu;
        }
        to_decoded(&frame)
    }
}

/// Copy an NV12 or YUV420P frame into a tightly packed `DecodedFrame`; `None`
/// for any other format.
fn to_decoded(frame: &ffmpeg::frame::Video) -> Option<DecodedFrame> {
    let (w, h) = (frame.width() as usize, frame.height() as usize);
    let (cw, ch) = (w.div_ceil(2), h.div_ceil(2));
    let (format, planes, strides) = match frame.format() {
        Pixel::NV12 => (
            PixelFormat::Nv12,
            vec![pack_plane(frame, 0, w, h), pack_plane(frame, 1, cw * 2, ch)],
            vec![w, cw * 2],
        ),
        Pixel::YUV420P | Pixel::YUVJ420P => (
            PixelFormat::I420,
            vec![
                pack_plane(frame, 0, w, h),
                pack_plane(frame, 1, cw, ch),
                pack_plane(frame, 2, cw, ch),
            ],
            vec![w, cw, cw],
        ),
        _ => return None,
    };
    Some(DecodedFrame {
        width: frame.width(),
        height: frame.height(),
        pts_micros: frame.pts().unwrap_or(0).max(0) as u64,
        pixels: FramePixels::Cpu {
            format,
            planes,
            strides,
        },
    })
}

/// Copy one plane row-by-row, stripping ffmpeg's stride padding.
fn pack_plane(frame: &ffmpeg::frame::Video, plane: usize, width: usize, height: usize) -> Vec<u8> {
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
    use crate::rtc::media::{AccessUnit, FramePixels, PixelFormat, VideoDecoder};

    /// Split a raw Annex-B stream into access units on 4-byte start codes.
    fn annexb_aus(buf: &[u8]) -> Vec<Vec<u8>> {
        let sc = [0u8, 0, 0, 1];
        let mut starts: Vec<usize> = buf
            .windows(4)
            .enumerate()
            .filter(|(_, w)| *w == sc)
            .map(|(i, _)| i)
            .collect();
        starts.push(buf.len());
        starts
            .windows(2)
            .map(|w| buf[w[0]..w[1]].to_vec())
            .collect()
    }

    /// First decoded frame of the 320x240 fixture.
    fn first_frame(mut dec: FfmpegDecoder) -> crate::rtc::media::DecodedFrame {
        let path =
            std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("tests/fixtures/test_h264.h264");
        let raw = std::fs::read(path).expect("fixture present");
        for au in annexb_aus(&raw) {
            dec.feed(AccessUnit {
                data: &au,
                pts_micros: 0,
                keyframe: false,
            })
            .unwrap();
            if let Some(f) = dec.poll() {
                return f;
            }
        }
        panic!("decoded no frame");
    }

    #[test]
    fn software_decode_gives_i420() {
        let f = first_frame(FfmpegDecoder::with_hardware(false).expect("decoder"));
        assert_eq!((f.width, f.height), (320, 240));
        let FramePixels::Cpu {
            format,
            planes,
            strides,
        } = f.pixels;
        assert_eq!(format, PixelFormat::I420);
        assert_eq!(strides, vec![320, 160, 160]);
        let sizes: Vec<usize> = planes.iter().map(Vec::len).collect();
        assert_eq!(sizes, vec![320 * 240, 160 * 120, 160 * 120]);
    }

    /// Needs a GPU with H.264 decode: every Windows machine Kite targets has one;
    /// elsewhere an NVIDIA GPU (CI has none), so run it with `--ignored`.
    #[cfg_attr(not(windows), ignore = "needs an NVIDIA GPU")]
    #[test]
    fn hardware_decode_gives_nv12() {
        let dec = FfmpegDecoder::with_hardware(true).expect("decoder");
        assert!(dec.hardware, "{} device", HW.2);
        let f = first_frame(dec);
        assert_eq!((f.width, f.height), (320, 240));
        let FramePixels::Cpu {
            format,
            planes,
            strides,
        } = f.pixels;
        assert_eq!(format, PixelFormat::Nv12);
        assert_eq!(strides, vec![320, 320]);
        let sizes: Vec<usize> = planes.iter().map(Vec::len).collect();
        assert_eq!(
            sizes,
            vec![320 * 240, 320 * 120],
            "Y, then U and V interleaved"
        );
    }
}
