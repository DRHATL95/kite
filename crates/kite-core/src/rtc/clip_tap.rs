// src/rtc/clip_tap.rs — pure retroactive-clip ring buffer + keyframe-aligned assemble.
//
// Ported from the authoritative TypeScript sources:
//   ui/src/lib/clip/EncodedTap.ts       — ring buffers, origin anchoring, assemble
//   ui/src/lib/clip/encodedTapLogic.ts  — eviction + keyframe-anchor slice logic
//   ui/src/lib/clip/rtpTime.ts          — RTP-timestamp → monotonic seconds (per-stream)
//   ui/src/lib/clip/annexB.ts           — Annex-B helpers (isAnnexB, toAnnexB, extractSpsPps)
//
// Pure module: std only.  No IO, no str0m / opus / ffmpeg / bytes crates.
// Compiles and tests under default `cargo test` (no feature flags).
//
// ## Phase-5 note
// `AssembledClip` intentionally uses Opus for audio — this is the native-WebRTC
// path.  In Phase 5 the caller will drive `clip::ClipPayload` assembly:
//   - video: each `VideoAu` → `clip::VideoFrame { keyframe, pts_sec, nal }`
//             (ensure SPS/PPS on the first frame via `clip::ensure_sps_pps` logic)
//   - audio: Opus packets need WebCodecs-style Opus→AAC transcode (as in
//             `ui/src/lib/clip/audioTranscode.ts`) or a Rust equivalent, then
//             produce `clip::AudioFrame { pts_sec, aac }` + `aac_config`.
//   Do NOT touch `src/clip.rs` here — that wiring is Phase 5.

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
    /// Annex-B H.264 NAL bitstream (owned copy).
    pub bytes: Vec<u8>,
    /// Presentation time in seconds on the shared wall-clock origin.
    pub pts_sec: f64,
    /// True for IDR (H.264 keyframe) frames.
    pub is_keyframe: bool,
}

/// An owned encoded audio (Opus) packet retained in the ring buffer.
#[derive(Debug, Clone)]
pub struct AudioAu {
    /// Raw Opus packet (owned copy).
    pub bytes: Vec<u8>,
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
///
/// ## Phase-5 mapping to `clip::ClipPayload`
///
/// When the native-WebRTC path replaces the browser path (Phase 5):
///   - `video`: each `VideoAu` → `clip::VideoFrame { keyframe, pts_sec, nal }`
///     The first frame's `bytes` should be passed through the Annex-B
///     SPS/PPS prepend logic (analogous to `ensure_sps_pps` in `clip.rs`).
///   - `audio`: Opus packets need transcoding to AAC (e.g. a Rust WebCodecs
///     equivalent of `audioTranscode.ts`) to produce `clip::AudioFrame { pts_sec, aac }`.
///     `aac_config` is the resulting AudioSpecificConfig blob.
///   - `sps` / `pps` → `ClipPayload::sps` / `ClipPayload::pps`
///   - `width`, `height`, `fps_num`, `fps_den` pass through directly.
///
/// The current `clip.rs` / muxide path expects AAC — do NOT modify it here.
/// That wiring is explicitly Phase 5.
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

/// Build a clip ending at "now" covering ~`retain_secs`: video from the anchor
/// IDR through the end, audio aligned to that IDR's PTS.
///
/// Returns `None` if no keyframe exists.  Matches `encodedTapLogic.ts sliceForClip`.
fn slice_for_clip<'v, 'a>(
    video: &'v [VideoAu],
    audio: &'a [AudioAu],
    now_sec: f64,
    retain_secs: f64,
) -> Option<(&'v [VideoAu], Vec<&'a AudioAu>, f64)> {
    let anchor = anchor_keyframe_index(video, now_sec - retain_secs)?;
    let start_sec = video[anchor].pts_sec;
    let video_slice = &video[anchor..];
    let audio_slice: Vec<&'a AudioAu> = audio.iter().filter(|a| a.pts_sec >= start_sec).collect();
    Some((video_slice, audio_slice, start_sec))
}

/// Drop video frames older than `now_sec - retain_secs`, keeping back to the
/// IDR that anchors the window. Frames with no IDR before them are dropped too:
/// no clip can start from them.
///
/// An anchor older than `max_span_secs` is given up, back to the next IDR. The
/// console sends an IDR only when asked, so without this limit the ring held the
/// whole session (measured 2026-12-13: 18 GB after 3 h 20 min).
fn evict_video(frames: &mut Vec<VideoAu>, now_sec: f64, retain_secs: f64, max_span_secs: f64) {
    let Some(mut anchor) = anchor_keyframe_index(frames, now_sec - retain_secs) else {
        frames.clear();
        return;
    };
    if frames[anchor].pts_sec < now_sec - max_span_secs {
        anchor = frames[anchor + 1..]
            .iter()
            .position(|au| au.is_keyframe)
            .map_or(frames.len(), |next| anchor + 1 + next);
    }
    frames.drain(..anchor);
}

/// Drop audio frames older than `now_sec - retain_secs` (no keyframe constraint).
///
/// Matches `encodedTapLogic.ts evictAudio`.
fn evict_audio(frames: &mut Vec<AudioAu>, now_sec: f64, retain_secs: f64) {
    let cutoff = now_sec - retain_secs;
    frames.retain(|f| f.pts_sec >= cutoff);
}

// ─────────────────────────────────────────────────────────────────────────────
// ClipRing — the stateful ring buffer (ported from EncodedTap.ts)
// ─────────────────────────────────────────────────────────────────────────────

/// Buffer a little beyond the target length so a clip always has a leading IDR.
/// Matches `EncodedTap.ts EVICT_HEADROOM_SEC = 2`.
const EVICT_HEADROOM_SEC: f64 = 2.0;
/// Cap eviction churn: prune at most ~once per second of stream time.
/// Matches `EncodedTap.ts EVICT_INTERVAL_SEC = 1`.
const EVICT_INTERVAL_SEC: f64 = 1.0;
/// Ask the console for a keyframe when the newest one is this old. A clip starts
/// at a keyframe, so this is how much longer than asked a clip can be, and with
/// [`EVICT_HEADROOM_SEC`] it bounds the ring.
const KEYFRAME_INTERVAL_SEC: f64 = 10.0;
/// Requests the console may leave unanswered before the ring gives up its anchor.
const KEYFRAME_PATIENCE: f64 = 3.0;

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
/// Eviction keeps the ring to `retain_secs + EVICT_HEADROOM_SEC`, preserving
/// the leading IDR so the buffer can always produce a decodable clip.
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
    /// PTS of the newest keyframe, or of the last request for one if that is later.
    keyframe_sec: f64,
    wants_keyframe: bool,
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
    /// Create a ring that retains at most `retain_secs` of content.
    ///
    /// FOOTGUN: `new()` wires the wall-clock source to a constant `0.0`, so the
    /// per-stream wall-clock offsets used for A/V alignment are always zero —
    /// fine for pure RTP-only tests, but it means audio that starts before the
    /// first video frame will NOT be offset correctly. Production / Phase-2
    /// wiring MUST use [`with_clock`] with a real monotonic millisecond clock.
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
            keyframe_sec: 0.0,
            wants_keyframe: false,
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
    /// `nal` must be Annex-B H.264 or AVCC; it is normalized to Annex-B and
    /// owned by the ring (the caller's buffer may be reused).
    pub fn push_video(&mut self, nal: Vec<u8>, rtp_ts: u32, keyframe: bool) {
        let wall_offset = self.stream_offset_sec_video();
        let bytes = to_annex_b(&nal);
        let pts_sec = wall_offset + self.video_clock.to_seconds(rtp_ts);

        // Extract SPS/PPS from the first keyframe that contains them.
        if keyframe && (self.sps.is_none() || self.pps.is_none()) {
            let (sps, pps) = extract_sps_pps(&bytes);
            if sps.is_some() && self.sps.is_none() {
                self.sps = sps;
            }
            if pps.is_some() && self.pps.is_none() {
                self.pps = pps;
            }
        }

        self.video.push(VideoAu {
            bytes,
            pts_sec,
            is_keyframe: keyframe,
        });
        if keyframe {
            self.keyframe_sec = pts_sec;
        } else if pts_sec - self.keyframe_sec >= KEYFRAME_INTERVAL_SEC {
            self.keyframe_sec = pts_sec;
            self.wants_keyframe = true;
        }
        self.maybe_evict(pts_sec);
    }

    /// Whether the ring needs a keyframe requested from the console since the last
    /// call. The caller sends the request.
    pub fn take_keyframe_request(&mut self) -> bool {
        std::mem::take(&mut self.wants_keyframe)
    }

    /// Buffer one encoded audio (Opus) packet.
    pub fn push_audio(&mut self, opus: Vec<u8>, rtp_ts: u32) {
        let wall_offset = self.stream_offset_sec_audio();
        let pts_sec = wall_offset + self.audio_clock.to_seconds(rtp_ts);
        self.audio.push(AudioAu {
            bytes: opus,
            pts_sec,
        });
    }

    /// Slice a keyframe-aligned clip covering the last `retain_secs` seconds.
    ///
    /// Returns `None` if no keyframe has been buffered yet (never panics).
    pub fn assemble(&self) -> Option<AssembledClip> {
        let now_sec = self.video.last().map(|f| f.pts_sec).unwrap_or(0.0);
        let (v_slice, a_refs, start_sec) =
            slice_for_clip(&self.video, &self.audio, now_sec, self.retain_secs)?;

        // Prepend SPS/PPS to the first video AU if needed (Annex-B, with start codes).
        let mut video_out: Vec<VideoAu> = Vec::with_capacity(v_slice.len());
        for (i, au) in v_slice.iter().enumerate() {
            if i == 0 && au.is_keyframe {
                let bytes = self.ensure_sps_pps(&au.bytes);
                video_out.push(VideoAu {
                    bytes,
                    pts_sec: au.pts_sec,
                    is_keyframe: true,
                });
            } else {
                video_out.push(au.clone());
            }
        }

        let audio_out: Vec<AudioAu> = a_refs.into_iter().cloned().collect();

        Some(AssembledClip {
            width: self.track_config.width,
            height: self.track_config.height,
            fps_num: self.track_config.fps_num,
            fps_den: self.track_config.fps_den,
            sps: self.sps.clone().unwrap_or_default(),
            pps: self.pps.clone().unwrap_or_default(),
            video: video_out,
            audio: audio_out,
            start_sec,
        })
    }

    /// Drop all buffered state (e.g. on disconnect / reconnect).
    pub fn clear(&mut self) {
        self.video.clear();
        self.audio.clear();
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
        let now_ms = (self.now_ms)();
        if self.origin_ms.is_none() {
            self.origin_ms = Some(now_ms);
        }
        if !self.video_started {
            self.video_started = true;
            self.video_wall_offset_sec = (now_ms - self.origin_ms.unwrap()) / 1000.0;
        }
        self.video_wall_offset_sec
    }

    /// Wall-clock offset (seconds) for the audio stream.
    /// Sets the shared origin on the first call of EITHER stream.
    fn stream_offset_sec_audio(&mut self) -> f64 {
        let now_ms = (self.now_ms)();
        if self.origin_ms.is_none() {
            self.origin_ms = Some(now_ms);
        }
        if !self.audio_started {
            self.audio_started = true;
            self.audio_wall_offset_sec = (now_ms - self.origin_ms.unwrap()) / 1000.0;
        }
        self.audio_wall_offset_sec
    }

    fn maybe_evict(&mut self, now_sec: f64) {
        if now_sec - self.last_evict_sec < EVICT_INTERVAL_SEC {
            return;
        }
        self.last_evict_sec = now_sec;
        let retain = self.retain_secs + EVICT_HEADROOM_SEC;
        let max_span = retain + KEYFRAME_PATIENCE * KEYFRAME_INTERVAL_SEC;
        evict_video(&mut self.video, now_sec, retain, max_span);
        // Keep sound back to the oldest picture kept: keyframes are rare, so that
        // can be well before the window, and a clip starting there needs its sound.
        let audio_retain = self
            .video
            .first()
            .map_or(retain, |v| retain.max(now_sec - v.pts_sec));
        evict_audio(&mut self.audio, now_sec, audio_retain);
    }

    /// Guarantee the first keyframe carries SPS (type 7) + PPS (type 8)
    /// in-band.  If the bitstream already contains them, returns a clone
    /// unchanged.  Otherwise prepends the stored copies as Annex-B NALs.
    fn ensure_sps_pps(&self, first: &[u8]) -> Vec<u8> {
        // Check if SPS (NAL type 7) is already present.
        if self.contains_nal_type(first, 7) {
            return first.to_vec();
        }
        let sps = self.sps.as_deref().unwrap_or(&[]);
        let pps = self.pps.as_deref().unwrap_or(&[]);
        let mut out = Vec::with_capacity(8 + sps.len() + pps.len() + first.len());
        if !sps.is_empty() {
            out.extend_from_slice(&[0, 0, 0, 1]);
            out.extend_from_slice(sps);
        }
        if !pps.is_empty() {
            out.extend_from_slice(&[0, 0, 0, 1]);
            out.extend_from_slice(pps);
        }
        out.extend_from_slice(first);
        out
    }

    fn contains_nal_type(&self, data: &[u8], nal_type: u8) -> bool {
        let mut i = 0usize;
        while i + 3 < data.len() {
            if data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1 {
                if (data[i + 3] & 0x1f) == nal_type {
                    return true;
                }
                i += 3;
            } else {
                i += 1;
            }
        }
        false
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
            clip.audio.iter().any(|a| a.bytes == [0xa2]),
            "0xa2 must be kept"
        );
        assert!(
            !clip.audio.iter().any(|a| a.bytes == [0xa0]),
            "0xa0 must be dropped"
        );
        assert!(
            !clip.audio.iter().any(|a| a.bytes == [0xa1]),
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
        let same_instant = clip.audio.iter().find(|a| a.bytes == [0xa2]);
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
        // so the anchor advances to the NEWEST qualifying IDR (IDR@5); evict_video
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

    /// Seconds of video held after `secs` of 60 fps stream whose only keyframe is
    /// the first frame, which is what a console sends when nobody asks for more.
    fn span_after_keyframeless_stream(ring: &mut ClipRing, secs: u32) -> f64 {
        ring.push_video(keyframe_bytes(), 0, true);
        for i in 1..secs * 60 {
            ring.push_video(delta_bytes(), i * 1500, false);
        }
        match (ring.video.first(), ring.video.last()) {
            (Some(a), Some(b)) => b.pts_sec - a.pts_sec,
            _ => 0.0,
        }
    }

    #[test]
    fn ring_stays_bounded_when_the_console_sends_no_keyframes() {
        // 2.0.1 kept every frame since the last keyframe: 18 GB after 3 h 20 min.
        let mut ring = ClipRing::new(30.0);
        let span = span_after_keyframeless_stream(&mut ring, 300);
        assert!(span <= 62.0, "ring holds {span} s");
        assert!(ring.take_keyframe_request(), "the ring asks for a keyframe");
        assert!(!ring.take_keyframe_request(), "and asks once");
    }

    #[test]
    fn ring_holds_one_keyframe_interval_past_the_window_when_requests_are_answered() {
        let mut ring = ClipRing::new(30.0);
        for i in 0..300 * 60 {
            let keyframe = i == 0 || ring.take_keyframe_request();
            let bytes = if keyframe {
                keyframe_bytes()
            } else {
                delta_bytes()
            };
            ring.push_video(bytes, i * 1500, keyframe);
        }
        let clip = ring.assemble().unwrap();
        let length = ring.video.last().unwrap().pts_sec - clip.start_sec;
        assert!((30.0..=41.0).contains(&length), "clip is {length} s");
        let held = ring.video.last().unwrap().pts_sec - ring.video[0].pts_sec;
        assert!(held <= 44.0, "ring holds {held} s");
    }

    #[test]
    fn evict_audio_drops_old_audio() {
        let mut kept: Vec<AudioAu> = vec![
            AudioAu {
                bytes: vec![1],
                pts_sec: 0.0,
            },
            AudioAu {
                bytes: vec![2],
                pts_sec: 3.0,
            },
            AudioAu {
                bytes: vec![3],
                pts_sec: 6.0,
            },
        ];
        // now=8, retain=4 → cutoff=4 → keep pts ≥ 4
        evict_audio(&mut kept, 8.0, 4.0);
        assert_eq!(kept.len(), 1);
        assert_eq!(kept[0].pts_sec, 6.0);
    }

    #[test]
    fn evict_video_preserves_leading_keyframe() {
        // Even if the IDR is older than the cutoff, it's preserved as the anchor.
        let mut kept: Vec<VideoAu> = vec![
            VideoAu {
                bytes: vec![0, 0, 0, 1, 0x65],
                pts_sec: 0.0,
                is_keyframe: true,
            },
            VideoAu {
                bytes: vec![0, 0, 0, 1, 0x41],
                pts_sec: 5.0,
                is_keyframe: false,
            },
            VideoAu {
                bytes: vec![0, 0, 0, 1, 0x41],
                pts_sec: 10.0,
                is_keyframe: false,
            },
        ];
        // now=10, retain=3 → cutoff=7. IDR@0≤7 yes → anchor=IDR@0. Keep all.
        evict_video(&mut kept, 10.0, 3.0, 60.0);
        assert_eq!(kept.len(), 3, "IDR must be preserved even though it's old");
        assert!(kept[0].is_keyframe);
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
