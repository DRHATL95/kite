//! Keyframe-aligned native replay buffer. Encoded payloads are immutable and
//! shared with the decoder and any export already in progress.

use std::sync::Arc;

// ─────────────────────────────────────────────────────────────────────────────
// RTP clock (ported from rtpTime.ts `RtpClock`)
// ─────────────────────────────────────────────────────────────────────────────

/// Converts a stream's `u32` RTP timestamps to monotonic seconds.
///
/// RTP timestamps wrap at 2³².  The first timestamp seen becomes the origin
/// (t = 0); subsequent timestamps advance an unwrapped accumulator by the
/// forward unsigned delta, so the result is monotonic across wraps.
///
/// Matches `rtpTime.ts RtpClock` exactly (video 90 kHz, audio 48 kHz).
#[derive(Debug, Clone)]
pub struct RtpClock {
    rate: u64,
    last_raw: u32,
    unwrapped: u64,
    initialized: bool,
}

impl RtpClock {
    /// `rate` is ticks per second (90_000 for H.264 video; 48_000 for Opus).
    pub fn new(rate: u32) -> Self {
        assert!(rate > 0, "RtpClock rate must be > 0");
        RtpClock {
            rate: rate as u64,
            last_raw: 0,
            unwrapped: 0,
            initialized: false,
        }
    }

    /// Seconds elapsed since the first timestamp.  The first call returns 0.0
    /// and sets the stream origin.  Forward deltas are computed modulo 2³².
    pub fn to_seconds(&mut self, ts: u32) -> f64 {
        if !self.initialized {
            self.initialized = true;
            self.last_raw = ts;
            self.unwrapped = 0;
            return 0.0;
        }
        // unsigned 32-bit forward delta — handles wrap correctly
        let delta = ts.wrapping_sub(self.last_raw) as u64;
        self.unwrapped += delta;
        self.last_raw = ts;
        self.unwrapped as f64 / self.rate as f64
    }
}

// ─────────────────────────────────────────────────────────────────────────────
// Annex-B helpers (ported from annexB.ts)
// ─────────────────────────────────────────────────────────────────────────────

/// True if `data` begins with a 3- or 4-byte Annex-B start code.
pub fn is_annex_b(data: &[u8]) -> bool {
    if data.len() >= 4 && data[0] == 0 && data[1] == 0 && data[2] == 0 && data[3] == 1 {
        return true;
    }
    data.len() >= 3 && data[0] == 0 && data[1] == 0 && data[2] == 1
}

/// Return `data` as Annex-B (owned).  Annex-B input is returned as-is (cloned);
/// AVCC input (4-byte big-endian length prefixes) is rewritten with `00 00 00
/// 01` start codes.  Malformed AVCC stops at the first inconsistent length.
pub fn to_annex_b(data: &[u8]) -> Vec<u8> {
    if is_annex_b(data) {
        return data.to_vec();
    }
    let mut out = Vec::new();
    let mut i = 0usize;
    while i + 4 <= data.len() {
        let len = u32::from_be_bytes([data[i], data[i + 1], data[i + 2], data[i + 3]]) as usize;
        i += 4;
        if len == 0 || i + len > data.len() {
            break; // malformed → stop cleanly
        }
        out.extend_from_slice(&[0, 0, 0, 1]);
        out.extend_from_slice(&data[i..i + len]);
        i += len;
    }
    out
}

/// Extract the first SPS (NAL type 7) and PPS (NAL type 8) from an Annex-B
/// frame.  Either may be absent (`None`).
pub fn extract_sps_pps(annex_b: &[u8]) -> (Option<Vec<u8>>, Option<Vec<u8>>) {
    let mut sps: Option<Vec<u8>> = None;
    let mut pps: Option<Vec<u8>> = None;
    for nal in iterate_nals(annex_b) {
        if nal.is_empty() {
            continue;
        }
        let nal_type = nal[0] & 0x1f;
        if nal_type == 7 && sps.is_none() {
            sps = Some(nal.to_vec());
        } else if nal_type == 8 && pps.is_none() {
            pps = Some(nal.to_vec());
        }
    }
    (sps, pps)
}

/// Yield each NAL unit's bytes (without start code).  Handles both 3- and
/// 4-byte Annex-B start codes identically to `annexB.ts iterateNals`.
fn iterate_nals(data: &[u8]) -> impl Iterator<Item = &[u8]> {
    // Collect (sc_start, payload_start) pairs first, then slice.
    let mut codes: Vec<(usize, usize)> = Vec::new(); // (sc_start, payload_start)
    let mut i = 0usize;
    while i + 3 <= data.len() {
        if data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1 {
            let sc_start = if i > 0 && data[i - 1] == 0 { i - 1 } else { i };
            codes.push((sc_start, i + 3));
            i += 3;
        } else {
            i += 1;
        }
    }
    let n = codes.len();
    let len = data.len();
    let slices: Vec<&[u8]> = (0..n)
        .filter_map(|k| {
            let payload_start = codes[k].1;
            let end = if k + 1 < n { codes[k + 1].0 } else { len };
            if end > payload_start {
                Some(&data[payload_start..end])
            } else {
                None
            }
        })
        .collect();
    slices.into_iter()
}

// ─────────────────────────────────────────────────────────────────────────────
// Owned access-unit types
// ─────────────────────────────────────────────────────────────────────────────

/// An owned encoded video access unit retained in the ring buffer.
///
/// The seam's `media::AccessUnit` borrows `&[u8]` and is not suitable for
/// retained storage.  This type owns its payload.
#[derive(Debug, Clone)]
pub struct VideoAu {
    /// Annex-B H.264 NAL bitstream (shared).
    pub bytes: Arc<[u8]>,
    /// Presentation time in seconds on the shared wall-clock origin.
    pub pts_sec: f64,
    /// True for IDR (H.264 keyframe) frames.
    pub is_keyframe: bool,
}

/// An owned encoded audio (Opus) packet retained in the ring buffer.
#[derive(Debug, Clone)]
pub struct AudioAu {
    /// Raw Opus packet (shared).
    pub bytes: Arc<[u8]>,
    /// Presentation time in seconds on the shared wall-clock origin.
    pub pts_sec: f64,
}

// ─────────────────────────────────────────────────────────────────────────────
// AssembledClip
// ─────────────────────────────────────────────────────────────────────────────

/// A keyframe-aligned clip slice ready for muxing.
///
/// All PTS values are on the SHARED wall-clock origin (see §6.3 of the design
/// spec): both `video` and `audio` share one timeline, so A/V is aligned.
#[derive(Debug, Clone)]
pub struct AssembledClip {
    /// Frame width in pixels (from out-of-band video track config; default 1920).
    pub width: u32,
    /// Frame height in pixels (from out-of-band video track config; default 1080).
    pub height: u32,
    /// Frame rate numerator (from out-of-band video track config; default 60).
    pub fps_num: u32,
    /// Frame rate denominator (default 1).
    pub fps_den: u32,
    /// H.264 SPS NAL bytes (without start code; extracted from the first keyframe).
    pub sps: Vec<u8>,
    /// H.264 PPS NAL bytes (without start code; extracted from the first keyframe).
    pub pps: Vec<u8>,
    /// Video AUs beginning at the anchor keyframe, PTS on the shared origin.
    pub video: Vec<VideoAu>,
    /// Audio Opus packets with PTS >= the anchor keyframe's PTS, on the shared origin.
    pub audio: Vec<AudioAu>,
    /// PTS of the leading keyframe — the clip's t=0 reference.
    pub start_sec: f64,
}

// ─────────────────────────────────────────────────────────────────────────────
// Video track configuration (out-of-band)
// ─────────────────────────────────────────────────────────────────────────────

/// Out-of-band video track metadata (analogous to `MediaTrackSettings` in TS).
///
/// In the TS implementation `EncodedTap` receives `videoTrackSettings` from
/// `MediaStreamTrack.getSettings()`.  In the Rust path these values come from
/// the WebRTC negotiated video parameters.  Defaults mirror the TS defaults.
#[derive(Debug, Clone)]
pub struct VideoTrackConfig {
    pub width: u32,
    pub height: u32,
    /// Frames per second as a rational number.
    pub fps_num: u32,
    pub fps_den: u32,
}

impl Default for VideoTrackConfig {
    fn default() -> Self {
        VideoTrackConfig {
            width: 1920,
            height: 1080,
            fps_num: 60,
            fps_den: 1,
        }
    }
}

// ─────────────────────────────────────────────────────────────────────────────
// Eviction + slice helpers (ported from encodedTapLogic.ts)
// ─────────────────────────────────────────────────────────────────────────────

/// Index of the anchor keyframe: the NEWEST IDR with `pts_sec <= cutoff`, or
/// (warm-up) the EARLIEST IDR.  Returns `None` if there are no keyframes.
///
/// Matches `encodedTapLogic.ts anchorKeyframeIndex`.
fn anchor_keyframe_index(video: &[VideoAu], cutoff: f64) -> Option<usize> {
    // Newest IDR at or before the cutoff.
    let mut anchor: Option<usize> = None;
    for (i, au) in video.iter().enumerate() {
        if au.is_keyframe && au.pts_sec <= cutoff {
            anchor = Some(i);
        }
    }
    if anchor.is_some() {
        return anchor;
    }
    // Warm-up fallback: earliest IDR.
    video.iter().position(|au| au.is_keyframe)
}

// Normal eviction runs once per second. Allow the preceding IDR to cover a
// typical 30 s GOP, but abandon it if the encoder stops sending keyframes.
const EVICT_HEADROOM_SEC: f64 = 2.0;
const EVICT_INTERVAL_SEC: f64 = 1.0;
const MAX_ANCHOR_SEC: f64 = 30.0;
// 92 s at 17 Mbps plus Opus fits in 192 MiB. Bound metadata independently
// for very small packets or a clock that stops advancing.
const MAX_BYTES: usize = 192 * 1024 * 1024;
const MAX_PACKETS: usize = 16_384;
const MAX_PARAMETER_SET_BYTES: usize = 64 * 1024;

/// Video RTP clock rate (H.264): 90 000 ticks/second.
const VIDEO_CLOCK_HZ: u32 = 90_000;
/// Audio (Opus) RTP clock rate: 48 000 ticks/second.
const AUDIO_CLOCK_HZ: u32 = 48_000;

/// Retroactive-clip ring buffer.
///
/// Two rings (video + audio) hold owned encoded AUs, each stamped with a PTS
/// on a SHARED wall-clock origin so A/V stays aligned (spec §6.3, TS §6.3).
///
/// The shared origin is set by the FIRST frame of EITHER stream.  Each stream
/// then captures its own wall-clock offset from that origin exactly once.  RTP
/// timestamps within each stream are converted to monotonic seconds by a
/// per-stream [`RtpClock`], and the per-stream wall-clock offset is added to
/// yield the final shared-timeline PTS.
///
/// Both tracks advance retention. A ring with no usable IDR waits for the next one.
pub struct ClipRing {
    video: Vec<VideoAu>,
    audio: Vec<AudioAu>,
    video_clock: RtpClock,
    audio_clock: RtpClock,
    /// H.264 SPS bytes (without start code), extracted from the first keyframe.
    sps: Option<Vec<u8>>,
    /// H.264 PPS bytes (without start code), extracted from the first keyframe.
    pps: Option<Vec<u8>>,
    retain_secs: f64,
    last_evict_sec: f64,
    payload_bytes: usize,
    // Shared-timeline anchoring
    origin_ms: Option<f64>,
    video_wall_offset_sec: f64,
    audio_wall_offset_sec: f64,
    video_started: bool,
    audio_started: bool,
    // Out-of-band video metadata
    track_config: VideoTrackConfig,
    /// Wall-clock source in milliseconds (injectable for tests; defaults to 0.0).
    now_ms: Box<dyn Fn() -> f64 + Send + Sync>,
}

impl ClipRing {
    /// Create a ring targeting `retain_secs` plus bounded keyframe history.
    ///
    /// `new()` wires the wall-clock source to a constant `0.0`, so the
    /// per-stream wall-clock offsets used for A/V alignment are always zero —
    /// fine for pure RTP-only tests, but it means audio that starts before the
    /// first video frame will NOT be offset correctly. Production streams
    /// use [`with_clock`] with a real monotonic millisecond clock.
    pub fn new(retain_secs: f64) -> Self {
        ClipRing::with_clock(retain_secs, VideoTrackConfig::default(), Box::new(|| 0.0))
    }

    /// Create a ring with explicit video track configuration and clock source.
    pub fn with_clock(
        retain_secs: f64,
        track_config: VideoTrackConfig,
        now_ms: Box<dyn Fn() -> f64 + Send + Sync>,
    ) -> Self {
        ClipRing {
            video: Vec::new(),
            audio: Vec::new(),
            video_clock: RtpClock::new(VIDEO_CLOCK_HZ),
            audio_clock: RtpClock::new(AUDIO_CLOCK_HZ),
            sps: None,
            pps: None,
            retain_secs,
            last_evict_sec: f64::NEG_INFINITY,
            payload_bytes: 0,
            origin_ms: None,
            video_wall_offset_sec: 0.0,
            audio_wall_offset_sec: 0.0,
            video_started: false,
            audio_started: false,
            track_config,
            now_ms,
        }
    }

    /// Record the size the video is actually arriving at, for the clip's metadata.
    pub fn set_video_size(&mut self, width: u32, height: u32) {
        (self.track_config.width, self.track_config.height) = (width, height);
    }

    /// Buffer one encoded video frame.
    ///
    /// Annex-B passes through without copying. AVCC needs new start codes.
    pub fn push_video(&mut self, nal: impl Into<Arc<[u8]>>, rtp_ts: u32, keyframe: bool) {
        let pts_sec = self.stream_offset_sec_video() + self.video_clock.to_seconds(rtp_ts);
        let nal = nal.into();
        if nal.len() > MAX_BYTES {
            // A missing reference invalidates subsequent deltas.
            self.discard_media();
            return;
        }
        if !keyframe && self.video.is_empty() {
            return;
        }
        let bytes = if is_annex_b(&nal) {
            nal
        } else {
            to_annex_b(&nal).into()
        };
        if bytes.is_empty() {
            self.discard_media();
            return;
        }
        if keyframe && (self.sps.is_none() || self.pps.is_none()) {
            let (sps, pps) = extract_sps_pps(&bytes);
            self.sps = self
                .sps
                .take()
                .or(sps.filter(|s| s.len() <= MAX_PARAMETER_SET_BYTES));
            self.pps = self
                .pps
                .take()
                .or(pps.filter(|p| p.len() <= MAX_PARAMETER_SET_BYTES));
        }
        self.payload_bytes += bytes.len();
        self.video.push(VideoAu {
            bytes,
            pts_sec,
            is_keyframe: keyframe,
        });
        self.maybe_evict(pts_sec);
    }

    /// Keep the audio clock running even while waiting for the first IDR.
    pub fn push_audio(&mut self, opus: impl Into<Arc<[u8]>>, rtp_ts: u32) {
        let pts_sec = self.stream_offset_sec_audio() + self.audio_clock.to_seconds(rtp_ts);
        let Some(first) = self.video.first() else {
            return;
        };
        if pts_sec < first.pts_sec {
            return;
        }
        let bytes = opus.into();
        if bytes.len() <= MAX_BYTES {
            self.payload_bytes += bytes.len();
            self.audio.push(AudioAu { bytes, pts_sec });
        }
        self.maybe_evict(pts_sec);
    }

    /// Snapshot shared packets. Only a leading IDR missing headers needs a new payload.
    pub fn assemble(&self) -> Option<AssembledClip> {
        let now = self.video.last()?.pts_sec;
        let anchor = anchor_keyframe_index(&self.video, now - self.retain_secs)?;
        let mut video = self.video[anchor..].to_vec();
        let start_sec = video[0].pts_sec;
        if let std::borrow::Cow::Owned(patched) = crate::clip::ensure_sps_pps(
            &video[0].bytes,
            self.sps.as_deref().unwrap_or_default(),
            self.pps.as_deref().unwrap_or_default(),
        ) {
            video[0].bytes = patched.into();
        }
        let audio_start = self.audio.partition_point(|a| a.pts_sec < start_sec);
        Some(AssembledClip {
            width: self.track_config.width,
            height: self.track_config.height,
            fps_num: self.track_config.fps_num,
            fps_den: self.track_config.fps_den,
            sps: self.sps.clone().unwrap_or_default(),
            pps: self.pps.clone().unwrap_or_default(),
            video,
            audio: self.audio[audio_start..].to_vec(),
            start_sec,
        })
    }

    fn discard_media(&mut self) {
        self.video.clear();
        self.audio.clear();
        self.payload_bytes = 0;
    }

    /// Drop all buffered state (e.g. on disconnect / reconnect).
    pub fn clear(&mut self) {
        self.discard_media();
        self.video_clock = RtpClock::new(VIDEO_CLOCK_HZ);
        self.audio_clock = RtpClock::new(AUDIO_CLOCK_HZ);
        self.sps = None;
        self.pps = None;
        self.last_evict_sec = f64::NEG_INFINITY;
        self.origin_ms = None;
        self.video_wall_offset_sec = 0.0;
        self.audio_wall_offset_sec = 0.0;
        self.video_started = false;
        self.audio_started = false;
    }

    // ── Private helpers ────────────────────────────────────────────────────

    /// Wall-clock offset (seconds) for the video stream.
    /// Sets the shared origin on the first call of EITHER stream.
    fn stream_offset_sec_video(&mut self) -> f64 {
        if !self.video_started {
            self.video_started = true;
            let now_ms = (self.now_ms)();
            self.video_wall_offset_sec = (now_ms - *self.origin_ms.get_or_insert(now_ms)) / 1000.0;
        }
        self.video_wall_offset_sec
    }

    /// Wall-clock offset (seconds) for the audio stream.
    /// Sets the shared origin on the first call of EITHER stream.
    fn stream_offset_sec_audio(&mut self) -> f64 {
        if !self.audio_started {
            self.audio_started = true;
            let now_ms = (self.now_ms)();
            self.audio_wall_offset_sec = (now_ms - *self.origin_ms.get_or_insert(now_ms)) / 1000.0;
        }
        self.audio_wall_offset_sec
    }

    fn maybe_evict(&mut self, now: f64) {
        let cutoff = now - self.retain_secs - EVICT_HEADROOM_SEC;
        let oldest = cutoff - MAX_ANCHOR_SEC;
        if now - self.last_evict_sec < EVICT_INTERVAL_SEC
            && self.video[0].pts_sec >= oldest
            && self.payload_bytes <= MAX_BYTES
            && self.video.len() + self.audio.len() <= MAX_PACKETS
        {
            return;
        }
        self.last_evict_sec = now;
        // Drop whole groups of pictures. An old IDR may be the only one
        // before the target, in which case use a shorter decodable suffix.
        let anchor = anchor_keyframe_index(&self.video, cutoff).unwrap_or(0);
        let mut audio_start = 0;
        let mut remaining = self.payload_bytes;
        for (i, frame) in self.video.iter().enumerate() {
            if i >= anchor && frame.is_keyframe && frame.pts_sec >= oldest {
                while let Some(a) = self.audio.get(audio_start)
                    && a.pts_sec < frame.pts_sec
                {
                    remaining -= a.bytes.len();
                    audio_start += 1;
                }
                let packets = self.video.len() - i + self.audio.len() - audio_start;
                if remaining <= MAX_BYTES && packets <= MAX_PACKETS {
                    self.video.drain(..i);
                    self.audio.drain(..audio_start);
                    self.payload_bytes = remaining;
                    return;
                }
            }
            remaining -= frame.bytes.len();
        }
        self.discard_media();
    }
}

// ─────────────────────────────────────────────────────────────────────────────
// Tests
// ─────────────────────────────────────────────────────────────────────────────

#[cfg(test)]
mod tests {
    use super::*;

    // ── Annex-B helper fixtures ──────────────────────────────────────────────

    /// A minimal Annex-B keyframe: SPS (7) + PPS (8) + IDR (5).
    fn keyframe_bytes() -> Vec<u8> {
        vec![
            0, 0, 0, 1, 0x67, 0x42, 0x00, // SPS (type 7)
            0, 0, 0, 1, 0x68, 0xce, // PPS (type 8)
            0, 0, 0, 1, 0x65, 0x88, // IDR (type 5)
        ]
    }

    /// A minimal Annex-B P-frame (non-keyframe, NAL type 1).
    fn delta_bytes() -> Vec<u8> {
        vec![0, 0, 0, 1, 0x41, 0x9b]
    }

    /// A minimal Opus packet.
    fn opus_bytes() -> Vec<u8> {
        vec![0xfc, 0x01]
    }

    // ── RtpClock ────────────────────────────────────────────────────────────

    #[test]
    fn rtp_clock_first_call_returns_zero() {
        let mut clk = RtpClock::new(90_000);
        assert_eq!(clk.to_seconds(0), 0.0);
    }

    #[test]
    fn rtp_clock_advances_correctly_at_90khz() {
        let mut clk = RtpClock::new(90_000);
        clk.to_seconds(0);
        // 90_000 ticks from 0 = 1 second
        assert!((clk.to_seconds(90_000) - 1.0).abs() < 1e-9);
        // 45_000 more ticks from 90_000 → ts=135_000 → total 1.5s elapsed
        assert!((clk.to_seconds(135_000_u32) - 1.5).abs() < 1e-9);
    }

    #[test]
    fn rtp_clock_handles_u32_wrap() {
        let mut clk = RtpClock::new(90_000);
        clk.to_seconds(u32::MAX - 45_000); // origin
        // Wrap: (u32::MAX - 45_000) + 90_000 wraps to 44_999
        let next = (u32::MAX - 45_000u32).wrapping_add(90_000);
        let secs = clk.to_seconds(next);
        assert!((secs - 1.0).abs() < 1e-9, "got {secs}");
    }

    #[test]
    fn rtp_clock_audio_48khz() {
        let mut clk = RtpClock::new(48_000);
        clk.to_seconds(0);
        // 48_000 ticks = 1 second
        assert!((clk.to_seconds(48_000) - 1.0).abs() < 1e-9);
    }

    // ── is_annex_b / to_annex_b ─────────────────────────────────────────────

    #[test]
    fn is_annex_b_detects_4byte_start_code() {
        assert!(is_annex_b(&[0, 0, 0, 1, 0x67]));
    }

    #[test]
    fn is_annex_b_detects_3byte_start_code() {
        assert!(is_annex_b(&[0, 0, 1, 0x67]));
    }

    #[test]
    fn is_annex_b_rejects_avcc() {
        // AVCC: 4-byte big-endian length prefix, not start codes
        assert!(!is_annex_b(&[0, 0, 0, 5, 0x67, 0x42, 0x00, 0x1e, 0x00]));
    }

    #[test]
    fn to_annex_b_passthrough_for_annex_b_input() {
        let data = keyframe_bytes();
        let result = to_annex_b(&data);
        assert_eq!(result, data);
    }

    #[test]
    fn to_annex_b_converts_avcc() {
        // Single NAL in AVCC: [0,0,0,3][0x67,0x42,0x00]
        let avcc = vec![0, 0, 0, 3, 0x67, 0x42, 0x00];
        let result = to_annex_b(&avcc);
        assert_eq!(result, vec![0, 0, 0, 1, 0x67, 0x42, 0x00]);
    }

    // ── extract_sps_pps ─────────────────────────────────────────────────────

    #[test]
    fn extract_sps_pps_finds_both() {
        let (sps, pps) = extract_sps_pps(&keyframe_bytes());
        assert_eq!(sps.unwrap(), vec![0x67, 0x42, 0x00]);
        assert_eq!(pps.unwrap(), vec![0x68, 0xce]);
    }

    #[test]
    fn extract_sps_pps_absent_in_delta() {
        let (sps, pps) = extract_sps_pps(&delta_bytes());
        assert!(sps.is_none());
        assert!(pps.is_none());
    }

    // ── ClipRing: basic push + assemble ─────────────────────────────────────

    #[test]
    fn assemble_returns_none_before_any_keyframe() {
        // RED test: no panic when no keyframe has been buffered yet.
        let mut ring = ClipRing::new(30.0);
        ring.push_video(delta_bytes(), 0, false);
        assert!(
            ring.assemble().is_none(),
            "expected None before any keyframe"
        );
    }

    #[test]
    fn assemble_returns_none_with_audio_only() {
        // Realistic startup race: audio flows before the first video keyframe.
        // With no video at all, there is no anchor → assemble must return None.
        let mut ring = ClipRing::new(30.0);
        ring.push_audio(opus_bytes(), 0);
        ring.push_audio(vec![0xfc, 0x02], 48_000);
        assert!(
            ring.assemble().is_none(),
            "expected None with audio but no video"
        );
    }

    #[test]
    fn assemble_captures_sps_pps_from_first_keyframe() {
        let mut ring = ClipRing::new(30.0);
        ring.push_video(keyframe_bytes(), 0, true);
        let clip = ring.assemble().expect("expected Some after keyframe");
        assert_eq!(clip.sps, vec![0x67, 0x42, 0x00]);
        assert_eq!(clip.pps, vec![0x68, 0xce]);
    }

    #[test]
    fn assemble_window_starts_at_last_idr() {
        let mut ring = ClipRing::new(30.0);
        // IDR at t=0
        ring.push_video(keyframe_bytes(), 0, true);
        // P-frames at t=1/90000s and t=2/90000s
        ring.push_video(delta_bytes(), 1500, false);
        ring.push_video(delta_bytes(), 3000, false);

        let clip = ring.assemble().unwrap();
        // Should start at the keyframe, include all 3 frames
        assert_eq!(clip.video.len(), 3);
        assert!(clip.video[0].is_keyframe);
        assert_eq!(clip.start_sec, 0.0);
    }

    #[test]
    fn assemble_window_starts_at_last_idr_before_cutoff() {
        // Two IDRs: one at t=0, one at t=10s; retain_secs=5.
        // The anchor should be the second IDR (at t=10 which is ≤ now-retain_secs
        // only when now is far enough — here now=15s, cutoff=10s, so IDR@10 qualifies).
        let mut ring = ClipRing::new(5.0);
        // IDR1 at t=0: rtp_ts=0
        ring.push_video(keyframe_bytes(), 0, true);
        // P at t=5s
        ring.push_video(delta_bytes(), 5 * 90_000, false);
        // IDR2 at t=10s
        ring.push_video(keyframe_bytes(), 10 * 90_000, true);
        // P at t=15s (now)
        ring.push_video(delta_bytes(), 15 * 90_000, false);

        let clip = ring.assemble().unwrap();
        // Anchor should be IDR2 at 10s; clip starts there
        assert!(
            (clip.start_sec - 10.0).abs() < 1e-6,
            "expected start at 10s, got {}",
            clip.start_sec
        );
        assert!(clip.video[0].is_keyframe, "first frame must be IDR2");
        assert_eq!(clip.video.len(), 2, "IDR2 + one P-frame");
    }

    #[test]
    fn assemble_excludes_audio_before_the_clip_start() {
        // assemble() must drop audio older than the anchor keyframe's PTS so the
        // emitted audio never precedes the clip's t=0 reference. Audio starts
        // ~2s before the first video keyframe, so the shared-origin wall offset
        // (via with_clock) places that early audio at a PTS below start_sec.
        use std::sync::{Arc, Mutex};
        let clock_ms = Arc::new(Mutex::new(0.0f64));
        let clock_for_ring = Arc::clone(&clock_ms);
        let mut ring = ClipRing::with_clock(
            30.0,
            VideoTrackConfig::default(),
            Box::new(move || *clock_for_ring.lock().unwrap()),
        );

        // t=0ms: first audio overall → sets shared origin; audio wall offset = 0.
        *clock_ms.lock().unwrap() = 0.0;
        ring.push_audio(vec![0xa0], 0); // pts = 0.0 (audio origin)
        // t=1000ms: more audio, +1s on the audio RTP clock.
        *clock_ms.lock().unwrap() = 1000.0;
        ring.push_audio(vec![0xa1], 48_000); // pts = 0.0 + 1.0 = 1.0
        // t=2000ms: first video keyframe, 2s after the shared origin.
        // video wall offset = (2000-0)/1000 = 2.0; video RTP clock first call = 0.
        *clock_ms.lock().unwrap() = 2000.0;
        ring.push_video(keyframe_bytes(), 5_000, true); // pts = 2.0 → start_sec
        // t=3000ms: audio after the keyframe (audio clock +3s overall).
        *clock_ms.lock().unwrap() = 3000.0;
        ring.push_audio(vec![0xa2], 3 * 48_000); // pts = 0.0 + 3.0 = 3.0

        let clip = ring.assemble().unwrap();
        // The clip starts at the keyframe (pts 2.0); only audio ≥ start_sec survives.
        assert!(
            (clip.start_sec - 2.0).abs() < 1e-6,
            "start={}",
            clip.start_sec
        );
        assert!(
            clip.audio
                .iter()
                .all(|a| a.pts_sec >= clip.start_sec - 1e-9),
            "no audio frame may precede the clip start"
        );
        // The pre-keyframe audio (0xa0@0s, 0xa1@1s) is gone; post-keyframe (0xa2@3s) stays.
        assert!(
            clip.audio.iter().any(|a| a.bytes.as_ref() == [0xa2]),
            "0xa2 must be kept"
        );
        assert!(
            !clip.audio.iter().any(|a| a.bytes.as_ref() == [0xa0]),
            "0xa0 must be dropped"
        );
        assert!(
            !clip.audio.iter().any(|a| a.bytes.as_ref() == [0xa1]),
            "0xa1 must be dropped"
        );
    }

    #[test]
    fn assemble_av_shared_wall_clock_origin() {
        // Mirror the TS test: audio flows ~0.5s before first video keyframe.
        // A video frame and an audio frame that arrive at the SAME wall-clock
        // instant must get the SAME pts.
        // Use a fake clock that advances via a Cell.
        use std::sync::{Arc, Mutex};
        let clock_ms = Arc::new(Mutex::new(1000.0f64));

        let clock_ms_clone = Arc::clone(&clock_ms);
        let ring_now = move || *clock_ms_clone.lock().unwrap();

        let mut ring = ClipRing::with_clock(30.0, VideoTrackConfig::default(), Box::new(ring_now));

        // t=1000ms: first audio frame → sets shared origin
        // audio RTP starts at 48_000 (1s tick) → audio clock returns 0.0
        // audio wall offset = (1000 - 1000) / 1000 = 0.0 → pts = 0.0
        *clock_ms.lock().unwrap() = 1000.0;
        ring.push_audio(vec![0xa1], 48_000);

        // t=1500ms: first video keyframe (0.5s after origin)
        // video wall offset = (1500 - 1000) / 1000 = 0.5s
        // video RTP clock starts here, first call returns 0.0 → pts = 0.5
        *clock_ms.lock().unwrap() = 1500.0;
        ring.push_video(keyframe_bytes(), 90_000, true);

        // t=1500ms: audio frame at same instant as keyframe
        // audio clock: first was 48_000, now 72_000 → delta=24_000 → 24000/48000 = 0.5s
        // audio wall offset is still 0.0 (set on first push) → pts = 0.0 + 0.5 = 0.5
        *clock_ms.lock().unwrap() = 1500.0;
        ring.push_audio(vec![0xa2], 72_000);

        let clip = ring.assemble().unwrap();
        // The second audio packet (0xa2) should have the same pts as the keyframe (0.5)
        let same_instant = clip.audio.iter().find(|a| a.bytes.as_ref() == [0xa2]);
        assert!(same_instant.is_some(), "audio 0xa2 should be in clip");
        let audio_pts = same_instant.unwrap().pts_sec;
        let video_pts = clip.video[0].pts_sec;
        assert!(
            (audio_pts - video_pts).abs() < 1e-6,
            "A/V desync: audio pts={audio_pts}, video pts={video_pts}"
        );
    }

    // ── Eviction ─────────────────────────────────────────────────────────────

    #[test]
    fn eviction_drops_frames_older_than_retain_plus_headroom() {
        // retain=2s + EVICT_HEADROOM_SEC(2) = 4s eviction window.
        let mut ring = ClipRing::new(2.0);
        ring.push_video(keyframe_bytes(), 0, true); // IDR@0
        ring.push_video(delta_bytes(), 90_000, false); // P@1s
        ring.push_video(delta_bytes(), 2 * 90_000, false); // P@2s
        ring.push_video(keyframe_bytes(), 5 * 90_000, true); // IDR@5s
        ring.push_video(delta_bytes(), 6 * 90_000, false); // P@6s
        ring.push_video(delta_bytes(), 7 * 90_000, false); // P@7s
        ring.push_video(delta_bytes(), 8 * 90_000, false); // P@8s
        ring.push_video(delta_bytes(), 9 * 90_000, false); // P@9s

        // At t=9s the eviction cutoff is 9-4=5s. Both IDR@0 and IDR@5 are ≤ 5s,
        // so the anchor advances to the NEWEST qualifying IDR (IDR@5). Eviction
        // then drops everything before it (IDR@0 + P@1/2). assemble() (retain=2s,
        // cutoff=7s) likewise anchors on IDR@5, so the clip starts there.
        let clip = ring.assemble().unwrap();
        assert!(
            (clip.start_sec - 5.0).abs() < 1e-6,
            "expected clip to start at IDR@5s, got {}",
            clip.start_sec
        );
        assert!(clip.video[0].is_keyframe, "clip must start at a keyframe");
        // The pre-IDR@5 frames were evicted: no AU with pts before 5s remains.
        assert!(
            clip.video.iter().all(|v| v.pts_sec >= 5.0 - 1e-9),
            "frames older than the IDR@5 anchor must be evicted"
        );
    }

    #[test]
    fn regular_keyframes_keep_all_clip_presets_decodable_and_bounded() {
        for seconds in [15, 30, 60] {
            let mut ring = ClipRing::new(f64::from(seconds));
            for t in 0..300 {
                let key = t % 30 == 0;
                ring.push_video(
                    if key { keyframe_bytes() } else { delta_bytes() },
                    t * 90_000,
                    key,
                );
                ring.push_audio(opus_bytes(), t * 48_000);
                assert!(ring.video.len() <= seconds as usize + 33);
                let clip = ring.assemble().unwrap();
                assert!(clip.video[0].is_keyframe);
                assert_eq!(clip.audio[0].pts_sec, clip.start_sec);
                assert_eq!(
                    clip.start_sec,
                    f64::from(t.saturating_sub(seconds) / 30 * 30)
                );
            }
        }
    }

    #[test]
    fn audio_expires_the_last_picture_during_a_video_stall() {
        let mut ring = ClipRing::new(30.0);
        ring.push_video(keyframe_bytes(), 0, true);
        for i in 0..9_000 {
            ring.push_audio(opus_bytes(), i * 960);
            assert!(ring.audio.len() <= 3_101);
        }
        assert_eq!(ring.payload_bytes, 0);
        assert!(ring.assemble().is_none());
    }

    #[test]
    fn no_keyframe_or_a_single_keyframe_cannot_grow_forever() {
        for first in [false, true] {
            let mut ring = ClipRing::new(30.0);
            ring.push_video(
                if first {
                    keyframe_bytes()
                } else {
                    delta_bytes()
                },
                0,
                first,
            );
            for i in 1..180 {
                ring.push_video(delta_bytes(), i * 90_000, false);
                if i > 62 || !first {
                    assert!(ring.video.is_empty());
                }
            }
            ring.push_video(keyframe_bytes(), 180 * 90_000, true);
            assert_eq!(ring.assemble().unwrap().start_sec, 180.0);
        }
    }

    #[test]
    fn budget_pressure_advances_to_a_decodable_suffix_and_resets_on_clear() {
        let mut ring = ClipRing::new(30.0);
        ring.push_video(keyframe_bytes(), 0, true);
        ring.push_audio(opus_bytes(), 0);
        let next = keyframe_bytes();
        // Charge each packet at its encoded length, sharing the large fixture.
        let mut data = delta_bytes();
        data.resize(1024 * 1024, 1);
        let delta: Arc<[u8]> = data.into();
        for _ in 0..191 {
            ring.push_video(delta.clone(), 0, false);
        }
        ring.push_video(next.clone(), 90_000, true);
        ring.push_video(delta.clone(), 90_001, false);
        assert_eq!(ring.payload_bytes, next.len() + delta.len());
        assert_eq!(ring.assemble().unwrap().start_sec, 1.0);
        assert!(ring.audio.is_empty());
        ring.clear();
        assert_eq!(ring.payload_bytes, 0);
        ring.push_video(next, 0, true);
        for _ in 0..MAX_PACKETS {
            ring.push_audio(opus_bytes(), 0);
        }
        assert_eq!(ring.payload_bytes, 0);
        assert!(ring.video.is_empty());
    }

    #[test]
    fn snapshots_share_payloads_and_survive_in_place_eviction() {
        let mut ring = ClipRing::new(2.0);
        let idr: Arc<[u8]> = keyframe_bytes().into();
        let opus: Arc<[u8]> = opus_bytes().into();
        ring.push_video(idr.clone(), 0, true);
        ring.push_audio(opus.clone(), 0);
        let clip = ring.assemble().unwrap();
        assert!(Arc::ptr_eq(&idr, &clip.video[0].bytes));
        assert!(Arc::ptr_eq(&opus, &clip.audio[0].bytes));
        ring.push_video(keyframe_bytes(), 90_000, true);
        ring.push_video(delta_bytes(), 5 * 90_000, false);
        assert_eq!(ring.video[0].pts_sec, 1.0);
        assert_eq!(
            ring.payload_bytes,
            keyframe_bytes().len() + delta_bytes().len()
        );
        assert_eq!(clip.video[0].pts_sec, 0.0);
        assert_eq!(clip.audio.len(), 1);
    }

    #[test]
    fn assemble_sps_pps_prepended_when_missing_from_first_au() {
        // Push a keyframe that has SPS/PPS first (for extraction),
        // then another keyframe without them as the actual leading frame after eviction.
        // Simulate by using a narrow retain window to force the second IDR to be anchor.
        let mut ring = ClipRing::new(1.0); // 1s retain + 2s headroom = 3s total

        // First IDR at t=0 (sets SPS/PPS)
        ring.push_video(keyframe_bytes(), 0, true);
        // Second IDR at t=5s, without SPS/PPS in bitstream
        let bare_idr = vec![0, 0, 0, 1, 0x65, 0x88]; // IDR only, no SPS/PPS
        ring.push_video(bare_idr.clone(), 5 * 90_000, true);
        // P at t=6s
        ring.push_video(delta_bytes(), 6 * 90_000, false);

        // now=6. retain=1, so assemble cutoff = 6-1=5. IDR@0≤5 yes, IDR@5≤5 yes.
        // anchor = IDR@5 (newest IDR ≤ cutoff). First frame is bare IDR.
        let clip = ring.assemble().unwrap();
        assert!((clip.start_sec - 5.0).abs() < 1e-6);
        // SPS/PPS should be prepended to the bare IDR
        assert!(
            is_annex_b(&clip.video[0].bytes),
            "first video AU must be Annex-B"
        );
        // The prepended bytes should include SPS (0x67) and PPS (0x68)
        let has_sps = clip.video[0].bytes.windows(4).any(|w| w == [0, 0, 0, 1])
            && clip.video[0].bytes.contains(&0x67);
        let has_pps = clip.video[0].bytes.contains(&0x68);
        assert!(has_sps, "SPS should be prepended to first AU");
        assert!(has_pps, "PPS should be prepended to first AU");
    }

    #[test]
    fn assemble_no_panic_with_empty_ring() {
        let ring = ClipRing::new(30.0);
        // Should not panic, should return None
        assert!(ring.assemble().is_none());
    }

    #[test]
    fn push_video_copies_bytes() {
        // The ring must own the data, independent of the caller's buffer.
        let mut ring = ClipRing::new(30.0);
        let mut src = keyframe_bytes();
        ring.push_video(src.clone(), 0, true);
        src.fill(0); // simulate caller reusing the buffer
        let clip = ring.assemble().unwrap();
        assert!(
            clip.video[0].bytes.iter().any(|&b| b != 0),
            "ring must own a copy, not be affected by caller mutation"
        );
    }

    #[test]
    fn clear_resets_all_state() {
        let mut ring = ClipRing::new(30.0);
        ring.push_video(keyframe_bytes(), 0, true);
        ring.push_audio(opus_bytes(), 0);
        ring.clear();
        assert!(ring.assemble().is_none());
    }

    // ── Track config ─────────────────────────────────────────────────────────

    #[test]
    fn assemble_uses_track_config() {
        let cfg = VideoTrackConfig {
            width: 1280,
            height: 720,
            fps_num: 60,
            fps_den: 1,
        };
        let mut ring = ClipRing::with_clock(30.0, cfg, Box::new(|| 0.0));
        ring.push_video(keyframe_bytes(), 0, true);
        let clip = ring.assemble().unwrap();
        assert_eq!(clip.width, 1280);
        assert_eq!(clip.height, 720);
        assert_eq!(clip.fps_num, 60);
        assert_eq!(clip.fps_den, 1);
    }

    /// The console sends keyframes rarely, so the clip can start well before
    /// `retain_secs`. Its sound must start with its picture, not seconds later.
    #[test]
    fn audio_reaches_back_to_a_clip_that_starts_early() {
        let mut ring = ClipRing::new(15.0);
        // 25 s at 10 fps with keyframes at 0 s and 20 s only; Opus every 20 ms.
        for i in 0..250u32 {
            let key = i == 0 || i == 200;
            let bytes = if key { keyframe_bytes() } else { delta_bytes() };
            ring.push_video(bytes, i * 9_000, key);
            for j in 0..5u32 {
                ring.push_audio(vec![0x24], (i * 5 + j) * 960);
            }
        }
        let clip = ring.assemble().unwrap();
        // Anchored on the 0 s keyframe: the 20 s one is inside the 15 s window.
        assert_eq!(clip.start_sec, 0.0);
        let first_audio = clip.audio.first().unwrap().pts_sec;
        assert!(
            first_audio - clip.start_sec < 0.05,
            "sound starts {first_audio} s after the picture"
        );
    }
}
