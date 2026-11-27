//! Software H.264 (Annex-B) decoder adapter over ffmpeg-the-third, emitting
//! CPU-side I420 frames. Ported from the proven Phase-0 spike. HW (VA-API) and
//! zero-copy GPU output are a later phase (co-designed with the renderer).

use ffmpeg_the_third as ffmpeg;

use crate::rtc::media::{AccessUnit, DecodedFrame, FramePixels, PixelFormat, VideoDecoder};
use crate::rtc::{Result, RtcError};

pub struct FfmpegDecoder {
    decoder: ffmpeg::decoder::Video,
    logged: bool,
}

// SPIKE (Kite 2.0 Phase 0, throwaway): pick D3D11 surfaces when the decoder offers them.
#[cfg(windows)]
unsafe extern "C" fn spike_get_format(
    ctx: *mut ffmpeg::ffi::AVCodecContext,
    fmts: *const ffmpeg::ffi::AVPixelFormat,
) -> ffmpeg::ffi::AVPixelFormat {
    use ffmpeg::ffi;
    unsafe {
        let mut p = fmts;
        while *p != ffi::AVPixelFormat::NONE {
            if *p == ffi::AVPixelFormat::D3D11 {
                return *p;
            }
            p = p.add(1);
        }
        tracing::warn!("spike: decoder did not offer AV_PIX_FMT_D3D11, software decode");
        ffi::avcodec_default_get_format(ctx, fmts)
    }
}

impl FfmpegDecoder {
    /// Build a software H.264 decoder.
    pub fn new_h264() -> Result<Self> {
        ffmpeg::init().map_err(|e| RtcError::Decode(format!("ffmpeg init: {e}")))?;
        let codec = ffmpeg::decoder::find(ffmpeg::codec::Id::H264)
            .ok_or_else(|| RtcError::Decode("no H264 decoder in this ffmpeg build".into()))?;
        #[allow(unused_mut)]
        let mut ctx = ffmpeg::codec::context::Context::new_with_codec(codec);
        // SPIKE: D3D11VA hardware decode on Windows unless KITE_SPIKE_SWDEC=1.
        #[cfg(windows)]
        if std::env::var_os("KITE_SPIKE_SWDEC").is_none() {
            use ffmpeg::ffi;
            // SAFETY: `ctx` is unopened; the device reference is owned and freed by it.
            unsafe {
                let mut dev: *mut ffi::AVBufferRef = std::ptr::null_mut();
                let r = ffi::av_hwdevice_ctx_create(
                    &mut dev,
                    ffi::AVHWDeviceType::D3D11VA,
                    std::ptr::null(),
                    std::ptr::null_mut(),
                    0,
                );
                if r >= 0 {
                    (*ctx.as_mut_ptr()).hw_device_ctx = dev;
                    (*ctx.as_mut_ptr()).get_format = Some(spike_get_format);
                } else {
                    tracing::warn!("spike: no D3D11VA device (error {r}), software decode");
                }
            }
        }
        let decoder = ctx
            .decoder()
            .video()
            .map_err(|e| RtcError::Decode(format!("open H264 decoder: {e}")))?;
        Ok(Self {
            decoder,
            logged: false,
        })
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
        // SPIKE (throwaway): show decoder errors instead of swallowing them.
        if let Err(e) = self.decoder.send_packet(&packet) {
            eprintln!("[spike] DECODE send_packet error: {e} (keyframe={} bytes={})", au.keyframe, au.data.len());
        }
        Ok(())
    }

    fn poll(&mut self) -> Option<DecodedFrame> {
        let mut frame = ffmpeg::frame::Video::empty();
        if let Err(e) = self.decoder.receive_frame(&mut frame) {
            if !matches!(e, ffmpeg::Error::Other { .. }) {
                eprintln!("[spike] DECODE receive_frame error: {e}");
            }
            return None;
        }
        // SPIKE: copy a D3D11 surface back to CPU memory (NV12).
        let hw = frame.format() == ffmpeg::format::Pixel::D3D11;
        if hw {
            let mut sw = ffmpeg::frame::Video::empty();
            // SAFETY: both are valid AVFrames; `frame` holds a D3D11 hardware surface.
            let r = unsafe {
                ffmpeg::ffi::av_hwframe_transfer_data(sw.as_mut_ptr(), frame.as_ptr(), 0)
            };
            if r < 0 {
                tracing::warn!("spike: av_hwframe_transfer_data failed: {r}");
                return None;
            }
            sw.set_pts(frame.pts());
            frame = sw;
        }
        if !self.logged {
            self.logged = true;
            tracing::info!(
                "spike: decode path {} -> {:?} {}x{}",
                if hw { "D3D11VA (hardware)" } else { "software" },
                frame.format(),
                frame.width(),
                frame.height()
            );
        }
        if frame.format() == ffmpeg::format::Pixel::NV12 {
            let (w, h) = (frame.width() as usize, frame.height() as usize);
            let (cw, ch) = (w.div_ceil(2), h.div_ceil(2));
            return Some(DecodedFrame {
                width: frame.width(),
                height: frame.height(),
                pts_micros: frame.pts().unwrap_or(0).max(0) as u64,
                pixels: FramePixels::Cpu {
                    format: PixelFormat::Nv12,
                    planes: vec![
                        pack_plane(&frame, 0, w, h),
                        pack_plane(&frame, 1, cw * 2, ch),
                    ],
                    strides: vec![w, cw * 2],
                },
            });
        }
        Some(frame_to_i420(&frame))
    }
}

/// Copy an ffmpeg YUV420P frame into a tightly-packed I420 `DecodedFrame`.
fn frame_to_i420(frame: &ffmpeg::frame::Video) -> DecodedFrame {
    let w = frame.width();
    let h = frame.height();
    let (wu, hu) = (w as usize, h as usize);
    let cw = wu.div_ceil(2);
    let ch = hu.div_ceil(2);

    let y = pack_plane(frame, 0, wu, hu);
    let u = pack_plane(frame, 1, cw, ch);
    let v = pack_plane(frame, 2, cw, ch);

    DecodedFrame {
        width: w,
        height: h,
        pts_micros: frame.pts().unwrap_or(0).max(0) as u64,
        pixels: FramePixels::Cpu {
            format: PixelFormat::I420,
            planes: vec![y, u, v],
            strides: vec![wu, cw, cw],
        },
    }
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

    #[test]
    fn decodes_fixture_to_i420_frame() {
        let path =
            std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("tests/fixtures/test_h264.h264");
        let raw = std::fs::read(path).expect("fixture present");
        let mut dec = FfmpegDecoder::new_h264().expect("decoder");

        let mut got: Option<crate::rtc::media::DecodedFrame> = None;
        for au in annexb_aus(&raw) {
            dec.feed(AccessUnit {
                data: &au,
                pts_micros: 0,
                keyframe: false,
            })
            .unwrap();
            if let Some(f) = dec.poll() {
                got = Some(f);
                break;
            }
        }
        let f = got.expect("decoded at least one frame");
        assert_eq!(f.width, 320);
        assert_eq!(f.height, 240);
        match f.pixels {
            FramePixels::Cpu {
                format,
                planes,
                strides,
            } => {
                assert_eq!(format, PixelFormat::I420);
                assert_eq!(planes.len(), 3, "Y/U/V");
                assert_eq!(strides, vec![320, 160, 160]);
                assert_eq!(planes[0].len(), 320 * 240);
                assert_eq!(planes[1].len(), 160 * 120);
                assert_eq!(planes[2].len(), 160 * 120);
            }
        }
    }
}
