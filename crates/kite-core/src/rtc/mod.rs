//! Native Rust WebRTC media stack (Linux-first).
//!
//! See `docs/superpowers/plans/2026-06-19-native-rust-webrtc.md`.
//!
//! ## Architecture (hexagonal / ports-and-adapters)
//!
//! A sans-IO [`engine`] (Phase 2) orchestrates str0m and depends *only* on the
//! trait seams defined in this module — never on concrete IO or codecs. Adding
//! an OS, swapping a decoder, or evolving the Xbox protocol therefore never
//! touches engine logic. The seams:
//!
//! - [`signaling::Signaling`] — the Xbox xHome control plane (session/SDP/ICE).
//! - [`transport::Transport`] — the UDP datagram socket str0m drives.
//! - [`media::VideoDecoder`] / [`media::AudioDecoder`] — encoded AU → frames.
//! - [`media::SharedFrame`] — cross-thread render seam (engine → GL thread).
//!
//! Pure protocol (`input`, `protocol`, `clip_tap`) carries no IO and is fully
//! unit-tested. These pure modules and the trait seams compile in the **default
//! build** (no codec/transport deps), so they can be tested without the ffmpeg/
//! str0m toolchain. Only the str0m/ffmpeg-backed engine and adapters (Phase 2+)
//! are gated behind the `native-webrtc` feature, keeping the default build lean.

#![allow(dead_code)] // Phase 0 skeleton: seams defined ahead of their adapters.

pub mod media;
pub mod signaling;
pub mod transport;

// Phase 1 (pure, TDD) — added with their tasks:
pub mod clip_tap;
pub mod input;
pub mod keepalive;
pub mod options;
pub mod pad;
pub mod protocol;
pub mod stats;
pub mod stun;
pub mod watchdog;
// Phase 2+ (IO orchestration):
pub mod channels;
#[cfg(feature = "native-webrtc")]
pub mod engine;
pub mod state;

use thiserror::Error;

/// Errors surfaced by the native RTC engine. One variant per seam keeps failures
/// attributable to the layer that produced them.
#[derive(Debug, Error)]
pub enum RtcError {
    #[error("signaling error: {0}")]
    Signaling(String),
    #[error("transport error: {0}")]
    Transport(String),
    #[error("decode error: {0}")]
    Decode(String),
    #[error("session ended: {0}")]
    Ended(String),
}

pub type Result<T> = std::result::Result<T, RtcError>;

/// Lifecycle + diagnostics events the engine emits to the app layer (forwarded
/// to the UI over a Tauri event channel).
///
/// Deliberately carries **no pixel data** — decoded frames go straight to the
/// [`media::SharedFrame`] render seam in-process; shipping 1080p60 frames across the IPC
/// boundary is fatal to latency (see the render research in the plan). Only
/// control state and lightweight stats cross to the UI.
#[derive(Debug, Clone)]
pub enum RtcEvent {
    Connecting,
    Connected,
    /// Media is flowing: the first video frame was decoded, or the first audio packet
    /// arrived when no video is being decoded (audio-only, or video turned off). The
    /// host leaves its "connecting" state.
    FirstFrame,
    /// A reconnect attempt is starting (1-based attempt number).
    Reconnecting {
        attempt: u32,
    },
    Stats(StatsSnapshot),
    /// The stream is over and will not reconnect. `detail` is for logs.
    Disconnected {
        reason: EndReason,
        detail: String,
    },
}

/// Why a stream ended, for the host to choose its message from.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum EndReason {
    /// The console ended the session: powered off, standby, another user, idle kick.
    ConsoleDisconnected,
    /// Connected, but no video ever arrived.
    MediaNeverStarted,
    /// Video stopped arriving and reconnecting did not bring it back.
    MediaStalled,
    /// Could not connect, or the connection was lost and reconnecting failed.
    ConnectionFailed,
}

/// Lightweight stats sample for the diagnostics HUD (cheap to clone/serialize).
#[derive(Debug, Clone, Default)]
pub struct StatsSnapshot {
    pub bitrate_kbps: u32,
    pub fps: u32,
    /// Phase 2: received-AU count until decode (Phase 3).
    pub frames_decoded: u64,
    pub freeze_count: u32,
    /// Video packets lost, percent, from the last receiver report (0 until one).
    pub loss_pct: f32,
    /// Video interarrival jitter, milliseconds.
    pub jitter_ms: f32,
    /// Round-trip time, milliseconds (0 until measured).
    pub rtt_ms: u32,
    /// Retransmission requests (NACKs) and picture-loss requests (PLIs) sent so far
    /// for the video, this session.
    pub nacks: u64,
    pub plis: u64,
    /// Size of the last decoded frame (0 before the first).
    pub width: u32,
    pub height: u32,
}
