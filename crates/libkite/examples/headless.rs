//! Headless stream through the C ABI: sign in from the keychain, connect to the first
//! console (or `XBOX_SERVER_ID`), count decoded frames for `KITE_HEADLESS_SECONDS`
//! (default 15), disconnect. Nothing is drawn.
//!
//! A connected controller drives the console while it runs.
//!
//! Options: `KITE_QUALITY` = auto | high | medium | low, `KITE_AUDIO_ONLY=1`,
//! `KITE_VIDEO_OFF_AT=<seconds>` to turn video off part-way and back on
//! `KITE_VIDEO_OFF_FOR` seconds later (default 5).
//! `KITE_CLIP_AT=<seconds>` to save a clip then, into `KITE_CLIP_DIR` (default
//! `kite-clips` in the temp folder), holding `KITE_CLIP_SECONDS` (default 30).
//! `KITE_AUDIO_DEVICE=<name>` to play sound on that output device (the names are
//! printed at startup as `AudioOutputs`), and `KITE_AUDIO_SWITCH_AT=<seconds>` to
//! switch to `KITE_AUDIO_SWITCH_TO` (default: the system default) then.
//!
//! Talks to the real console, so it only runs with `XBOX_E2E=1`:
//! `XBOX_E2E=1 cargo run -p libkite --features native-webrtc --example headless`
//! Exit code 0 means media arrived: frames were decoded, or sound in audio-only.

use std::ffi::{CStr, CString, c_void};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Mutex, PoisonError};
use std::time::{Duration, Instant};

use libkite::{
    KiteConnectOptions, KiteEvent, KiteEventKind, KiteQuality, KiteStatus, kite_connect,
    kite_disconnect, kite_free, kite_list_audio_outputs, kite_list_consoles, kite_new,
    kite_save_clip, kite_set_audio_device, kite_set_video_enabled,
};

static FRAMES: AtomicU64 = AtomicU64::new(0);
static FAILED: AtomicBool = AtomicBool::new(false);
static MEDIA: AtomicBool = AtomicBool::new(false);
static CONSOLES: Mutex<Option<String>> = Mutex::new(None);

unsafe extern "C" fn on_event(_user: *mut c_void, event: *const KiteEvent) {
    // SAFETY: libkite passes a valid event for the duration of this call.
    let event = unsafe { &*event };
    let text = if event.text.is_null() {
        String::new()
    } else {
        // SAFETY: non-null `text` is NUL-terminated and valid during the callback.
        unsafe { CStr::from_ptr(event.text) }
            .to_string_lossy()
            .into_owned()
    };
    match event.kind {
        KiteEventKind::Consoles => {
            *CONSOLES.lock().unwrap_or_else(PoisonError::into_inner) = Some(text)
        }
        KiteEventKind::Stats => {
            FRAMES.store(event.frames_decoded, Ordering::Relaxed);
            println!(
                "stats: {} fps, {} kbps, {} frames, {} freezes, {}x{}, loss {:.1}%, jitter {:.1} ms, rtt {} ms, {} nacks, {} plis",
                event.fps,
                event.bitrate_kbps,
                event.frames_decoded,
                event.freeze_count,
                event.width,
                event.height,
                event.loss_pct,
                event.jitter_ms,
                event.rtt_ms,
                event.nacks,
                event.plis
            );
        }
        KiteEventKind::Error => {
            FAILED.store(true, Ordering::Relaxed);
            println!("error: {text}");
        }
        KiteEventKind::FirstFrame => {
            MEDIA.store(true, Ordering::Relaxed);
            println!("FirstFrame");
        }
        KiteEventKind::Disconnected => println!("Disconnected ({:?}) {text}", event.end_reason),
        kind => println!("{kind:?} {text}"),
    }
}

/// First `serverId` in the console list JSON, without pulling a JSON crate into the
/// example: the field is a plain identifier string.
fn first_server_id(json: &str) -> Option<String> {
    let rest = json.split_once("\"serverId\":\"")?.1;
    Some(rest.split_once('"')?.0.to_owned())
}

fn main() {
    if std::env::var("XBOX_E2E").as_deref() != Ok("1") {
        println!("skipped: set XBOX_E2E=1 to stream from the real console");
        return;
    }
    // The engine's own log (STUN, ICE, decode); RUST_LOG overrides the level.
    tracing_subscriber::fmt()
        .with_env_filter(
            tracing_subscriber::EnvFilter::try_from_default_env()
                .unwrap_or_else(|_| tracing_subscriber::EnvFilter::new("info")),
        )
        .init();
    let seconds = std::env::var("KITE_HEADLESS_SECONDS")
        .ok()
        .and_then(|v| v.parse().ok())
        .unwrap_or(15);

    // What libkite's input thread will find. With none, the session sends neutral
    // input about once a second.
    match gilrs::Gilrs::new() {
        Ok(pads) => {
            let names: Vec<String> = pads.gamepads().map(|(_, p)| p.name().to_owned()).collect();
            println!("controllers: {names:?}");
        }
        Err(e) => println!("controllers: unavailable ({e})"),
    }

    let engine = kite_new(Some(on_event), std::ptr::null_mut());
    assert_ne!(engine, 0, "kite_new failed");
    // Printed as `AudioOutputs [...]` when it arrives.
    assert_eq!(kite_list_audio_outputs(engine), KiteStatus::Ok);

    let server_id = std::env::var("XBOX_SERVER_ID").ok().or_else(|| {
        assert_eq!(kite_list_consoles(engine), KiteStatus::Ok);
        let deadline = Instant::now() + Duration::from_secs(30);
        while Instant::now() < deadline && !FAILED.load(Ordering::Relaxed) {
            if let Some(json) = CONSOLES
                .lock()
                .unwrap_or_else(PoisonError::into_inner)
                .take()
            {
                return first_server_id(&json);
            }
            std::thread::sleep(Duration::from_millis(50));
        }
        None
    });

    let mut ok = false;
    if let Some(server_id) = server_id {
        let server_id = CString::new(server_id).expect("server id has no NUL");
        let audio_device = std::env::var("KITE_AUDIO_DEVICE")
            .ok()
            .map(|name| CString::new(name).expect("device name has no NUL"));
        // SAFETY: `server_id` is a valid NUL-terminated string for the call.
        let options = KiteConnectOptions {
            quality: match std::env::var("KITE_QUALITY").as_deref() {
                Ok("high") => KiteQuality::High,
                Ok("medium") => KiteQuality::Medium,
                Ok("low") => KiteQuality::Low,
                _ => KiteQuality::Auto,
            } as u32,
            audio_only: u8::from(std::env::var("KITE_AUDIO_ONLY").as_deref() == Ok("1")),
            volume: 1.0,
            clip_seconds: std::env::var("KITE_CLIP_SECONDS")
                .ok()
                .and_then(|v| v.parse().ok())
                .unwrap_or(30),
            audio_device: audio_device
                .as_ref()
                .map_or(std::ptr::null(), |name| name.as_ptr()),
        };
        println!("options: {options:?}");
        // SAFETY: both pointers are valid for the call.
        let status = unsafe { kite_connect(engine, server_id.as_ptr(), &options) };
        assert_eq!(status, KiteStatus::Ok);
        let video_off_at: Option<u64> = std::env::var("KITE_VIDEO_OFF_AT")
            .ok()
            .and_then(|v| v.parse().ok());
        let video_off_for: u64 = std::env::var("KITE_VIDEO_OFF_FOR")
            .ok()
            .and_then(|v| v.parse().ok())
            .unwrap_or(5);
        let clip_at: Option<u64> = std::env::var("KITE_CLIP_AT")
            .ok()
            .and_then(|v| v.parse().ok());
        let clip_dir = std::env::var("KITE_CLIP_DIR").unwrap_or_else(|_| {
            std::env::temp_dir()
                .join("kite-clips")
                .to_string_lossy()
                .into_owned()
        });
        let clip_dir = CString::new(clip_dir).expect("clip folder has no NUL");
        let audio_switch_at: Option<u64> = std::env::var("KITE_AUDIO_SWITCH_AT")
            .ok()
            .and_then(|v| v.parse().ok());
        let audio_switch_to =
            CString::new(std::env::var("KITE_AUDIO_SWITCH_TO").unwrap_or_default())
                .expect("device name has no NUL");
        for second in 0..seconds {
            if Some(second) == clip_at {
                // SAFETY: `clip_dir` is a valid NUL-terminated string for the call.
                println!("clip: {:?}", unsafe {
                    kite_save_clip(engine, clip_dir.as_ptr())
                });
            }
            if Some(second) == audio_switch_at {
                // SAFETY: `audio_switch_to` is a valid NUL-terminated string for the call.
                println!("audio device: {:?}", unsafe {
                    kite_set_audio_device(engine, audio_switch_to.as_ptr())
                });
            }
            if Some(second) == video_off_at {
                println!("video off: {:?}", kite_set_video_enabled(engine, false));
            }
            if Some(second) == video_off_at.map(|at| at + video_off_for) {
                println!("video on: {:?}", kite_set_video_enabled(engine, true));
            }
            std::thread::sleep(Duration::from_secs(1));
        }
        ok = MEDIA.load(Ordering::Relaxed)
            && (options.audio_only == 1 || FRAMES.load(Ordering::Relaxed) > 0);
        println!("disconnect: {:?}", kite_disconnect(engine));
    } else {
        println!("no console to connect to");
    }
    assert_eq!(kite_free(engine), KiteStatus::Ok);
    println!("frames decoded: {}", FRAMES.load(Ordering::Relaxed));
    std::process::exit(if ok { 0 } else { 1 });
}
