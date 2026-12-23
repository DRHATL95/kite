//! Native str0m WebRTC engine (offerer). Sans-IO core + dedicated-thread driver.
//!
//! Refactor of the Phase-0 spike onto the hexagonal seams: generic over
//! `S: Signaling` + `T: Transport`, emitting `RtcEvent`s instead of decoding.

use std::collections::HashSet;
use std::net::{IpAddr, SocketAddr, UdpSocket as StdUdpSocket};
use std::sync::Arc;
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::mpsc as stdmpsc;
use std::time::{Duration, Instant};

use str0m::change::SdpAnswer;
use str0m::channel::{ChannelConfig, ChannelId};
use str0m::media::{Direction, MediaKind, Mid};
use str0m::net::{Protocol, Receive};
use str0m::{Candidate, Event, IceConnectionState, Input, Output, Rtc};
use tokio::sync::{mpsc, oneshot};

use crate::rtc::clip_tap::{AssembledClip, ClipRing, VideoTrackConfig};

use super::channels::{ChannelEvent, ChannelLabel, ChannelWrite, HandshakeSequencer};
use super::keepalive::{API_KEEPALIVE_SECS, keepalive_should_stop};
use super::options::{StreamOptions, cap_video_bitrate};
use super::signaling::{IceCandidate, SessionInfo, Signaling};
use super::state::{ConnectionState, Transition};
use super::stats::{STATS_SAMPLE_MS, StatsAccumulator};
use super::stun;
use super::transport::Transport;
use super::watchdog::{
    KeyframeRecovery, MONITOR_TICK_MS, MediaWatchdog, VideoGate, WatchdogAction, WatchdogReason,
};
use super::{EndReason, Result, RtcError, RtcEvent};
use crate::rtc::input::{GamepadFrame, encode_client_metadata, encode_gamepad};
use crate::rtc::media::audio_sink::AudioSink;
use crate::rtc::media::frame_sink::SharedFrame;
use crate::rtc::media::{AccessUnit, AudioDecoder, FfmpegDecoder, OpusDecoder, VideoDecoder};
use crate::rtc::protocol::{DisconnectReason, keyframe_request};

/// How many complete video frames str0m holds back waiting for a lost one (about
/// 66 ms at 60 fps). str0m's default of 30 froze the picture for half a second on
/// every unrecovered packet (measured 2026-11-27 on Wi-Fi); past this point it is
/// better to drop the frame and ask for a keyframe (see `KeyframeRecovery`).
const VIDEO_REORDER_FRAMES: usize = 4;

const CHANNELS: [(&str, &str); 4] = [
    ("chat", "chatV1"),
    ("control", "controlV1"),
    ("message", "messageV1"),
    ("input", "1.0"),
];

/// Hiding is local. The mode also determines retention on reconnect.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum VideoMode {
    Visible,
    Hidden,
    HiddenWithClips,
}

impl VideoMode {
    fn sync_clip_ring(self, options: &StreamOptions, ring: &mut Option<ClipRing>) {
        if options.audio_only || options.clip_seconds == 0 || self == Self::Hidden {
            *ring = None;
        } else {
            ring.get_or_insert_with(|| clip_ring(options));
        }
    }
}

/// Commands the caller sends to a running engine.
pub enum EngineCommand {
    SendInput(GamepadFrame),
    Clip(oneshot::Sender<Option<AssembledClip>>),
    RequestKeyframe,
    /// Set audio playback gain (0.0 = mute, 1.0 = unity).
    SetVolume(f32),
    /// Play audio on the output device with this friendly name ("" = system default).
    SetAudioDevice(String),
    /// Hide or show video, locally: the session keeps running and the console keeps
    /// sending video, but nothing is decoded or drawn while hidden.
    /// Shown again, a keyframe is requested.
    SetVideoMode(VideoMode),
    Disconnect,
}

/// What the host can change while streaming. Kept across reconnects.
struct Live {
    volume: f32,
    audio_device: String,
    video_mode: VideoMode,
}

/// Caller-facing handle to a spawned engine. Call [`RtcHandle::take_events`] once
/// to obtain the event receiver; the command/join side can then live behind a
/// `Mutex` without holding it across `.await`.
pub struct RtcHandle {
    cmd_tx: mpsc::UnboundedSender<EngineCommand>,
    events: Option<mpsc::UnboundedReceiver<RtcEvent>>,
    join: std::thread::JoinHandle<()>,
}

impl RtcHandle {
    pub fn send_input(&self, frame: GamepadFrame) {
        let _ = self.cmd_tx.send(EngineCommand::SendInput(frame));
    }

    /// Request a retroactive clip of the last buffered seconds. Returns the
    /// assembled (keyframe-aligned) clip, or None if nothing is buffered / engine gone.
    pub async fn clip(&self) -> Option<AssembledClip> {
        self.request_clip().await.ok().flatten()
    }

    /// Like [`RtcHandle::clip`], but the reply can be awaited without borrowing the
    /// handle. It resolves to an error if the engine is gone.
    pub fn request_clip(&self) -> oneshot::Receiver<Option<AssembledClip>> {
        let (tx, rx) = oneshot::channel();
        let _ = self.cmd_tx.send(EngineCommand::Clip(tx));
        rx
    }

    /// Request a keyframe from the Xbox console by writing a keyframe-request
    /// message on the Control channel. No-ops if the engine is gone.
    pub fn request_keyframe(&self) {
        let _ = self.cmd_tx.send(EngineCommand::RequestKeyframe);
    }

    /// Set audio playback volume (0.0 = mute, 1.0 = unity). No-ops if gone.
    pub fn set_volume(&self, gain: f32) {
        let _ = self.cmd_tx.send(EngineCommand::SetVolume(gain));
    }

    /// Play audio on the output device named `name` (as `output_devices` lists it;
    /// "" = system default). A name not present plays on the default. No-ops if gone.
    pub fn set_audio_device(&self, name: &str) {
        let _ = self
            .cmd_tx
            .send(EngineCommand::SetAudioDevice(name.to_owned()));
    }

    /// Hide or show video without touching the session: sound carries on, no
    /// events are sent, and the picture returns within about one keyframe of
    /// showing it. The console still sends video while hidden (only an audio-only
    /// connect saves that bandwidth). Ignored for an audio-only stream. No-ops if gone.
    pub fn set_video_enabled(&self, enabled: bool) {
        self.set_video_mode(if enabled {
            VideoMode::Visible
        } else {
            VideoMode::Hidden
        });
    }

    pub fn set_video_mode(&self, mode: VideoMode) {
        let _ = self.cmd_tx.send(EngineCommand::SetVideoMode(mode));
    }

    /// Take sole ownership of the event stream (once). The caller (the Tauri
    /// forwarding task / the E2E test) drains it independently of the command
    /// side, so the handle can live behind a `Mutex` without holding it across
    /// `.await`.
    pub fn take_events(&mut self) -> Option<mpsc::UnboundedReceiver<RtcEvent>> {
        self.events.take()
    }

    pub fn disconnect(self) {
        let _ = self.cmd_tx.send(EngineCommand::Disconnect);
        let _ = self.join.join();
    }
}

/// Spawn the production engine on a dedicated thread (current-thread tokio
/// runtime) using XHomeSignaling + UdpTransport. `auth` must hold valid tokens.
pub fn spawn(
    auth: crate::auth::XboxAuth,
    server_id: String,
    play_path: Option<String>,
    frame_sink: Option<Arc<SharedFrame>>,
    options: StreamOptions,
) -> Result<RtcHandle> {
    spawn_with_login(
        auth,
        server_id,
        play_path,
        frame_sink,
        options,
        Arc::default(),
    )
}

/// [`spawn`], reusing the xHome login in `logins` while it is valid (and keeping
/// the one it makes), so a Play does not log in again.
pub fn spawn_with_login(
    auth: crate::auth::XboxAuth,
    server_id: String,
    play_path: Option<String>,
    frame_sink: Option<Arc<SharedFrame>>,
    options: StreamOptions,
    logins: Arc<crate::xhome::LoginCache>,
) -> Result<RtcHandle> {
    let (cmd_tx, cmd_rx) = mpsc::unbounded_channel();
    let (event_tx, events) = mpsc::unbounded_channel();
    let join = std::thread::Builder::new()
        .name("rtc-engine".into())
        .spawn(move || {
            let rt = tokio::runtime::Builder::new_current_thread()
                .enable_all()
                .build()
                .expect("engine runtime");
            rt.block_on(async move {
                if let Err(e) = drive(
                    auth,
                    logins,
                    server_id,
                    play_path,
                    cmd_rx,
                    event_tx.clone(),
                    frame_sink,
                    options,
                )
                .await
                {
                    let _ = event_tx.send(RtcEvent::Disconnected {
                        reason: EndReason::ConnectionFailed,
                        detail: e.to_string(),
                    });
                }
            });
        })
        .map_err(|e| RtcError::Transport(format!("spawn engine thread: {e}")))?;
    Ok(RtcHandle {
        cmd_tx,
        events: Some(events),
        join,
    })
}

/// Build the production seams then run the reconnect loop.
#[allow(clippy::too_many_arguments)]
async fn drive(
    auth: crate::auth::XboxAuth,
    logins: Arc<crate::xhome::LoginCache>,
    server_id: String,
    play_path: Option<String>,
    mut cmd_rx: mpsc::UnboundedReceiver<EngineCommand>,
    event_tx: mpsc::UnboundedSender<RtcEvent>,
    frame_sink: Option<Arc<SharedFrame>>,
    options: StreamOptions,
) -> Result<()> {
    let signaling = super::signaling::XHomeSignaling::connect(auth, logins).await?;
    let local_ip = discover_local_ip()?;
    let mut state = ConnectionState::new();
    let mut live = Live {
        volume: options.volume,
        audio_device: options.audio_device.clone(),
        video_mode: VideoMode::Visible,
    };

    loop {
        let _ = event_tx.send(RtcEvent::Connecting);
        // A bind failure is just another reason to (re)connect — route it through
        // the same drop/backoff path rather than aborting the engine with `?`.
        let outcome = match super::transport::UdpTransport::bind(SocketAddr::new(local_ip, 0)).await
        {
            Ok(transport) => {
                connect_and_stream(
                    &signaling,
                    &transport,
                    &server_id,
                    play_path.as_deref(),
                    &mut cmd_rx,
                    &event_tx,
                    &mut state,
                    frame_sink.clone(),
                    &options,
                    &mut live,
                )
                .await
            }
            Err(e) => SessionEnd::Dropped(EndReason::ConnectionFailed, format!("bind: {e}")),
        };

        match outcome {
            SessionEnd::UserDisconnect => return Ok(()),
            SessionEnd::ConsoleEnded(detail) => {
                // Deliberate: reconnecting would fight whoever ended it.
                let _ = event_tx.send(RtcEvent::Disconnected {
                    reason: EndReason::ConsoleDisconnected,
                    detail,
                });
                return Ok(());
            }
            SessionEnd::Dropped(reason, why) => {
                match state.on_dropped() {
                    Transition::ScheduleReconnect(d) => {
                        // Cancellable backoff: a Disconnect during the wait exits
                        // promptly instead of blocking disconnect() for up to 9s.
                        // Settings changed meanwhile are kept for the next session.
                        let wait = tokio::time::sleep(d);
                        tokio::pin!(wait);
                        loop {
                            tokio::select! {
                                _ = &mut wait => break,
                                cmd = cmd_rx.recv() => match cmd {
                                    Some(EngineCommand::Disconnect) | None => return Ok(()),
                                    Some(EngineCommand::SetVolume(gain)) => live.volume = gain,
                                    Some(EngineCommand::SetAudioDevice(name)) => {
                                        live.audio_device = name;
                                    }
                                    Some(EngineCommand::SetVideoMode(mode)) => {
                                        live.video_mode = mode;
                                    }
                                    // Input, clip and keyframe requests have no session to act on.
                                    Some(_) => {}
                                },
                            }
                        }
                        let _ = event_tx.send(RtcEvent::Reconnecting {
                            attempt: state.attempt(),
                        });
                        // NOTE: `why` is logged, not surfaced as Disconnected (transient).
                        tracing::info!(reason = %why, attempt = state.attempt(), "transient drop — reconnecting");
                        if let Err(e) = signaling.refresh().await {
                            // The connect that follows fails with the real cause.
                            tracing::warn!("credential refresh before reconnect failed: {e}");
                        }
                    }
                    Transition::GiveUp => {
                        let _ = event_tx.send(RtcEvent::Disconnected {
                            reason,
                            detail: why,
                        }); // terminal
                        return Ok(());
                    }
                }
            }
        }
    }
}

enum SessionEnd {
    UserDisconnect,
    /// The console ended the session on purpose; not retried.
    ConsoleEnded(String),
    Dropped(EndReason, String),
}

/// One connect → stream lifecycle. Returns when the session ends.
#[allow(clippy::too_many_arguments)]
async fn connect_and_stream<S: Signaling, T: Transport>(
    signaling: &S,
    transport: &T,
    server_id: &str,
    play_path: Option<&str>,
    cmd_rx: &mut mpsc::UnboundedReceiver<EngineCommand>,
    event_tx: &mpsc::UnboundedSender<RtcEvent>,
    state: &mut ConnectionState,
    frame_sink: Option<Arc<SharedFrame>>,
    options: &StreamOptions,
    live: &mut Live,
) -> SessionEnd {
    // Hide Video is local (see `VideoGate`): only an audio-only Play drops video.
    let audio_only = options.audio_only;
    match connect(
        signaling, transport, server_id, play_path, options, audio_only,
    )
    .await
    {
        Ok((rtc, session, ids, video_mid, audio_mid)) => {
            let end = stream(
                rtc, transport, signaling, &session, ids, video_mid, audio_mid, cmd_rx, event_tx,
                state, frame_sink, options, audio_only, live,
            )
            .await;
            // Tell xHome the session is over, however it ended. Without this the service
            // keeps it, and a session create right after a disconnect hangs for the full
            // timeout (measured 2026-11-16: 30 s, then the retry succeeds). Best-effort.
            if let Err(e) = signaling.end_session(&session).await {
                tracing::debug!("end_session failed (ignored): {e}");
            }
            end
        }
        Err(e) => SessionEnd::Dropped(EndReason::ConnectionFailed, format!("connect: {e}")),
    }
}

/// How long one STUN server gets to answer before the next is tried.
const STUN_TIMEOUT: Duration = Duration::from_secs(1);

/// str0m offerer setup: session, channels+media, SDP exchange, candidate trickle.
async fn connect<S: Signaling, T: Transport>(
    signaling: &S,
    transport: &T,
    server_id: &str,
    play_path: Option<&str>,
    options: &StreamOptions,
    audio_only: bool,
) -> Result<(Rtc, SessionInfo, ChannelMap, Mid, Mid)> {
    let session = signaling.create_session(server_id, play_path).await?;
    let local_addr = transport.local_addr()?;

    let mut rtc = Rtc::builder()
        .set_reordering_size_video(VIDEO_REORDER_FRAMES)
        // Loss, jitter, RTT and NACK/PLI counts for the HUD (MediaIngressStats,
        // PeerStats); the engine samples them every STATS_SAMPLE_MS.
        .set_stats_interval(Some(Duration::from_secs(1)))
        .build(Instant::now());
    rtc.add_local_candidate(
        Candidate::host(local_addr, "udp").map_err(|e| RtcError::Transport(e.to_string()))?,
    );
    // Server-reflexive candidate, so streaming works off the console's LAN.
    // str0m writes it into the offer, so the trickle below POSTs it too.
    // Best effort: without one we offer host only, as before.
    let ice_servers = signaling.ice_servers(&session).await.unwrap_or_else(|e| {
        tracing::warn!("ice_servers failed (host candidate only): {e}");
        Vec::new()
    });
    if let Some(mapped) = gather_srflx(transport, &ice_servers, STUN_TIMEOUT).await
        && mapped != local_addr
    {
        rtc.add_local_candidate(
            Candidate::server_reflexive(mapped, local_addr, "udp")
                .map_err(|e| RtcError::Transport(e.to_string()))?,
        );
    }

    let mut ids = ChannelMap::default();
    let (video_mid, audio_mid, offer_sdp, pending) = {
        let mut change = rtc.sdp_api();
        for (label, proto) in CHANNELS {
            let id = change.add_channel_with_config(ChannelConfig {
                label: label.to_string(),
                ordered: true,
                protocol: proto.to_string(),
                negotiated: None,
                ..Default::default()
            });
            ids.insert(label, id);
        }
        // Audio-only keeps the video line, as the service expects, but inactive.
        let video = if audio_only {
            Direction::Inactive
        } else {
            Direction::RecvOnly
        };
        let video_mid = change.add_media(MediaKind::Video, video, None, None, None);
        let audio_mid = change.add_media(MediaKind::Audio, Direction::SendRecv, None, None, None);
        let (offer, pending) = change
            .apply()
            .ok_or_else(|| RtcError::Signaling("empty SDP change".into()))?;
        (video_mid, audio_mid, offer.to_sdp_string(), pending)
    };
    // The cap is only a request to the console's encoder: str0m does not need to
    // know about it, so it is added to the text that is sent.
    let offer_sdp = cap_video_bitrate(&offer_sdp, options.quality.max_bitrate_kbps());

    let answer_sdp = signaling.exchange_sdp(&session, &offer_sdp).await?;
    let answer = SdpAnswer::from_sdp_string(&answer_sdp)
        .map_err(|e| RtcError::Signaling(format!("answer: {e}")))?;
    rtc.sdp_api()
        .accept_answer(pending, answer)
        .map_err(|e| RtcError::Signaling(format!("accept_answer: {e}")))?;

    // ICE rendezvous: POST our candidate(s) so Xbox replies with its own.
    for cand in extract_candidates(&offer_sdp) {
        let _ = signaling.send_ice(&session, &cand).await;
    }
    Ok((rtc, session, ids, video_mid, audio_mid))
}

/// The sans-IO loop (the spike's loop, on the seams): drain poll_output, select
/// recv/timeout/ice-tick/cmd, drive the handshake sequencer, emit events.
#[allow(clippy::too_many_arguments)]
async fn stream<S: Signaling, T: Transport>(
    mut rtc: Rtc,
    transport: &T,
    signaling: &S,
    session: &SessionInfo,
    ids: ChannelMap,
    video_mid: Mid,
    audio_mid: Mid,
    cmd_rx: &mut mpsc::UnboundedReceiver<EngineCommand>,
    event_tx: &mpsc::UnboundedSender<RtcEvent>,
    state: &mut ConnectionState,
    frame_sink: Option<Arc<SharedFrame>>,
    options: &StreamOptions,
    audio_only: bool,
    live: &mut Live,
) -> SessionEnd {
    let local_addr = match transport.local_addr() {
        Ok(a) => a,
        Err(e) => return SessionEnd::Dropped(EndReason::ConnectionFailed, e.to_string()),
    };
    let (width, height) = options.quality.dimensions();
    let mut seq = HandshakeSequencer::new(Box::new(uuid_v4)).with_dimensions(width, height);
    // Max UDP payload — a generous ceiling so an inbound datagram is never truncated.
    let mut buf = vec![0u8; 65_535];
    let started = Instant::now();
    let mut connected = false;
    let mut stats = StatsAccumulator::new();
    let mut watchdog = MediaWatchdog::new();
    let mut watchdog_armed = false;
    let mut ladder_reset = false;
    let mut last_stats_ms = 0.0_f64;
    let mut last_tick_ms = 0.0_f64;
    let mut input_seq: u32 = 0;
    let mut client_metadata_sent = false;
    let mut ice_tick = tokio::time::interval(Duration::from_millis(500));
    let mut seen_remote = HashSet::new();
    let mut keepalive_tick = tokio::time::interval(Duration::from_secs(API_KEEPALIVE_SECS));
    keepalive_tick.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
    // Consume the immediate first tick so the first real pulse lands at +30 s,
    // matching the browser's `_startApiKeepalive` delay.
    keepalive_tick.tick().await;
    let mut keepalive_on = true;
    let mut idle_tick = tokio::time::interval(Duration::from_secs(30));
    idle_tick.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
    idle_tick.tick().await; // consume the immediate first tick; first real pulse at +30 s
    let mut idle_keepalive_on = false;
    let mut media = MediaPipeline::new(
        video_mid,
        audio_mid,
        frame_sink,
        event_tx.clone(),
        audio_only,
        options,
        live,
    );

    loop {
        // (a) drain poll_output
        let timeout_at = loop {
            match rtc.poll_output() {
                Err(e) => {
                    return SessionEnd::Dropped(
                        EndReason::ConnectionFailed,
                        format!("poll_output: {e}"),
                    );
                }
                Ok(Output::Timeout(t)) => break t,
                Ok(Output::Transmit(t)) => {
                    let _ = transport.send_to(&t.contents, t.destination).await;
                }
                Ok(Output::Event(ev)) => {
                    let now_ms = started.elapsed().as_secs_f64() * 1000.0;
                    if let Some(end) = handle_event(
                        ev,
                        &mut rtc,
                        &ids,
                        &mut seq,
                        &mut media,
                        event_tx,
                        &mut connected,
                        &mut stats,
                        &mut client_metadata_sent,
                        &mut input_seq,
                        now_ms,
                    ) {
                        return end;
                    }
                    // React to an idle warning: send a micro-pulse (pulse + recenter)
                    // and start the 30 s periodic repeat. The sequence counter is shared
                    // with SendInput so it stays monotonic across all input frames.
                    if let Some(secs) = seq.take_idle_warning() {
                        tracing::info!(
                            seconds_until_kick = secs,
                            "server idle warning — sending keepalive micro-pulse"
                        );
                        let ts = started.elapsed().as_secs_f64() * 1000.0;
                        send_input_frame(
                            &mut rtc,
                            &ids,
                            &mut input_seq,
                            GamepadFrame::idle_pulse(),
                            ts,
                        );
                        send_input_frame(
                            &mut rtc,
                            &ids,
                            &mut input_seq,
                            GamepadFrame::neutral(),
                            ts,
                        );
                        idle_keepalive_on = true;
                    }
                }
            }
        };

        // (b) wait for recv / deadline / ice-tick / command
        let sleep = timeout_at.saturating_duration_since(Instant::now());
        tokio::select! {
            r = transport.recv(&mut buf) => match r {
                Ok((n, source)) => {
                    if let Ok(recv) = Receive::new(Protocol::Udp, source, local_addr, &buf[..n])
                        && rtc.handle_input(Input::Receive(Instant::now(), recv)).is_err()
                    {
                        return SessionEnd::Dropped(
                            EndReason::ConnectionFailed,
                            "handle_input recv".into(),
                        );
                    }
                }
                Err(e) => {
                    return SessionEnd::Dropped(EndReason::ConnectionFailed, e.to_string());
                }
            },
            _ = tokio::time::sleep(sleep) => {
                if rtc.handle_input(Input::Timeout(Instant::now())).is_err() {
                    return SessionEnd::Dropped(
                        EndReason::ConnectionFailed,
                        "handle_input timeout".into(),
                    );
                }
            }
            _ = ice_tick.tick() => {
                if !connected
                    && let Ok(cands) = signaling.poll_ice(session).await
                {
                    for c in unseen_candidates(&mut seen_remote, cands) {
                        if let Ok(cand) = Candidate::from_sdp_string(&c) {
                            rtc.add_remote_candidate(cand);
                        }
                    }
                }
                let t = started.elapsed().as_secs_f64() * 1000.0;

                // Reset the reconnect ladder once media flows, so a later drop retries
                // from 3 s. Reaching the console is not enough: one that connects but
                // sends nothing must run out of attempts, not be retried for ever.
                if !ladder_reset && media.flowing() {
                    ladder_reset = true;
                    state.on_connected();
                }

                // Arm the watchdog once the handshake is ready (channels up). Not
                // while nothing is decoded (audio-only, or video hidden).
                if !watchdog_armed && media.decoding() && seq.is_ready() {
                    watchdog.arm(t);
                    watchdog_armed = true;
                    // Ask for an IDR immediately so the first frame doesn't wait
                    // for the watchdog's first nudge (4 s). Cuts time-to-first-
                    // frame after a console wake / on reconnect.
                    if let Ok(bytes) = serde_json::to_vec(&keyframe_request()) {
                        apply_write(&mut rtc, &ids, &ChannelWrite {
                            label: ChannelLabel::Control,
                            bytes,
                        });
                    }
                }

                // The decoder fell back to software mid-stream: it shows nothing
                // until the next keyframe.
                if media
                    .video
                    .as_ref()
                    .is_some_and(VideoDecodeWorker::take_keyframe_request)
                    && let Ok(bytes) = serde_json::to_vec(&keyframe_request())
                {
                    apply_write(&mut rtc, &ids, &ChannelWrite {
                        label: ChannelLabel::Control,
                        bytes,
                    });
                }

                // Drive the media watchdog ~every MONITOR_TICK_MS.
                if watchdog_armed && t - last_tick_ms >= MONITOR_TICK_MS {
                    last_tick_ms = t;
                    match watchdog.tick(Some(media.video_frames()), t) {
                        Some(WatchdogAction::Nudge) => {
                            if let Ok(bytes) = serde_json::to_vec(&keyframe_request()) {
                                apply_write(&mut rtc, &ids, &ChannelWrite {
                                    label: ChannelLabel::Control,
                                    bytes,
                                });
                            }
                        }
                        Some(WatchdogAction::Recover(reason)) => {
                            let end = match reason {
                                WatchdogReason::MediaNeverStarted => EndReason::MediaNeverStarted,
                                WatchdogReason::MediaStalled => EndReason::MediaStalled,
                            };
                            return SessionEnd::Dropped(end, format!("media watchdog: {reason:?}"));
                        }
                        None => {}
                    }
                }

                // Emit real stats ~every STATS_SAMPLE_MS.
                if t - last_stats_ms >= STATS_SAMPLE_MS {
                    last_stats_ms = t;
                    stats.set_frames_decoded(media.video_frames());
                    let (width, height) = media.video_size();
                    stats.set_video_size(width, height);
                    // The clip says the size the console actually sends.
                    if width > 0
                        && let Some(ring) = media.clip_ring.as_mut()
                    {
                        ring.set_video_size(width, height);
                    }
                    stats.set_video_paused(!media.decoding());
                    let _ = event_tx.send(RtcEvent::Stats(stats.sample(t)));
                }
            }
            cmd = cmd_rx.recv() => match cmd {
                Some(EngineCommand::Disconnect) | None => return SessionEnd::UserDisconnect,
                Some(EngineCommand::SendInput(frame)) => {
                    let ts = started.elapsed().as_secs_f64() * 1000.0;
                    let bytes = encode_gamepad(&frame, input_seq, ts);
                    input_seq = input_seq.wrapping_add(1);
                    write_channel(&mut rtc, ids.get(ChannelLabel::Input), &bytes);
                }
                Some(EngineCommand::Clip(reply)) => {
                    let _ = reply.send(media.clip_ring.as_ref().and_then(ClipRing::assemble));
                }
                Some(EngineCommand::RequestKeyframe) => {
                    if let Ok(bytes) = serde_json::to_vec(&keyframe_request()) {
                        apply_write(&mut rtc, &ids, &ChannelWrite {
                            label: ChannelLabel::Control,
                            bytes,
                        });
                    }
                }
                Some(EngineCommand::SetVolume(gain)) => {
                    live.volume = gain;
                    if let Some(sink) = media.audio_sink.as_ref() {
                        sink.set_volume(gain);
                    }
                }
                Some(EngineCommand::SetAudioDevice(name)) => {
                    media.switch_audio_device(&name, live.volume);
                    live.audio_device = name;
                }
                Some(EngineCommand::SetVideoMode(mode)) => {
                    if mode != live.video_mode && !options.audio_only {
                        live.video_mode = mode;
                        mode.sync_clip_ring(options, &mut media.clip_ring);
                        if media.gate.set_hidden(mode != VideoMode::Visible) {
                            tracing::info!("video shown, keyframe requested");
                            media.publish.store(true, Ordering::Relaxed);
                            // Asked again until it arrives; the watchdog re-arms on
                            // the next tick and asks too.
                            media.keyframe_recovery.expect_keyframe();
                            if let Ok(bytes) = serde_json::to_vec(&keyframe_request()) {
                                apply_write(&mut rtc, &ids, &ChannelWrite {
                                    label: ChannelLabel::Control,
                                    bytes,
                                });
                            }
                        } else {
                            tracing::info!("video hidden (session kept)");
                            // Black, not the last frame, when it is shown again.
                            media.publish.store(false, Ordering::Relaxed);
                            if let Some(sink) = &media.frame_sink {
                                sink.clear();
                            }
                            // No frames are decoded now: that is not a stall.
                            watchdog_armed = false;
                        }
                    }
                }
            },
            _ = keepalive_tick.tick(), if keepalive_on => {
                if let Err(e) = signaling.keepalive(session).await {
                    let es = e.to_string();
                    if keepalive_should_stop(&es) {
                        tracing::info!(error = %es, "API keepalive stopping — session left provisioning state");
                        keepalive_on = false; // provisioning over; data channel is the keepalive now
                    }
                    // transient errors: keep the timer running
                }
            }
            _ = idle_tick.tick(), if idle_keepalive_on => {
                // Periodic micro-pulse repeat every 30 s while the server is warning
                // us about idleness. Pulse + recenter keeps the session alive without
                // appearing as intentional input in most games.
                tracing::debug!("idle keepalive micro-pulse (periodic)");
                let ts = started.elapsed().as_secs_f64() * 1000.0;
                send_input_frame(&mut rtc, &ids, &mut input_seq, GamepadFrame::idle_pulse(), ts);
                send_input_frame(&mut rtc, &ids, &mut input_seq, GamepadFrame::neutral(), ts);
            }
        }

        if !rtc.is_alive() {
            return SessionEnd::Dropped(EndReason::ConnectionFailed, "rtc not alive".into());
        }
    }
}

// ── Helpers ─────────────────────────────────────────────────────────────────

/// A clip buffer for this stream. It starts at the size the engine asks the console
/// for (see `dimensions_content`); the stats tick replaces that with the size
/// being decoded.
fn clip_ring(options: &StreamOptions) -> ClipRing {
    let (width, height) = options.quality.dimensions();
    let started = Instant::now();
    ClipRing::with_clock(
        f64::from(options.clip_seconds),
        VideoTrackConfig {
            width,
            height,
            ..VideoTrackConfig::default()
        },
        Box::new(move || started.elapsed().as_secs_f64() * 1000.0),
    )
}

/// Map ChannelLabel → str0m ChannelId (indexed by label discriminant).
#[derive(Default)]
struct ChannelMap([Option<ChannelId>; 4]);

impl ChannelMap {
    fn idx(l: ChannelLabel) -> usize {
        l as usize
    }

    fn insert(&mut self, label: &str, id: ChannelId) {
        if let Some(l) = ChannelLabel::from_label(label) {
            self.0[Self::idx(l)] = Some(id);
        }
    }

    fn get(&self, l: ChannelLabel) -> Option<ChannelId> {
        self.0[Self::idx(l)]
    }
}

/// Off-thread H.264 decoder. Decode (and its keyframe-sized CPU spikes) runs on
/// a dedicated thread so it never blocks the engine's str0m/network loop — that
/// inline coupling was the source of the periodic fps/connection spikes. The
/// engine hands owned access units over a channel; the worker decodes, bumps a
/// shared frame counter (read for stats + the watchdog), emits `FirstFrame`, and
/// publishes frames to the GL `frame_sink`. Dropping the worker closes the
/// channel, so the thread exits at session end.
struct VideoDecodeWorker {
    tx: stdmpsc::Sender<(Arc<[u8]>, u64, bool)>,
    frames: Arc<AtomicU64>,
    /// Last decoded frame size, `width << 32 | height` (0 before the first).
    size: Arc<AtomicU64>,
    /// The decoder changed mid-stream and needs a keyframe (see `take_keyframe_request`).
    wants_keyframe: Arc<AtomicBool>,
    _join: std::thread::JoinHandle<()>,
}

impl VideoDecodeWorker {
    /// Spawn the worker, or `None` if no H.264 decoder is available.
    fn spawn(
        frame_sink: Option<Arc<SharedFrame>>,
        event_tx: mpsc::UnboundedSender<RtcEvent>,
        announced: Arc<AtomicBool>,
        publish: Arc<AtomicBool>,
    ) -> Option<Self> {
        let mut dec = FfmpegDecoder::new_h264().ok()?;
        let (tx, rx) = stdmpsc::channel::<(Arc<[u8]>, u64, bool)>();
        let frames = Arc::new(AtomicU64::new(0));
        let frames_worker = Arc::clone(&frames);
        let size = Arc::new(AtomicU64::new(0));
        let size_worker = Arc::clone(&size);
        let wants_keyframe = Arc::new(AtomicBool::new(false));
        let wants_keyframe_worker = Arc::clone(&wants_keyframe);
        let join = std::thread::Builder::new()
            .name("rtc-decode".into())
            .spawn(move || {
                // Exits when the engine drops the sender (session end / reconnect).
                while let Ok((data, pts_micros, keyframe)) = rx.recv() {
                    let au = AccessUnit {
                        data: &data,
                        pts_micros,
                        keyframe,
                    };
                    if dec.feed(au).is_ok() {
                        while let Some(frame) = dec.poll() {
                            frames_worker.fetch_add(1, Ordering::Relaxed);
                            size_worker.store(
                                u64::from(frame.width) << 32 | u64::from(frame.height),
                                Ordering::Relaxed,
                            );
                            if !announced.swap(true, Ordering::Relaxed) {
                                tracing::info!("connect: first video frame decoded");
                                let _ = event_tx.send(RtcEvent::FirstFrame);
                            }
                            if let Some(sink) = &frame_sink
                                && publish.load(Ordering::Relaxed)
                            {
                                sink.put(frame); // hand to the GL thread; latest-wins
                            }
                        }
                        if dec.take_keyframe_request() {
                            wants_keyframe_worker.store(true, Ordering::Relaxed);
                        }
                    }
                }
            })
            .ok()?;
        Some(Self {
            tx,
            frames,
            size,
            wants_keyframe,
            _join: join,
        })
    }

    /// Queue one access unit for decode — cheap: just hands off an owned buffer.
    fn feed(&self, data: Arc<[u8]>, pts_micros: u64, keyframe: bool) {
        // Send failures mean the worker exited (session ending) — safe to drop.
        let _ = self.tx.send((data, pts_micros, keyframe));
    }

    /// Total frames decoded so far (read by the engine for stats + watchdog).
    fn frames(&self) -> u64 {
        self.frames.load(Ordering::Relaxed)
    }

    /// Whether the decoder asked for a keyframe since the last call.
    fn take_keyframe_request(&self) -> bool {
        self.wants_keyframe.swap(false, Ordering::Relaxed)
    }

    /// Width and height of the last decoded frame, (0, 0) before the first.
    fn size(&self) -> (u32, u32) {
        let packed = self.size.load(Ordering::Relaxed);
        ((packed >> 32) as u32, packed as u32)
    }
}

/// Per-session decode pipeline: H.264 → frames (off-thread, published to
/// `frame_sink`), Opus → PCM → speakers (inline; light). Decoders are `Option` so
/// a missing codec/audio device is non-fatal (the session still runs).
struct MediaPipeline {
    video_mid: Mid,
    audio_mid: Mid,
    video: Option<VideoDecodeWorker>,
    audio_dec: Option<OpusDecoder>,
    audio_sink: Option<AudioSink>,
    /// The failed sink was already replaced by a default one this session.
    audio_fallback_used: bool,
    /// `None` when clipping is off.
    clip_ring: Option<ClipRing>,
    keyframe_recovery: KeyframeRecovery,
    /// Hide Video: whether received video is decoded.
    gate: VideoGate,
    frame_sink: Option<Arc<SharedFrame>>,
    audio_only: bool,
    /// `FirstFrame` was sent for this session, by the decode thread or by audio.
    announced: Arc<AtomicBool>,
    /// Whether the decode thread may hand frames to the renderer.
    publish: Arc<AtomicBool>,
    audio_seen: bool,
    event_tx: mpsc::UnboundedSender<RtcEvent>,
}

impl MediaPipeline {
    fn new(
        video_mid: Mid,
        audio_mid: Mid,
        frame_sink: Option<Arc<SharedFrame>>,
        event_tx: mpsc::UnboundedSender<RtcEvent>,
        audio_only: bool,
        options: &StreamOptions,
        live: &Live,
    ) -> Self {
        let audio_sink = AudioSink::new(&live.audio_device)
            .or_else(|e| {
                tracing::warn!(
                    "audio device {:?} failed ({e}), using default",
                    live.audio_device
                );
                AudioSink::new("")
            })
            .ok();
        if let Some(sink) = &audio_sink {
            sink.set_volume(live.volume);
        }
        let announced = Arc::new(AtomicBool::new(false));
        // A reconnect while video is hidden keeps it hidden.
        let hidden = !audio_only && live.video_mode != VideoMode::Visible;
        let mut clip_ring = None;
        live.video_mode.sync_clip_ring(options, &mut clip_ring);
        let publish = Arc::new(AtomicBool::new(!hidden));
        Self {
            video_mid,
            audio_mid,
            video: if audio_only {
                None
            } else {
                VideoDecodeWorker::spawn(
                    frame_sink.clone(),
                    event_tx.clone(),
                    Arc::clone(&announced),
                    Arc::clone(&publish),
                )
            },
            audio_dec: OpusDecoder::new_48k_stereo().ok(),
            audio_sink,
            audio_fallback_used: false,
            clip_ring,
            keyframe_recovery: KeyframeRecovery::default(),
            gate: VideoGate::new(hidden),
            frame_sink,
            audio_only,
            announced,
            publish,
            audio_seen: false,
            event_tx,
        }
    }

    /// Move playback to the device named `name`, at `volume`. If it can't be
    /// opened the current output keeps playing.
    fn switch_audio_device(&mut self, name: &str, volume: f32) {
        match AudioSink::new(name) {
            Ok(sink) => {
                sink.set_volume(volume);
                self.audio_sink = Some(sink);
                self.audio_fallback_used = false;
            }
            Err(e) => tracing::warn!("audio device {name:?} failed ({e}), keeping current output"),
        }
    }

    /// Replace a sink whose stream failed (its device went away) with one on the
    /// system default, keeping the volume, so sound carries on.
    // ponytail: once per session (a new device choice re-arms it); retry on a
    // timer if a default device that keeps failing turns out to matter.
    fn recover_audio(&mut self) {
        let Some(old) = self.audio_sink.as_ref() else {
            return;
        };
        if !old.failed() || self.audio_fallback_used {
            return;
        }
        self.audio_fallback_used = true;
        let volume = old.volume();
        tracing::warn!("audio output failed, reopening on the system default");
        match AudioSink::new("") {
            Ok(sink) => {
                sink.set_volume(volume);
                self.audio_sink = Some(sink);
            }
            Err(e) => tracing::warn!("reopening audio on the default device failed: {e}"),
        }
    }

    /// Whether received video is being decoded: not audio-only, and not hidden.
    fn decoding(&self) -> bool {
        !self.audio_only && !self.gate.hidden()
    }

    /// Whether the media this session is meant to play has started arriving: video,
    /// or sound when no video is being decoded.
    fn flowing(&self) -> bool {
        if self.decoding() {
            self.video_frames() > 0
        } else {
            self.audio_seen
        }
    }

    /// Frames decoded so far by the video worker (0 if no decoder).
    fn video_frames(&self) -> u64 {
        self.video.as_ref().map(|v| v.frames()).unwrap_or(0)
    }

    /// Size of the frames being decoded, (0, 0) before the first or with no decoder.
    fn video_size(&self) -> (u32, u32) {
        self.video.as_ref().map_or((0, 0), VideoDecodeWorker::size)
    }
}

/// Handle one str0m Event; `Some(end)` means the session is over.
#[allow(clippy::too_many_arguments)]
fn handle_event(
    ev: Event,
    rtc: &mut Rtc,
    ids: &ChannelMap,
    seq: &mut HandshakeSequencer,
    media: &mut MediaPipeline,
    event_tx: &mpsc::UnboundedSender<RtcEvent>,
    connected: &mut bool,
    stats: &mut StatsAccumulator,
    client_metadata_sent: &mut bool,
    input_seq: &mut u32,
    now_ms: f64,
) -> Option<SessionEnd> {
    match ev {
        Event::IceConnectionStateChange(IceConnectionState::Connected) => {
            tracing::info!(
                after_signalling_ms = now_ms as u64,
                "connect: ICE connected"
            );
        }
        Event::Connected => {
            *connected = true;
            // DTLS (and so SRTP) is up: the host's `Connected`.
            tracing::info!(
                after_signalling_ms = now_ms as u64,
                "connect: DTLS up, Connected emitted"
            );
            let _ = event_tx.send(RtcEvent::Connected);
        }
        // The 4 channels were registered at offer time (connect()); their str0m ids
        // are already in ChannelMap, so route by label and ignore the event's id.
        Event::ChannelOpen(_id, label) => {
            if let Some(l) = ChannelLabel::from_label(&label) {
                for w in seq.on_event(ChannelEvent::Opened(l)) {
                    apply_write(rtc, ids, &w);
                }
                // Send the 15-byte client-metadata packet once when the input channel
                // opens. The browser sends this on GamepadPoller's first tick; the
                // native engine must send it here to initialise the channel identically.
                if l == ChannelLabel::Input && !*client_metadata_sent {
                    *client_metadata_sent = true;
                    let bytes = encode_client_metadata(*input_seq, now_ms);
                    *input_seq = input_seq.wrapping_add(1);
                    write_channel(rtc, ids.get(ChannelLabel::Input), &bytes);
                }
            }
        }
        Event::ChannelData(cd) => {
            if let Some(l) = label_for(ids, cd.id) {
                for w in seq.on_event(ChannelEvent::Inbound {
                    label: l,
                    data: cd.data,
                }) {
                    apply_write(rtc, ids, &w);
                }
            }
            if let Some(reason) = seq.take_disconnect() {
                return Some(SessionEnd::ConsoleEnded(match reason {
                    DisconnectReason::Other(text) => text,
                    other => format!("{other:?}"),
                }));
            }
        }
        Event::MediaData(data) => {
            if data.mid == media.video_mid {
                stats.record_video_bytes(data.data.len());
                let pts = media_time_micros(&data);
                let v_rtp = (pts as i128 * 9 / 100) as u32; // µs → 90 kHz ticks
                if let Some(ring) = media.clip_ring.as_mut() {
                    ring.push_video(Arc::clone(&data.data), v_rtp, data.is_keyframe());
                }
                // Hand the access unit to the decode thread (non-blocking) so the
                // engine loop keeps draining the socket. Decode, the frame
                // counter, FirstFrame, and GL publishing all happen on the worker.
                if let Some(v) = &media.video
                    && media.gate.decode(data.is_keyframe())
                {
                    v.feed(Arc::clone(&data.data), pts, data.is_keyframe());
                }
                if media
                    .keyframe_recovery
                    .on_frame(data.contiguous, data.is_keyframe(), now_ms)
                    && let Ok(bytes) = serde_json::to_vec(&keyframe_request())
                {
                    apply_write(
                        rtc,
                        ids,
                        &ChannelWrite {
                            label: ChannelLabel::Control,
                            bytes,
                        },
                    );
                }
            } else if data.mid == media.audio_mid {
                if !media.audio_seen {
                    tracing::info!(after_signalling_ms = now_ms as u64, "connect: first audio");
                }
                media.audio_seen = true;
                // With no video being decoded, sound is what tells the host the
                // stream is up.
                if !media.decoding() && !media.announced.swap(true, Ordering::Relaxed) {
                    let _ = media.event_tx.send(RtcEvent::FirstFrame);
                }
                let a_pts = media_time_micros(&data);
                let a_rtp = (a_pts as i128 * 48 / 1000) as u32; // µs → 48 kHz ticks
                if let Some(ring) = media.clip_ring.as_mut() {
                    ring.push_audio(Arc::clone(&data.data), a_rtp);
                }
                media.recover_audio();
                if let (Some(dec), Some(sink)) =
                    (media.audio_dec.as_mut(), media.audio_sink.as_ref())
                    && let Ok(pcm) = dec.decode(&data.data, a_pts)
                {
                    sink.submit(&pcm);
                }
            }
        }
        Event::MediaIngressStats(s) if s.mid == media.video_mid => {
            stats.record_ingress(s.loss, s.jitter, s.rtt, s.nacks, s.plis);
        }
        Event::PeerStats(p) => {
            // The ICE pair's STUN round trip, as 1.x shows (currentRoundTripTime):
            // the console sends nothing RTP-based to time on a receive-only stream.
            let ice_rtt = p
                .selected_candidate_pair
                .and_then(|pair| pair.current_round_trip_time);
            if let Some(rtt) = ice_rtt.or(p.rtt) {
                stats.record_rtt(rtt);
            }
        }
        _ => {}
    }
    None
}

fn apply_write(rtc: &mut Rtc, ids: &ChannelMap, w: &ChannelWrite) {
    write_channel(rtc, ids.get(w.label), &w.bytes);
}

fn write_channel(rtc: &mut Rtc, id: Option<ChannelId>, bytes: &[u8]) {
    if let Some(id) = id
        && let Some(mut ch) = rtc.channel(id)
    {
        let _ = ch.write(true, bytes);
    }
}

/// Send a single gamepad frame on the Input channel, advancing the shared
/// sequence counter. Reuses the same `input_seq` used by `SendInput` so the
/// sequence is monotonic across all input frames.
fn send_input_frame(
    rtc: &mut Rtc,
    ids: &ChannelMap,
    seq: &mut u32,
    frame: GamepadFrame,
    ts_ms: f64,
) {
    let bytes = encode_gamepad(&frame, *seq, ts_ms);
    *seq = seq.wrapping_add(1);
    write_channel(rtc, ids.get(ChannelLabel::Input), &bytes);
}

fn label_for(ids: &ChannelMap, id: ChannelId) -> Option<ChannelLabel> {
    [
        ChannelLabel::Chat,
        ChannelLabel::Control,
        ChannelLabel::Message,
        ChannelLabel::Input,
    ]
    .into_iter()
    .find(|&l| ids.get(l) == Some(id))
}

fn extract_candidates(sdp: &str) -> Vec<String> {
    let mut out = Vec::new();
    for line in sdp.lines() {
        if let Some(c) = line.strip_prefix("a=")
            && c.starts_with("candidate:")
            && !out.iter().any(|x| x == c)
        {
            out.push(c.to_string());
        }
    }
    out
}

/// The candidates in `cands` not passed on before. xHome's poll returns every
/// candidate it holds each time, so without this str0m is handed the same ones
/// again on every tick.
fn unseen_candidates(seen: &mut HashSet<String>, cands: Vec<IceCandidate>) -> Vec<String> {
    cands
        .into_iter()
        .map(|c| c.candidate)
        .filter(|c| seen.insert(c.clone()))
        .collect()
}

fn discover_local_ip() -> Result<IpAddr> {
    let s = StdUdpSocket::bind("0.0.0.0:0").map_err(|e| RtcError::Transport(e.to_string()))?;
    s.connect("8.8.8.8:80")
        .map_err(|e| RtcError::Transport(e.to_string()))?;
    Ok(s.local_addr()
        .map_err(|e| RtcError::Transport(e.to_string()))?
        .ip())
}

/// MediaData RTP media-time → microseconds (best-effort; real A/V sync is Phase 5).
fn media_time_micros(data: &str0m::media::MediaData) -> u64 {
    data.time.as_micros()
}

fn uuid_v4() -> String {
    let mut b = [0u8; 16];
    getrandom::fill(&mut b).expect("OS RNG");
    b[6] = (b[6] & 0x0f) | 0x40;
    b[8] = (b[8] & 0x3f) | 0x80;
    b.iter()
        .enumerate()
        .map(|(i, x)| {
            let sep = matches!(i, 4 | 6 | 8 | 10);
            format!("{}{:02x}", if sep { "-" } else { "" }, x)
        })
        .collect()
}

/// Ask each `stun:` server in turn for our public address on `transport`'s socket.
/// Stops at the first answer; `per_server` bounds resolve + request + reply.
/// Runs before str0m starts, so nothing else is reading the socket yet and any
/// packet that isn't our Binding response can safely be dropped.
async fn gather_srflx<T: Transport>(
    transport: &T,
    urls: &[String],
    per_server: Duration,
) -> Option<SocketAddr> {
    let local = transport.local_addr().ok()?;
    for url in urls {
        let Some((host, port)) = stun::parse_stun_url(url) else {
            continue;
        };
        let mut txid = [0u8; 12];
        getrandom::fill(&mut txid).ok()?;
        let ask = async {
            let server = tokio::net::lookup_host((host.as_str(), port))
                .await
                .ok()?
                .find(|a| a.is_ipv4() == local.is_ipv4())?;
            transport
                .send_to(&stun::binding_request(txid), server)
                .await
                .ok()?;
            let mut buf = [0u8; 1500];
            loop {
                let (n, _) = transport.recv(&mut buf).await.ok()?;
                if let Some(mapped) = stun::parse_binding_response(&buf[..n], &txid) {
                    return Some(mapped);
                }
            }
        };
        if let Ok(Some(mapped)) = tokio::time::timeout(per_server, ask).await {
            tracing::info!(%mapped, server = %url, "STUN: server-reflexive address");
            return Some(mapped);
        }
        tracing::debug!(server = %url, "STUN: no answer");
    }
    tracing::info!("STUN: no server answered — host candidate only");
    None
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::rtc::transport::UdpTransport;
    use tokio::net::UdpSocket;

    #[test]
    fn video_modes_release_or_preserve_clips_across_hides_and_reconnects() {
        let mut options = StreamOptions::default();
        let mut ring = None;
        VideoMode::Visible.sync_clip_ring(&options, &mut ring);
        ring.as_mut()
            .unwrap()
            .push_video(vec![0, 0, 0, 1, 0x65], 0, true);
        VideoMode::HiddenWithClips.sync_clip_ring(&options, &mut ring);
        assert!(ring.as_ref().unwrap().assemble().is_some());
        VideoMode::Visible.sync_clip_ring(&options, &mut ring);
        assert!(ring.as_ref().unwrap().assemble().is_some());
        VideoMode::Hidden.sync_clip_ring(&options, &mut ring);
        assert!(ring.is_none());
        VideoMode::Hidden.sync_clip_ring(&options, &mut ring);
        assert!(ring.is_none());
        VideoMode::Visible.sync_clip_ring(&options, &mut ring);
        assert!(ring.as_ref().unwrap().assemble().is_none());
        ring = None;
        VideoMode::HiddenWithClips.sync_clip_ring(&options, &mut ring);
        assert!(ring.is_some());
        options.audio_only = true;
        VideoMode::HiddenWithClips.sync_clip_ring(&options, &mut ring);
        assert!(ring.is_none());
        options.audio_only = false;
        options.clip_seconds = 0;
        VideoMode::Visible.sync_clip_ring(&options, &mut ring);
        assert!(ring.is_none());
    }

    const MAPPED: &str = "203.0.113.7:40000";

    /// A Binding Success Response carrying XOR-MAPPED-ADDRESS `addr` (IPv4).
    fn success(txid: &[u8], addr: SocketAddr) -> Vec<u8> {
        let SocketAddr::V4(a) = addr else {
            panic!("v4 only")
        };
        let mut m = vec![0x01, 0x01, 0x00, 0x0c, 0x21, 0x12, 0xa4, 0x42];
        m.extend_from_slice(txid);
        m.extend_from_slice(&[0x00, 0x20, 0x00, 0x08, 0x00, 0x01]);
        m.extend_from_slice(&(a.port() ^ 0x2112).to_be_bytes());
        let ip = u32::from(*a.ip()) ^ 0x2112_a442;
        m.extend_from_slice(&ip.to_be_bytes());
        m
    }

    /// A fake STUN server answering one request; `junk_first` sends a response
    /// for another txid before the real one.
    async fn fake_stun(junk_first: bool) -> String {
        let s = UdpSocket::bind("127.0.0.1:0").await.unwrap();
        let url = format!("stun:{}", s.local_addr().unwrap());
        tokio::spawn(async move {
            let mut buf = [0u8; 64];
            let (n, from) = s.recv_from(&mut buf).await.unwrap();
            assert_eq!(n, 20);
            let txid = buf[8..20].to_vec();
            if junk_first {
                let mut other = txid.clone();
                other[0] ^= 0xff;
                s.send_to(&success(&other, "198.51.100.1:1".parse().unwrap()), from)
                    .await
                    .unwrap();
                s.send_to(b"not stun", from).await.unwrap();
            }
            s.send_to(&success(&txid, MAPPED.parse().unwrap()), from)
                .await
                .unwrap();
        });
        url
    }

    /// Bound but never answers.
    async fn silent() -> (UdpSocket, String) {
        let s = UdpSocket::bind("127.0.0.1:0").await.unwrap();
        let url = format!("stun:{}", s.local_addr().unwrap());
        (s, url)
    }

    async fn transport() -> UdpTransport {
        UdpTransport::bind("127.0.0.1:0".parse().unwrap())
            .await
            .unwrap()
    }

    const T: Duration = Duration::from_millis(300);

    #[tokio::test]
    async fn gather_answering_server() {
        let urls = vec![fake_stun(false).await];
        let got = gather_srflx(&transport().await, &urls, T).await;
        assert_eq!(got, Some(MAPPED.parse().unwrap()));
    }

    #[tokio::test]
    async fn gather_falls_through_silent_and_unresolvable() {
        let (_s, quiet) = silent().await;
        let urls = vec![
            "stun:no-such-host.invalid:3478".to_string(),
            quiet,
            fake_stun(false).await,
        ];
        let got = gather_srflx(&transport().await, &urls, T).await;
        assert_eq!(got, Some(MAPPED.parse().unwrap()));
    }

    #[test]
    fn only_unseen_candidates_are_passed_on() {
        let cand = |s: &str| IceCandidate {
            candidate: s.to_string(),
            sdp_mid: "0".to_string(),
            sdp_m_line_index: 0,
        };
        let mut seen = HashSet::new();
        let first = unseen_candidates(&mut seen, vec![cand("a"), cand("b"), cand("a")]);
        assert_eq!(first, ["a", "b"]);
        // xHome returns the whole list again on the next poll.
        let second = unseen_candidates(&mut seen, vec![cand("a"), cand("b"), cand("c")]);
        assert_eq!(second, ["c"]);
    }

    #[tokio::test]
    async fn gather_none_answer_within_bound() {
        let (_a, a) = silent().await;
        let (_b, b) = silent().await;
        let start = Instant::now();
        let got = gather_srflx(&transport().await, &[a, b], T).await;
        assert_eq!(got, None);
        assert!(start.elapsed() < T * 2 + Duration::from_millis(500));
    }

    #[tokio::test]
    async fn gather_skips_turn_urls() {
        let stun = fake_stun(false).await;
        let turn = stun.replacen("stun:", "turn:", 1);
        let got = gather_srflx(&transport().await, &[turn], T).await;
        assert_eq!(got, None);
    }

    #[tokio::test]
    async fn gather_ignores_non_matching_packets() {
        let urls = vec![fake_stun(true).await];
        let got = gather_srflx(&transport().await, &urls, T).await;
        assert_eq!(got, Some(MAPPED.parse().unwrap()));
    }

    /// str0m writes every local candidate, srflx included, into the offer, so
    /// `extract_candidates` POSTs it to xHome with the host one.
    #[test]
    fn srflx_candidate_lands_in_offer() {
        let mut rtc = Rtc::builder().build(Instant::now());
        let base: SocketAddr = "192.168.1.10:50000".parse().unwrap();
        rtc.add_local_candidate(Candidate::host(base, "udp").unwrap());
        rtc.add_local_candidate(
            Candidate::server_reflexive(MAPPED.parse().unwrap(), base, "udp").unwrap(),
        );
        let mut change = rtc.sdp_api();
        change.add_channel("chat".into());
        let (offer, _) = change.apply().unwrap();
        let cands = extract_candidates(&offer.to_sdp_string());
        assert!(cands.iter().any(|c| c.contains("typ host")), "{cands:?}");
        assert!(
            cands
                .iter()
                .any(|c| c.contains("203.0.113.7 40000 typ srflx")),
            "{cands:?}"
        );
    }
}
