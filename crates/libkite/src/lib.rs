//! libkite: the Kite engine behind a C ABI.
//!
//! Rules of the boundary:
//! - An engine is named by a [`KiteHandle`] number, never a pointer. A stale or
//!   already-freed handle is reported as [`KiteStatus::InvalidHandle`]; it cannot crash.
//! - Every command except [`kite_free`] returns at once. Results arrive later through
//!   the event callback, on a libkite thread: the host marshals them to its UI thread.
//! - [`kite_free`] waits for the stream to close on the console and for libkite's
//!   threads to stop. Once it returns, the callback is never called again.
//! - `KiteEvent.text` is only valid for the duration of the callback.
//!
//! The same rules are repeated in the generated header (see `cbindgen.toml`), because
//! that is the only file a host author reads.
//!
//! Video is drawn by libkite into a GL context the host owns: see `kite_gl_init`.

use std::cell::{Cell, RefCell};
use std::collections::HashMap;
use std::ffi::{CStr, CString, c_char, c_void};
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::{Arc, LazyLock, Mutex, PoisonError};
use std::time::Duration;

use kite_core::auth::XboxAuth;
#[cfg(feature = "native-webrtc")]
use kite_core::rtc::media::frame_sink::SharedFrame;
use kite_core::rtc::options::{MAX_CLIP_SECONDS, Quality, StreamOptions};
use kite_core::rtc::pad::Mapping;
use kite_core::xhome::{LoginCache, XHomeClient};

#[cfg(feature = "native-webrtc")]
mod gl;
mod input;
#[cfg(any(test, feature = "native-webrtc"))]
mod session;

/// Names one engine. 0 is never a valid handle.
pub type KiteHandle = u64;

#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum KiteStatus {
    Ok = 0,
    /// The handle is 0, was never issued, or was already freed.
    InvalidHandle = 1,
    /// A pointer argument was null or not valid UTF-8.
    InvalidArgument = 2,
    /// There is no session to act on.
    NotConnected = 3,
    /// This build of libkite has no media stack.
    Unsupported = 4,
    /// See `kite_last_error`.
    Failed = 5,
    /// `kite_key` was given a key that does not drive the controller. Nothing was
    /// recorded; the host should treat the key as its own.
    Unmapped = 6,
}

#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum KiteEventKind {
    /// `text` is the URL to open in the user's browser.
    SignInUrl = 1,
    SignedIn = 2,
    SignedOut = 3,
    /// `text` is a JSON array of consoles (serverId, deviceName, consoleType,
    /// powerState, isDevKit, playPath).
    Consoles = 4,
    Connecting = 5,
    Connected = 6,
    FirstFrame = 7,
    /// `attempt` is the 1-based reconnect attempt.
    Reconnecting = 8,
    /// About every 2 s: `bitrate_kbps`, `fps`, `frames_decoded`, `freeze_count`,
    /// `loss_pct`, `jitter_ms`, `rtt_ms`, `nacks`, `plis`, `width` and `height`.
    Stats = 9,
    /// The session ended. `text` is the reason.
    Disconnected = 10,
    /// A command failed. `text` is the message.
    Error = 11,
    /// `kite_save_clip` wrote a clip. `text` is the path of the MP4.
    ClipSaved = 12,
    /// `text` is a JSON array of the names of the audio output devices, for
    /// `KiteConnectOptions.audio_device` and `kite_set_audio_device`.
    AudioOutputs = 13,
}

/// Why a stream ended. Set on `Disconnected` events; `text` has the detail for logs.
#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum KiteEndReason {
    /// Not a `Disconnected` event.
    None = 0,
    /// `kite_disconnect` was called.
    HostClosed = 1,
    /// The console ended the session: powered off, standby, another user, idle kick.
    ConsoleDisconnected = 2,
    /// Connected, but no video ever arrived.
    MediaNeverStarted = 3,
    /// Video stopped arriving and reconnecting did not bring it back.
    MediaStalled = 4,
    /// Could not connect, or the connection was lost and reconnecting failed.
    ConnectionFailed = 5,
}

/// Values for `KiteConnectOptions.quality`.
#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum KiteQuality {
    /// 1080p, no bitrate cap.
    Auto = 0,
    /// 1080p, 15 Mbit/s.
    High = 1,
    /// 720p, 8 Mbit/s.
    Medium = 2,
    /// 720p, 4 Mbit/s.
    Low = 3,
}

/// Options for one stream. They hold until it ends, reconnects included.
#[repr(C)]
#[derive(Debug, Clone, Copy)]
pub struct KiteConnectOptions {
    /// A `KiteQuality` value.
    pub quality: u32,
    /// 1 to stream sound only (no video is negotiated, decoded or drawn), else 0.
    pub audio_only: u8,
    /// Starting volume: 0.0 is mute, 1.0 is unity. Values outside 0.0 to 2.0 are
    /// clamped to that range.
    pub volume: f32,
    /// Seconds a clip holds, at most 60 (1.x offers 15, 30 and 60). 0 turns clipping
    /// off: nothing is buffered and `kite_save_clip` reports an error. With null
    /// options it is 30.
    pub clip_seconds: u32,
    /// Name of the output device to play sound on, as `AudioOutputs` lists it. Null or
    /// "" is the system default; a name not found plays on the default. UTF-8,
    /// NUL-terminated, and not kept after the call.
    pub audio_device: *const c_char,
}

#[repr(C)]
#[derive(Debug, Clone, Copy)]
pub struct KiteEvent {
    pub kind: KiteEventKind,
    /// UTF-8, NUL-terminated, or null. Valid only during the callback.
    pub text: *const c_char,
    pub attempt: u32,
    pub bitrate_kbps: u32,
    pub fps: u32,
    pub freeze_count: u32,
    pub frames_decoded: u64,
    pub end_reason: KiteEndReason,
    /// Video packets lost, percent, from the last receiver report.
    pub loss_pct: f32,
    /// Video interarrival jitter, milliseconds.
    pub jitter_ms: f32,
    /// Round-trip time, milliseconds; 0 until measured.
    pub rtt_ms: u32,
    /// Retransmission (NACK) and picture-loss (PLI) requests sent for the video, as
    /// running totals for the current connection: they restart at a reconnect.
    pub nacks: u64,
    pub plis: u64,
    /// Size of the decoded video; 0 before the first frame.
    pub width: u32,
    pub height: u32,
}

/// Called on a libkite thread for every event. `user_data` is passed back untouched.
pub type KiteEventCallback =
    Option<unsafe extern "C" fn(user_data: *mut c_void, event: *const KiteEvent)>;

thread_local! {
    /// True while this thread is inside the host's event callback.
    static IN_CALLBACK: Cell<bool> = const { Cell::new(false) };
}

/// Delivers events to the host, and stops for good once closed.
pub(crate) struct Emitter {
    callback: KiteEventCallback,
    user_data: usize,
    /// Held across each callback, so closing waits for one in flight.
    closed: Mutex<bool>,
}

impl Emitter {
    fn emit(&self, kind: KiteEventKind, text: Option<&str>, fill: impl FnOnce(&mut KiteEvent)) {
        let closed = self.closed.lock().unwrap_or_else(PoisonError::into_inner);
        let Some(callback) = self.callback else {
            return;
        };
        if *closed {
            return;
        }
        // Interior NULs cannot be passed through a C string; drop them.
        let text = text.and_then(|t| CString::new(t.replace('\0', "")).ok());
        let mut event = KiteEvent {
            kind,
            text: text.as_ref().map_or(std::ptr::null(), |t| t.as_ptr()),
            attempt: 0,
            bitrate_kbps: 0,
            fps: 0,
            freeze_count: 0,
            frames_decoded: 0,
            end_reason: KiteEndReason::None,
            loss_pct: 0.0,
            jitter_ms: 0.0,
            rtt_ms: 0,
            nacks: 0,
            plis: 0,
            width: 0,
            height: 0,
        };
        fill(&mut event);
        // SAFETY: the host supplied this function pointer and `user_data` together in
        // `kite_new` and keeps both valid until `kite_free` returns; `closed` is held,
        // so `kite_free` has not returned. `event` and `text` outlive the call.
        IN_CALLBACK.set(true);
        unsafe { callback(self.user_data as *mut c_void, &event) };
        IN_CALLBACK.set(false);
    }

    fn simple(&self, kind: KiteEventKind) {
        self.emit(kind, None, |_| {});
    }

    pub(crate) fn text(&self, kind: KiteEventKind, text: &str) {
        self.emit(kind, Some(text), |_| {});
    }

    #[cfg(any(test, feature = "native-webrtc"))]
    pub(crate) fn ended(&self, reason: KiteEndReason, text: &str) {
        self.emit(KiteEventKind::Disconnected, Some(text), |e| {
            e.end_reason = reason
        });
    }

    fn close(&self) {
        *self.closed.lock().unwrap_or_else(PoisonError::into_inner) = true;
    }

    fn is_closed(&self) -> bool {
        *self.closed.lock().unwrap_or_else(PoisonError::into_inner)
    }
}

#[cfg(feature = "native-webrtc")]
type Sessions = session::Sessions<LiveStream>;

/// A running engine and the input that feeds it.
#[cfg(feature = "native-webrtc")]
struct LiveStream {
    handle: kite_core::rtc::engine::RtcHandle,
    input: Arc<input::Shared>,
    /// This stream's frames, and the engine's slot naming whose are on screen.
    frames: Arc<SharedFrame>,
    on_screen: Arc<Mutex<Arc<SharedFrame>>>,
}

#[cfg(feature = "native-webrtc")]
impl session::Stream for LiveStream {
    fn pump_input(&self) {
        thread_local! {
            /// One per input thread, so one per stream.
            static PUMP: RefCell<Option<input::Pump>> = const { RefCell::new(None) };
        }
        let frame = PUMP.with_borrow_mut(|pump| pump.get_or_insert_default().next(&self.input));
        if let Some(frame) = frame {
            self.handle.send_input(frame);
        }
    }
    fn stop(self) {
        self.handle.disconnect();
        // Its last frame must not stay on screen. The decode thread may still be
        // finishing one: swapping in an empty queue, not clearing this one, leaves
        // that frame nowhere to be drawn from. A newer stream's queue is left alone.
        let mut on_screen = self
            .on_screen
            .lock()
            .unwrap_or_else(PoisonError::into_inner);
        if Arc::ptr_eq(&on_screen, &self.frames) {
            *on_screen = SharedFrame::new();
        }
    }
}

struct Engine {
    runtime: Mutex<Option<tokio::runtime::Runtime>>,
    tasks: tokio::runtime::Handle,
    auth: XboxAuth,
    /// The last xHome login, reused by the console list and by Play.
    logins: Arc<LoginCache>,
    emitter: Arc<Emitter>,
    input: Arc<input::Shared>,
    /// The frame queue `kite_gl_render` draws from: the newest stream's.
    #[cfg(feature = "native-webrtc")]
    on_screen: Arc<Mutex<Arc<SharedFrame>>>,
    #[cfg(feature = "native-webrtc")]
    sessions: Sessions,
}

static ENGINES: LazyLock<Mutex<HashMap<KiteHandle, Arc<Engine>>>> =
    LazyLock::new(|| Mutex::new(HashMap::new()));
static NEXT_HANDLE: AtomicU64 = AtomicU64::new(1);

thread_local! {
    static LAST_ERROR: RefCell<CString> = RefCell::new(CString::default());
}

fn fail(message: impl std::fmt::Display) -> KiteStatus {
    let text = CString::new(message.to_string().replace('\0', "")).unwrap_or_default();
    LAST_ERROR.with(|e| *e.borrow_mut() = text);
    KiteStatus::Failed
}

fn engine(handle: KiteHandle) -> Result<Arc<Engine>, KiteStatus> {
    ENGINES
        .lock()
        .unwrap_or_else(PoisonError::into_inner)
        .get(&handle)
        .cloned()
        .ok_or(KiteStatus::InvalidHandle)
}

/// The message for the last failure on this thread (a `KITE_STATUS_FAILED` return, or
/// `kite_new` returning 0). Valid until the next libkite call on this thread. Never null.
#[unsafe(no_mangle)]
pub extern "C" fn kite_last_error() -> *const c_char {
    LAST_ERROR.with(|e| e.borrow().as_ptr())
}

thread_local! {
    static REDACTED: RefCell<CString> = RefCell::new(CString::default());
}

/// `text` with secrets (bearer tokens, XSTS/refresh tokens, ...) scrubbed, the same
/// scrubber the engine log uses. Valid until the next `kite_redact` call on this thread.
/// Never null; a null `text` gives `""`. Needs no handle.
///
/// # Safety
/// `text` must be null or point to a NUL-terminated string. It is not kept after the call.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn kite_redact(text: *const c_char) -> *const c_char {
    let out = if text.is_null() {
        String::new()
    } else {
        // SAFETY: non-null, and the caller promises a NUL-terminated string.
        kite_core::redact::redact(&unsafe { CStr::from_ptr(text) }.to_string_lossy())
    };
    let out = CString::new(out.replace('\0', "")).unwrap_or_default();
    REDACTED.with(|r| {
        *r.borrow_mut() = out;
        r.borrow().as_ptr()
    })
}

/// Install the engine's file log: `kite-engine.<date>.log` in `dir`, rolled daily, the
/// newest 7 kept. Every line is redacted. `verbose` logs kite's own crates at debug
/// instead of info; everything else stays at warn (str0m is far too chatty below that).
/// Callable before `kite_new`, from any thread, once per process: a second call returns
/// `KITE_STATUS_FAILED`.
///
/// # Safety
/// `dir` must be null or point to a NUL-terminated string. It is not kept after the
/// call.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn kite_log_to_dir(dir: *const c_char, verbose: bool) -> KiteStatus {
    if dir.is_null() {
        return KiteStatus::InvalidArgument;
    }
    // SAFETY: non-null, and the caller promises a NUL-terminated string.
    let Ok(dir) = unsafe { CStr::from_ptr(dir) }.to_str() else {
        return KiteStatus::InvalidArgument;
    };
    match install_file_log(std::path::Path::new(dir), verbose) {
        Ok(()) => KiteStatus::Ok,
        Err(e) => fail(e),
    }
}

/// The log file, written synchronously so a line is on disk when its write returns and
/// nothing queued is lost at exit or on a crash. Being set also makes a second install fail.
static LOG_FILE: std::sync::OnceLock<Mutex<tracing_appender::rolling::RollingFileAppender>> =
    std::sync::OnceLock::new();

fn install_file_log(dir: &std::path::Path, verbose: bool) -> Result<(), String> {
    use tracing_subscriber::layer::SubscriberExt;
    use tracing_subscriber::util::SubscriberInitExt;

    if LOG_FILE.get().is_some() {
        return Err("the engine log is already installed".into());
    }
    std::fs::create_dir_all(dir).map_err(|e| format!("create {}: {e}", dir.display()))?;
    let appender = tracing_appender::rolling::Builder::new()
        .rotation(tracing_appender::rolling::Rotation::DAILY)
        .max_log_files(7)
        .filename_prefix("kite-engine")
        .filename_suffix("log")
        .build(dir)
        .map_err(|e| e.to_string())?;
    let level = if verbose { "debug" } else { "info" };
    let filter = tracing_subscriber::EnvFilter::new(format!(
        "warn,kite_core={level},libkite={level},kite={level}"
    ));
    // Only one thread can win this set; the loser reports "already installed".
    LOG_FILE
        .set(Mutex::new(appender))
        .map_err(|_| "the engine log is already installed".to_string())?;
    tracing_subscriber::registry()
        .with(filter)
        .with(
            tracing_subscriber::fmt::layer()
                .with_ansi(false)
                .with_writer(RedactingMakeWriter),
        )
        .try_init()
        .map_err(|e| e.to_string())?;
    Ok(())
}

/// Hands out a writer per event that redacts the formatted line before it reaches the file.
struct RedactingMakeWriter;

impl<'a> tracing_subscriber::fmt::MakeWriter<'a> for RedactingMakeWriter {
    type Writer = RedactingWriter;
    fn make_writer(&'a self) -> RedactingWriter {
        RedactingWriter { line: Vec::new() }
    }
}

/// Collects one event's bytes; redacts and writes them when dropped.
struct RedactingWriter {
    line: Vec<u8>,
}

impl std::io::Write for RedactingWriter {
    fn write(&mut self, buf: &[u8]) -> std::io::Result<usize> {
        self.line.extend_from_slice(buf);
        Ok(buf.len())
    }
    fn flush(&mut self) -> std::io::Result<()> {
        if self.line.is_empty() {
            return Ok(());
        }
        let text = kite_core::redact::redact(&String::from_utf8_lossy(&self.line));
        self.line.clear();
        // A poisoned lock (or no file yet) drops the line rather than panicking.
        let Some(Ok(mut file)) = LOG_FILE.get().map(|m| m.lock()) else {
            return Ok(());
        };
        std::io::Write::write_all(&mut *file, text.as_bytes())
    }
}

impl Drop for RedactingWriter {
    fn drop(&mut self) {
        let _ = std::io::Write::flush(self);
    }
}

/// Create an engine. Returns 0 on failure (see `kite_last_error`). `callback` may be
/// null, in which case no events are delivered.
#[unsafe(no_mangle)]
pub extern "C" fn kite_new(callback: KiteEventCallback, user_data: *mut c_void) -> KiteHandle {
    let runtime = match tokio::runtime::Builder::new_multi_thread()
        .worker_threads(2)
        .thread_name("libkite")
        .enable_all()
        .build()
    {
        Ok(rt) => rt,
        Err(e) => {
            fail(format!("could not start the libkite runtime: {e}"));
            return 0;
        }
    };
    let emitter = Arc::new(Emitter {
        callback,
        user_data: user_data as usize,
        closed: Mutex::new(false),
    });
    // libkite's GL renderer draws NV12, so the GPU may decode on every platform.
    #[cfg(feature = "native-webrtc")]
    kite_core::rtc::media::allow_hardware_decode();
    let engine = Engine {
        tasks: runtime.handle().clone(),
        runtime: Mutex::new(Some(runtime)),
        auth: XboxAuth::new(),
        logins: Arc::default(),
        input: Arc::default(),
        #[cfg(feature = "native-webrtc")]
        on_screen: Arc::new(Mutex::new(SharedFrame::new())),
        #[cfg(feature = "native-webrtc")]
        sessions: Sessions::new(Arc::clone(&emitter)),
        emitter,
    };
    let handle = NEXT_HANDLE.fetch_add(1, Ordering::Relaxed);
    ENGINES
        .lock()
        .unwrap_or_else(PoisonError::into_inner)
        .insert(handle, Arc::new(engine));
    handle
}

/// How long `kite_free` waits for libkite's own threads after the stream has closed.
const RUNTIME_SHUTDOWN: Duration = Duration::from_secs(2);

/// Destroy an engine. Waits until the stream is closed on the console and libkite's
/// threads have stopped, which can take several seconds (longer if a connect is still
/// in progress), so do not call it on a thread the event callback waits on. The
/// callback goes silent as soon as this is called: a `Disconnected` still owed by an
/// earlier `kite_disconnect` is not sent. Freeing twice returns
/// `KITE_STATUS_INVALID_HANDLE`; calling it from inside the callback is refused with
/// `KITE_STATUS_FAILED`.
#[unsafe(no_mangle)]
pub extern "C" fn kite_free(handle: KiteHandle) -> KiteStatus {
    if IN_CALLBACK.get() {
        return fail("kite_free was called from inside the event callback");
    }
    let removed = ENGINES
        .lock()
        .unwrap_or_else(PoisonError::into_inner)
        .remove(&handle);
    let Some(engine) = removed else {
        return KiteStatus::InvalidHandle;
    };
    engine.emitter.close();
    #[cfg(feature = "native-webrtc")]
    engine.sessions.shutdown();
    let runtime = engine
        .runtime
        .lock()
        .unwrap_or_else(PoisonError::into_inner)
        .take();
    if let Some(runtime) = runtime {
        runtime.shutdown_timeout(RUNTIME_SHUTDOWN);
    }
    KiteStatus::Ok
}

/// Report whether a saved sign-in exists: emits `SignedIn` or `SignedOut`.
#[unsafe(no_mangle)]
pub extern "C" fn kite_check_sign_in(handle: KiteHandle) -> KiteStatus {
    let engine = match engine(handle) {
        Ok(e) => e,
        Err(status) => return status,
    };
    let (auth, emitter) = (engine.auth.clone(), Arc::clone(&engine.emitter));
    engine.tasks.spawn(async move {
        match auth.load_cached_tokens().await {
            Ok(true) => emitter.simple(KiteEventKind::SignedIn),
            Ok(false) => emitter.simple(KiteEventKind::SignedOut),
            Err(e) => emitter.text(KiteEventKind::Error, &e.to_string()),
        }
    });
    KiteStatus::Ok
}

/// How long `kite_sign_in` waits for the user to finish in the browser.
const SIGN_IN_TIMEOUT: Duration = Duration::from_secs(300);

/// Start a browser sign-in: emits `SignInUrl`, then `SignedIn` or `Error`.
#[unsafe(no_mangle)]
pub extern "C" fn kite_sign_in(handle: KiteHandle) -> KiteStatus {
    let engine = match engine(handle) {
        Ok(e) => e,
        Err(status) => return status,
    };
    // Whoever signs in now, the login cached for the last account is not theirs.
    engine.logins.clear();
    let (auth, emitter) = (engine.auth.clone(), Arc::clone(&engine.emitter));
    engine.tasks.spawn(async move {
        match auth.start_auth_code_flow().await {
            Ok(url) => emitter.text(KiteEventKind::SignInUrl, &url),
            Err(e) => return emitter.text(KiteEventKind::Error, &e.to_string()),
        }
        let deadline = tokio::time::Instant::now() + SIGN_IN_TIMEOUT;
        while tokio::time::Instant::now() < deadline && !emitter.is_closed() {
            if auth.is_authenticated().await {
                return emitter.simple(KiteEventKind::SignedIn);
            }
            if let Some(error) = auth.take_flow_error().await {
                return emitter.text(KiteEventKind::Error, &error);
            }
            tokio::time::sleep(Duration::from_millis(500)).await;
        }
        emitter.text(KiteEventKind::Error, "sign-in timed out");
    });
    KiteStatus::Ok
}

/// Forget the saved sign-in: emits `SignedOut` or `Error`.
#[unsafe(no_mangle)]
pub extern "C" fn kite_sign_out(handle: KiteHandle) -> KiteStatus {
    let engine = match engine(handle) {
        Ok(e) => e,
        Err(status) => return status,
    };
    engine.logins.clear();
    let (auth, emitter) = (engine.auth.clone(), Arc::clone(&engine.emitter));
    engine.tasks.spawn(async move {
        match auth.sign_out().await {
            Ok(()) => emitter.simple(KiteEventKind::SignedOut),
            Err(e) => emitter.text(KiteEventKind::Error, &e.to_string()),
        }
    });
    KiteStatus::Ok
}

/// Fetch the account's consoles: emits `Consoles` or `Error`.
#[unsafe(no_mangle)]
pub extern "C" fn kite_list_consoles(handle: KiteHandle) -> KiteStatus {
    let engine = match engine(handle) {
        Ok(e) => e,
        Err(status) => return status,
    };
    let (auth, emitter) = (engine.auth.clone(), Arc::clone(&engine.emitter));
    let logins = Arc::clone(&engine.logins);
    engine.tasks.spawn(async move {
        let consoles = async {
            if !auth.load_cached_tokens().await.map_err(|e| e.to_string())? {
                return Err("not signed in".to_string());
            }
            let user_hash = auth.user_hash().await;
            let (epoch, cached) = logins.get(user_hash.as_deref(), std::time::Instant::now());
            let mut client = match cached {
                Some(login) => XHomeClient::with_login(auth, login),
                None => XHomeClient::new(auth),
            };
            let consoles = client.get_consoles().await;
            // The login the next Play reuses; none after a refused or failed login.
            logins.store(epoch, client.current_login());
            let consoles = consoles.map_err(|e| e.to_string())?;
            serde_json::to_string(&consoles).map_err(|e| e.to_string())
        };
        match consoles.await {
            Ok(json) => emitter.text(KiteEventKind::Consoles, &json),
            Err(e) => emitter.text(KiteEventKind::Error, &e),
        }
    });
    KiteStatus::Ok
}

/// Read the host's options. `None` when a value in them is not valid.
///
/// # Safety
/// `options` must be null or point to an aligned `KiteConnectOptions` valid for reads.
/// Its number fields may hold any bit pattern: they are checked here. `audio_device`
/// must be null or point to a NUL-terminated string valid for reads.
unsafe fn stream_options(options: *const KiteConnectOptions) -> Option<StreamOptions> {
    // SAFETY: null, or valid for reads, as the caller promises.
    let Some(options) = (unsafe { options.as_ref() }) else {
        return Some(StreamOptions::default());
    };
    let quality = match options.quality {
        q if q == KiteQuality::Auto as u32 => Quality::Auto,
        q if q == KiteQuality::High as u32 => Quality::High,
        q if q == KiteQuality::Medium as u32 => Quality::Medium,
        q if q == KiteQuality::Low as u32 => Quality::Low,
        _ => return None,
    };
    let audio_device = if options.audio_device.is_null() {
        String::new()
    } else {
        // SAFETY: non-null, and the caller promises a NUL-terminated string.
        unsafe { CStr::from_ptr(options.audio_device) }
            .to_str()
            .ok()?
            .to_owned()
    };
    (options.audio_only <= 1
        && options.volume.is_finite()
        && options.clip_seconds <= MAX_CLIP_SECONDS)
        .then_some(StreamOptions {
            quality,
            audio_only: options.audio_only == 1,
            volume: options.volume,
            clip_seconds: options.clip_seconds,
            audio_device,
        })
}

/// Start streaming from the console with this `server_id` (from the `Consoles` event).
/// `options` may be null for the defaults: `KITE_QUALITY_AUTO`, video on, volume 1.0,
/// 30 s clips, the system's default audio output.
/// Emits `Connecting`, `Connected`, `FirstFrame`, `Stats`, `Reconnecting`,
/// `Disconnected`, or `Error`. A stream already running on this engine is closed
/// first, without a `Disconnected` event of its own, and so is a connect still in
/// progress. One event of the replaced stream that was already on its way may still
/// arrive.
///
/// # Safety
/// `server_id` must be null or point to a NUL-terminated string. `options` must be
/// null or point to a `KiteConnectOptions` whose `audio_device` is null or points to a
/// NUL-terminated string. None of them is kept after the call.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn kite_connect(
    handle: KiteHandle,
    server_id: *const c_char,
    options: *const KiteConnectOptions,
) -> KiteStatus {
    let engine = match engine(handle) {
        Ok(e) => e,
        Err(status) => return status,
    };
    if server_id.is_null() {
        return KiteStatus::InvalidArgument;
    }
    // SAFETY: non-null, and the caller promises a NUL-terminated string.
    let Ok(server_id) = unsafe { CStr::from_ptr(server_id) }.to_str() else {
        return KiteStatus::InvalidArgument;
    };
    // SAFETY: the caller's promise about `options` is passed on unchanged.
    let Some(options) = (unsafe { stream_options(options) }) else {
        return KiteStatus::InvalidArgument;
    };
    connect(&engine, server_id.to_owned(), options)
}

#[cfg(not(feature = "native-webrtc"))]
fn connect(_engine: &Engine, _server_id: String, _options: StreamOptions) -> KiteStatus {
    KiteStatus::Unsupported
}

#[cfg(feature = "native-webrtc")]
fn connect(engine: &Engine, server_id: String, options: StreamOptions) -> KiteStatus {
    use kite_core::rtc::{EndReason, RtcEvent};

    let (auth, tasks) = (engine.auth.clone(), engine.tasks.clone());
    let logins = Arc::clone(&engine.logins);
    let input = Arc::clone(&engine.input);
    // The screen goes to the new stream now: black until its first frame.
    let (frames, on_screen) = (SharedFrame::new(), Arc::clone(&engine.on_screen));
    *on_screen.lock().unwrap_or_else(PoisonError::into_inner) = Arc::clone(&frames);
    let start = move || {
        if !tasks
            .block_on(auth.load_cached_tokens())
            .map_err(|e| e.to_string())?
        {
            return Err("not signed in".to_string());
        }
        let mut handle = kite_core::rtc::engine::spawn_with_login(
            auth,
            server_id,
            None,
            Some(Arc::clone(&frames)),
            options,
            logins,
        )
        .map_err(|e| e.to_string())?;
        let mut events = handle.take_events();
        let next = move || events.as_mut()?.blocking_recv();
        let events: session::Events = Box::new(std::iter::from_fn(next).map(|event| {
            let event = match event {
                RtcEvent::Disconnected { reason, detail } => {
                    let reason = match reason {
                        EndReason::ConsoleDisconnected => KiteEndReason::ConsoleDisconnected,
                        EndReason::MediaNeverStarted => KiteEndReason::MediaNeverStarted,
                        EndReason::MediaStalled => KiteEndReason::MediaStalled,
                        EndReason::ConnectionFailed => KiteEndReason::ConnectionFailed,
                    };
                    return session::Event::Ended(Box::new(move |emitter: &Emitter| {
                        emitter.ended(reason, &detail)
                    }));
                }
                event => event,
            };
            let deliver: session::Deliver = Box::new(move |emitter: &Emitter| match event {
                RtcEvent::Connecting => emitter.simple(KiteEventKind::Connecting),
                RtcEvent::Connected => emitter.simple(KiteEventKind::Connected),
                RtcEvent::FirstFrame => emitter.simple(KiteEventKind::FirstFrame),
                RtcEvent::Reconnecting { attempt } => {
                    emitter.emit(KiteEventKind::Reconnecting, None, |e| e.attempt = attempt)
                }
                RtcEvent::Stats(s) => emitter.emit(KiteEventKind::Stats, None, |e| {
                    e.bitrate_kbps = s.bitrate_kbps;
                    e.fps = s.fps;
                    e.frames_decoded = s.frames_decoded;
                    e.freeze_count = s.freeze_count;
                    e.loss_pct = s.loss_pct;
                    e.jitter_ms = s.jitter_ms;
                    e.rtt_ms = s.rtt_ms;
                    e.nacks = s.nacks;
                    e.plis = s.plis;
                    e.width = s.width;
                    e.height = s.height;
                }),
                RtcEvent::Disconnected { .. } => {}
            });
            session::Event::Deliver(deliver)
        }));
        let stream = LiveStream {
            handle,
            input,
            frames,
            on_screen,
        };
        Ok((stream, events))
    };
    match engine.sessions.connect(start) {
        Ok(()) => KiteStatus::Ok,
        Err(e) => fail(format!("could not start the session thread: {e}")),
    }
}

/// Save the last seconds of the running stream as an MP4 in the folder `dir`, which
/// is created if missing: emits `ClipSaved` with the file's path, or `Error` (also when
/// clipping is off, see `KiteConnectOptions`, the stream has no video, or before the
/// first keyframe). Returns
/// `KITE_STATUS_NOT_CONNECTED` when no stream is running yet.
///
/// # Safety
/// `dir` must be null or point to a NUL-terminated string. It is not kept after the
/// call.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn kite_save_clip(handle: KiteHandle, dir: *const c_char) -> KiteStatus {
    let engine = match engine(handle) {
        Ok(e) => e,
        Err(status) => return status,
    };
    if dir.is_null() {
        return KiteStatus::InvalidArgument;
    }
    // SAFETY: non-null, and the caller promises a NUL-terminated string.
    let Ok(dir) = unsafe { CStr::from_ptr(dir) }.to_str() else {
        return KiteStatus::InvalidArgument;
    };
    #[cfg(feature = "native-webrtc")]
    if let Some(reply) = engine.sessions.with_stream(|s| s.handle.request_clip()) {
        let (dir, emitter) = (std::path::PathBuf::from(dir), Arc::clone(&engine.emitter));
        let tasks = engine.tasks.clone();
        engine.tasks.spawn(async move {
            let saved = match reply.await {
                Ok(Some(clip)) => tasks
                    .spawn_blocking(move || kite_core::clip::save_assembled_clip(&clip, &dir))
                    .await
                    .unwrap_or_else(|e| Err(e.to_string())),
                Ok(None) => Err("nothing to clip: clipping is off, the stream is audio-only, or no keyframe yet".to_string()),
                Err(_) => Err("the stream ended before the clip was taken".to_string()),
            };
            match saved {
                Ok(path) => emitter.text(KiteEventKind::ClipSaved, &path.to_string_lossy()),
                Err(e) => emitter.text(KiteEventKind::Error, &format!("clip: {e}")),
            }
        });
        return KiteStatus::Ok;
    }
    let _ = (engine, dir);
    KiteStatus::NotConnected
}

/// Set the playback volume of the running stream: 0.0 is mute, 1.0 is unity; values
/// outside 0.0 to 2.0 are clamped. It is kept across reconnects. Returns `KITE_STATUS_NOT_CONNECTED`
/// when no stream is running yet: set the starting volume in `KiteConnectOptions`.
#[unsafe(no_mangle)]
pub extern "C" fn kite_set_volume(handle: KiteHandle, volume: f32) -> KiteStatus {
    let engine = match engine(handle) {
        Ok(e) => e,
        Err(status) => return status,
    };
    if !volume.is_finite() {
        return KiteStatus::InvalidArgument;
    }
    #[cfg(feature = "native-webrtc")]
    if engine
        .sessions
        .with_stream(|s| s.handle.set_volume(volume))
        .is_some()
    {
        return KiteStatus::Ok;
    }
    let _ = engine;
    KiteStatus::NotConnected
}

/// List the audio output devices: emits `AudioOutputs`. Returns
/// `KITE_STATUS_UNSUPPORTED` in a build without a media stack.
#[unsafe(no_mangle)]
pub extern "C" fn kite_list_audio_outputs(handle: KiteHandle) -> KiteStatus {
    let engine = match engine(handle) {
        Ok(e) => e,
        Err(status) => return status,
    };
    #[cfg(feature = "native-webrtc")]
    {
        let emitter = Arc::clone(&engine.emitter);
        // Asking the OS for its devices can take a while: not on the caller's thread.
        engine.tasks.spawn_blocking(move || {
            let names = kite_core::rtc::media::audio_sink::output_devices();
            match serde_json::to_string(&names) {
                Ok(json) => emitter.text(KiteEventKind::AudioOutputs, &json),
                Err(e) => emitter.text(KiteEventKind::Error, &e.to_string()),
            }
        });
        KiteStatus::Ok
    }
    #[cfg(not(feature = "native-webrtc"))]
    {
        let _ = engine;
        KiteStatus::Unsupported
    }
}

/// Play the running stream's sound on the output device `name`, as `AudioOutputs`
/// lists it. Null or "" is the system default; a name not found plays on the default.
/// It is kept across reconnects. Returns `KITE_STATUS_NOT_CONNECTED` when no stream is
/// running yet: set the starting device in `KiteConnectOptions`.
///
/// # Safety
/// `name` must be null or point to a NUL-terminated string. It is not kept after the
/// call.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn kite_set_audio_device(
    handle: KiteHandle,
    name: *const c_char,
) -> KiteStatus {
    let engine = match engine(handle) {
        Ok(e) => e,
        Err(status) => return status,
    };
    let name = if name.is_null() {
        ""
    } else {
        // SAFETY: non-null, and the caller promises a NUL-terminated string.
        let Ok(name) = unsafe { CStr::from_ptr(name) }.to_str() else {
            return KiteStatus::InvalidArgument;
        };
        name
    };
    #[cfg(feature = "native-webrtc")]
    if engine
        .sessions
        .with_stream(|s| s.handle.set_audio_device(name))
        .is_some()
    {
        return KiteStatus::Ok;
    }
    let _ = (engine, name);
    KiteStatus::NotConnected
}

/// Hide or show the running stream's video, at once and without a new session: the
/// sound carries on and no events are sent. Hiding clears and pauses clipping.
/// Video is still received without decoding or drawing it until shown again:
/// connect with `KiteConnectOptions.audio_only` to save that bandwidth. Shown again,
/// a keyframe is requested and the picture returns within about one keyframe; until
/// then it is black. It is kept across reconnects and has no effect on an
/// audio-only stream. Returns `KITE_STATUS_NOT_CONNECTED` when no stream is running
/// yet.
#[unsafe(no_mangle)]
pub extern "C" fn kite_set_video_enabled(handle: KiteHandle, enabled: bool) -> KiteStatus {
    kite_set_video_enabled_with_clipping(handle, enabled, false)
}

/// As kite_set_video_enabled, with an explicit choice to keep buffering while
/// hidden. This never enables clips on audio-only streams or when clipping is off.
/// Showing video after a pause starts a fresh buffer at the next keyframe.
#[unsafe(no_mangle)]
pub extern "C" fn kite_set_video_enabled_with_clipping(
    handle: KiteHandle,
    enabled: bool,
    keep_clipping: bool,
) -> KiteStatus {
    let engine = match engine(handle) {
        Ok(e) => e,
        Err(status) => return status,
    };
    #[cfg(feature = "native-webrtc")]
    if engine
        .sessions
        .with_stream(|s| {
            use kite_core::rtc::engine::VideoMode;
            s.handle.set_video_mode(if enabled {
                VideoMode::Visible
            } else if keep_clipping {
                VideoMode::HiddenWithClips
            } else {
                VideoMode::Hidden
            })
        })
        .is_some()
    {
        return KiteStatus::Ok;
    }
    let _ = (engine, enabled, keep_clipping);
    KiteStatus::NotConnected
}

/// Looks up an OpenGL function by name for libkite. Returns null for a function the
/// context does not have.
pub type KiteGlLoader = Option<unsafe extern "C" fn(name: *const c_char) -> *const c_void>;

#[cfg(feature = "native-webrtc")]
/// What one GL thread draws with.
#[cfg(feature = "native-webrtc")]
struct Drawing {
    renderer: gl::Renderer,
    /// The engine it was set up for.
    owner: KiteHandle,
    /// The frame queue its picture came from.
    source: Option<Arc<SharedFrame>>,
}

#[cfg(feature = "native-webrtc")]
thread_local! {
    static DRAWING: RefCell<Option<Drawing>> = const { RefCell::new(None) };
}

/// Prepare to draw video with the OpenGL context that is current on this thread:
/// desktop GL 3.3 or later, or GLES 3.0 or later. Call it from the video control
/// when its context is created (Avalonia: `OnOpenGlInit`). One engine and one context
/// per thread. If the context is lost and recreated, call it again; to set up again
/// on a context that is still alive, call `kite_gl_deinit` first or its objects leak.
///
/// The context should be the video control's own. libkite sets the GL state it needs
/// and restores none of it: after `kite_gl_init` and each `kite_gl_render` the bound
/// framebuffer, viewport, program, vertex array, textures on units 0 to 2, active
/// texture unit, pixel unpack state, clear colour, and the scissor, blend, depth,
/// stencil and cull switches are libkite's.
///
/// # Safety
/// A GL context must be current on this thread, and `loader` must return that
/// context's functions. With no current context the process aborts.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn kite_gl_init(handle: KiteHandle, loader: KiteGlLoader) -> KiteStatus {
    if let Err(status) = engine(handle) {
        return status;
    }
    let Some(loader) = loader else {
        return KiteStatus::InvalidArgument;
    };
    #[cfg(feature = "native-webrtc")]
    {
        // SAFETY: the caller promises `loader` serves the current context; a name
        // with a NUL in it cannot be a GL function, so it gets null.
        let context = unsafe {
            glow::Context::from_loader_function(|name| {
                CString::new(name).map_or(std::ptr::null(), |name| loader(name.as_ptr()))
            })
        };
        // SAFETY: that context is current, as the caller promises.
        match unsafe { gl::Renderer::new(context) } {
            Ok(renderer) => {
                // A renderer already here is taken to belong to a context that is
                // gone, its objects with it: it is dropped without touching GL.
                DRAWING.set(Some(Drawing {
                    renderer,
                    owner: handle,
                    source: None,
                }));
                KiteStatus::Ok
            }
            Err(message) => fail(message),
        }
    }
    #[cfg(not(feature = "native-webrtc"))]
    {
        let _ = loader;
        KiteStatus::Unsupported
    }
}

/// Draw the video into framebuffer `fbo`, which is `width` x `height` pixels: black,
/// with the current frame centred in it at its own shape. Call it every time the
/// video control is asked to render (Avalonia: `OnOpenGlRender`, then
/// `RequestNextFrameRendering`), with the context from `kite_gl_init` current. It
/// picks the frame that is due and returns at once; with no stream it draws black.
///
/// # Safety
/// The context given to `kite_gl_init` on this thread must be current, and `fbo`
/// must be one of its framebuffers (0 for the default one).
#[unsafe(no_mangle)]
pub unsafe extern "C" fn kite_gl_render(
    handle: KiteHandle,
    fbo: u32,
    width: i32,
    height: i32,
) -> KiteStatus {
    let engine = match engine(handle) {
        Ok(e) => e,
        Err(status) => return status,
    };
    #[cfg(feature = "native-webrtc")]
    {
        DRAWING.with_borrow_mut(|drawing| {
            let Some(drawing) = drawing.as_mut().filter(|d| d.owner == handle) else {
                return fail(
                    "kite_gl_render needs kite_gl_init first, on this thread and for this engine",
                );
            };
            let frames = Arc::clone(
                &engine
                    .on_screen
                    .lock()
                    .unwrap_or_else(PoisonError::into_inner),
            );
            // A different stream, or video turned off: the old picture goes.
            let same_source = drawing
                .source
                .as_ref()
                .is_some_and(|source| Arc::ptr_eq(source, &frames));
            if !same_source || frames.take_cleared() {
                drawing.renderer.forget();
            }
            let frame = frames.take_due(std::time::Instant::now());
            drawing.source = Some(frames);
            // SAFETY: the caller promises the context and framebuffer.
            unsafe { drawing.renderer.draw(frame.as_ref(), fbo, width, height) };
            KiteStatus::Ok
        })
    }
    #[cfg(not(feature = "native-webrtc"))]
    {
        let _ = (engine, fbo, width, height);
        KiteStatus::Unsupported
    }
}

/// Free what `kite_gl_init` made, while the context still exists (Avalonia:
/// `OnOpenGlDeinit`). Works after `kite_free` too, so the order of teardown does not
/// matter.
///
/// # Safety
/// The context given to `kite_gl_init` on this thread must be current.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn kite_gl_deinit() -> KiteStatus {
    #[cfg(feature = "native-webrtc")]
    if let Some(drawing) = DRAWING.take() {
        // SAFETY: the caller promises the context is current.
        unsafe { drawing.renderer.destroy() };
    }
    KiteStatus::Ok
}

/// Set the controller remap from JSON in the 1.x settings format: an object of
/// output id to source, such as `{"a":{"kind":"button","index":1}}`. Null or `{}`
/// clears it. It applies at once, to the running stream and to later ones, and only
/// to a physical controller, never to the keyboard. Entries that are not valid are
/// skipped; text that is not a JSON object is `KITE_STATUS_INVALID_ARGUMENT`.
///
/// # Safety
/// `json` must be null or point to a NUL-terminated string.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn kite_set_controller_mapping(
    handle: KiteHandle,
    json: *const c_char,
) -> KiteStatus {
    let engine = match engine(handle) {
        Ok(e) => e,
        Err(status) => return status,
    };
    let mapping = if json.is_null() {
        Mapping::default()
    } else {
        // SAFETY: non-null, and the caller promises a NUL-terminated string.
        let Ok(json) = unsafe { CStr::from_ptr(json) }.to_str() else {
            return KiteStatus::InvalidArgument;
        };
        match Mapping::from_json(json) {
            Ok(mapping) => mapping,
            Err(_) => return KiteStatus::InvalidArgument,
        }
    };
    engine.input.set_mapping(mapping);
    KiteStatus::Ok
}

/// Report a key going down or up, by its W3C `KeyboardEvent.code` (`KeyW`, `Space`,
/// `ArrowUp`). Avalonia's `PhysicalKey` matches except letters, which it names `W`:
/// pass those as `KeyW`, or every letter key is unmapped. With no controller
/// connected, held keys drive the console's controller. Returns
/// `KITE_STATUS_UNMAPPED` for a key that has no controller meaning, so the host
/// knows to handle it itself. Call `kite_release_keys` when the window loses focus.
///
/// # Safety
/// `code` must be null or point to a NUL-terminated string.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn kite_key(
    handle: KiteHandle,
    code: *const c_char,
    down: bool,
) -> KiteStatus {
    let engine = match engine(handle) {
        Ok(e) => e,
        Err(status) => return status,
    };
    if code.is_null() {
        return KiteStatus::InvalidArgument;
    }
    // SAFETY: non-null, and the caller promises a NUL-terminated string.
    let Ok(code) = unsafe { CStr::from_ptr(code) }.to_str() else {
        return KiteStatus::InvalidArgument;
    };
    if engine.input.key(code, down) {
        KiteStatus::Ok
    } else {
        KiteStatus::Unmapped
    }
}

/// Forget every held key, as if each had been released. For when the window loses
/// focus and the key-up events will never arrive.
#[unsafe(no_mangle)]
pub extern "C" fn kite_release_keys(handle: KiteHandle) -> KiteStatus {
    match engine(handle) {
        Ok(engine) => {
            engine.input.release_keys();
            KiteStatus::Ok
        }
        Err(status) => status,
    }
}

/// End the stream, or cancel a connect still in progress. Returns at once;
/// `Disconnected` is emitted when the stream has closed on the console, unless
/// `kite_connect` is called before then. One event that was already on its way may
/// still arrive first. Returns `KITE_STATUS_NOT_CONNECTED` when there was nothing to
/// end, which includes a stream that has already reported `Disconnected` by itself.
#[unsafe(no_mangle)]
pub extern "C" fn kite_disconnect(handle: KiteHandle) -> KiteStatus {
    let engine = match engine(handle) {
        Ok(e) => e,
        Err(status) => return status,
    };
    #[cfg(feature = "native-webrtc")]
    if engine.sessions.disconnect() {
        return KiteStatus::Ok;
    }
    let _ = engine;
    KiteStatus::NotConnected
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::atomic::AtomicUsize;

    static CALLS: AtomicUsize = AtomicUsize::new(0);

    unsafe extern "C" fn count(_user: *mut c_void, _event: *const KiteEvent) {
        CALLS.fetch_add(1, Ordering::SeqCst);
    }

    #[test]
    fn a_handle_that_was_never_issued_is_rejected_by_every_command() {
        for bad in [0, u64::MAX] {
            assert_eq!(kite_free(bad), KiteStatus::InvalidHandle);
            assert_eq!(kite_check_sign_in(bad), KiteStatus::InvalidHandle);
            assert_eq!(kite_sign_in(bad), KiteStatus::InvalidHandle);
            assert_eq!(kite_sign_out(bad), KiteStatus::InvalidHandle);
            assert_eq!(kite_list_consoles(bad), KiteStatus::InvalidHandle);
            assert_eq!(kite_disconnect(bad), KiteStatus::InvalidHandle);
            // SAFETY: a valid C string; the handle is rejected before it is read.
            let status = unsafe { kite_connect(bad, c"id".as_ptr(), std::ptr::null()) };
            assert_eq!(status, KiteStatus::InvalidHandle);
        }
    }

    #[test]
    fn freeing_twice_is_reported_not_undefined() {
        let h = kite_new(None, std::ptr::null_mut());
        assert_ne!(h, 0);
        assert_eq!(kite_free(h), KiteStatus::Ok);
        assert_eq!(kite_free(h), KiteStatus::InvalidHandle);
        assert_eq!(kite_list_consoles(h), KiteStatus::InvalidHandle);
    }

    #[test]
    fn connect_rejects_a_null_or_non_utf8_server_id() {
        let h = kite_new(None, std::ptr::null_mut());
        // SAFETY: null is allowed by the contract; the second is NUL-terminated.
        unsafe {
            assert_eq!(
                kite_connect(h, std::ptr::null(), std::ptr::null()),
                KiteStatus::InvalidArgument
            );
            assert_eq!(
                kite_connect(h, c"\xff".as_ptr(), std::ptr::null()),
                KiteStatus::InvalidArgument
            );
        }
        assert_eq!(kite_disconnect(h), KiteStatus::NotConnected);
        assert_eq!(kite_free(h), KiteStatus::Ok);
    }

    fn options(quality: u32, audio_only: u8, volume: f32) -> Option<StreamOptions> {
        clip_options(quality, audio_only, volume, 30)
    }

    fn clip_options(
        quality: u32,
        audio_only: u8,
        volume: f32,
        clip_seconds: u32,
    ) -> Option<StreamOptions> {
        let options = KiteConnectOptions {
            quality,
            audio_only,
            volume,
            clip_seconds,
            audio_device: std::ptr::null(),
        };
        // SAFETY: points to a live struct.
        unsafe { stream_options(&options) }
    }

    #[test]
    fn connect_options_map_onto_the_engine_options() {
        // SAFETY: null is allowed by the contract.
        let defaults = unsafe { stream_options(std::ptr::null()) };
        assert_eq!(defaults, Some(StreamOptions::default()));
        assert_eq!(
            options(KiteQuality::Low as u32, 1, 0.5),
            Some(StreamOptions {
                quality: Quality::Low,
                audio_only: true,
                volume: 0.5,
                clip_seconds: 30,
                audio_device: String::new(),
            })
        );
        assert_eq!(clip_options(0, 0, 1.0, 0).map(|o| o.clip_seconds), Some(0));
        assert_eq!(
            clip_options(0, 0, 1.0, 60).map(|o| o.clip_seconds),
            Some(60)
        );
        assert_eq!(
            options(KiteQuality::High as u32, 0, 1.0).map(|o| o.quality),
            Some(Quality::High)
        );
        assert_eq!(
            options(KiteQuality::Medium as u32, 0, 1.0).map(|o| o.quality),
            Some(Quality::Medium)
        );
    }

    #[test]
    fn connect_options_with_a_value_out_of_range_are_rejected() {
        assert_eq!(options(4, 0, 1.0), None);
        assert_eq!(options(0, 2, 1.0), None);
        assert_eq!(options(0, 0, f32::NAN), None);
        assert_eq!(options(0, 0, f32::INFINITY), None);
        assert_eq!(clip_options(0, 0, 1.0, 61), None);
        let h = kite_new(None, std::ptr::null_mut());
        let bad = KiteConnectOptions {
            quality: 99,
            audio_only: 0,
            volume: 1.0,
            clip_seconds: 30,
            audio_device: std::ptr::null(),
        };
        // SAFETY: both pointers are valid for the call.
        let status = unsafe { kite_connect(h, c"id".as_ptr(), &bad) };
        assert_eq!(status, KiteStatus::InvalidArgument);
        assert_eq!(kite_free(h), KiteStatus::Ok);
    }

    #[test]
    fn gl_commands_refuse_what_they_cannot_draw_with() {
        let h = kite_new(None, std::ptr::null_mut());
        // SAFETY: no GL call is reached: there is no loader, and no renderer exists
        // on this thread.
        unsafe {
            assert_eq!(kite_gl_init(h, None), KiteStatus::InvalidArgument);
            let unready = kite_gl_render(h, 0, 640, 360);
            assert!(matches!(
                unready,
                KiteStatus::Failed | KiteStatus::Unsupported
            ));
            assert_eq!(kite_gl_deinit(), KiteStatus::Ok);
        }
        assert_eq!(kite_free(h), KiteStatus::Ok);
        // SAFETY: a stale handle is rejected before anything else happens.
        unsafe {
            assert_eq!(kite_gl_init(h, None), KiteStatus::InvalidHandle);
            assert_eq!(kite_gl_render(h, 0, 1, 1), KiteStatus::InvalidHandle);
        }
    }

    #[test]
    fn key_and_mapping_commands_validate_their_text() {
        let h = kite_new(None, std::ptr::null_mut());
        // SAFETY: every pointer is null or a NUL-terminated literal.
        unsafe {
            assert_eq!(kite_key(h, c"Space".as_ptr(), true), KiteStatus::Ok);
            assert_eq!(kite_key(h, c"F5".as_ptr(), true), KiteStatus::Unmapped);
            assert_eq!(
                kite_key(h, std::ptr::null(), true),
                KiteStatus::InvalidArgument
            );
            assert_eq!(
                kite_set_controller_mapping(h, std::ptr::null()),
                KiteStatus::Ok
            );
            assert_eq!(
                kite_set_controller_mapping(h, c"{\"a\":{\"kind\":\"none\"}}".as_ptr()),
                KiteStatus::Ok
            );
            assert_eq!(
                kite_set_controller_mapping(h, c"[]".as_ptr()),
                KiteStatus::InvalidArgument
            );
        }
        assert_eq!(kite_release_keys(h), KiteStatus::Ok);
        assert_eq!(kite_free(h), KiteStatus::Ok);
        assert_eq!(kite_release_keys(h), KiteStatus::InvalidHandle);
        // SAFETY: NUL-terminated literal.
        let status = unsafe { kite_key(h, c"Space".as_ptr(), true) };
        assert_eq!(status, KiteStatus::InvalidHandle);
    }

    #[test]
    fn volume_and_video_commands_need_a_running_stream() {
        let h = kite_new(None, std::ptr::null_mut());
        assert_eq!(kite_set_volume(h, 0.5), KiteStatus::NotConnected);
        assert_eq!(kite_set_volume(h, f32::NAN), KiteStatus::InvalidArgument);
        assert_eq!(kite_set_video_enabled(h, false), KiteStatus::NotConnected);
        assert_eq!(
            kite_set_video_enabled_with_clipping(h, false, true),
            KiteStatus::NotConnected
        );
        assert_eq!(kite_free(h), KiteStatus::Ok);
        assert_eq!(kite_set_volume(h, 0.5), KiteStatus::InvalidHandle);
        assert_eq!(kite_set_video_enabled(h, true), KiteStatus::InvalidHandle);
    }

    #[test]
    fn save_clip_needs_a_folder_and_a_running_stream() {
        let h = kite_new(None, std::ptr::null_mut());
        let dir = CString::new("clips").unwrap();
        // SAFETY: null, and a valid NUL-terminated string.
        unsafe {
            assert_eq!(
                kite_save_clip(h, std::ptr::null()),
                KiteStatus::InvalidArgument
            );
            assert_eq!(kite_save_clip(h, dir.as_ptr()), KiteStatus::NotConnected);
        }
        assert_eq!(kite_free(h), KiteStatus::Ok);
        // SAFETY: as above.
        unsafe {
            assert_eq!(kite_save_clip(h, dir.as_ptr()), KiteStatus::InvalidHandle);
        }
    }

    fn device_options(audio_device: *const c_char) -> Option<StreamOptions> {
        let options = KiteConnectOptions {
            quality: 0,
            audio_only: 0,
            volume: 1.0,
            clip_seconds: 30,
            audio_device,
        };
        // SAFETY: points to a live struct; `audio_device` is null or NUL-terminated.
        unsafe { stream_options(&options) }
    }

    #[test]
    fn connect_options_carry_the_audio_device() {
        let device = |o: Option<StreamOptions>| o.map(|o| o.audio_device);
        assert_eq!(
            device(device_options(std::ptr::null())),
            Some(String::new())
        );
        assert_eq!(
            device(device_options(c"Speakers".as_ptr())),
            Some("Speakers".to_string())
        );
        assert_eq!(device(device_options(c"\xff".as_ptr())), None);
    }

    #[test]
    fn set_audio_device_needs_a_running_stream_and_utf8() {
        let h = kite_new(None, std::ptr::null_mut());
        // SAFETY: every pointer is null or a NUL-terminated literal.
        unsafe {
            assert_eq!(
                kite_set_audio_device(h, c"Speakers".as_ptr()),
                KiteStatus::NotConnected
            );
            assert_eq!(
                kite_set_audio_device(h, std::ptr::null()),
                KiteStatus::NotConnected
            );
            assert_eq!(
                kite_set_audio_device(h, c"\xff".as_ptr()),
                KiteStatus::InvalidArgument
            );
        }
        assert_eq!(kite_free(h), KiteStatus::Ok);
        // SAFETY: NUL-terminated literal.
        let status = unsafe { kite_set_audio_device(h, c"Speakers".as_ptr()) };
        assert_eq!(status, KiteStatus::InvalidHandle);
    }

    #[test]
    fn list_audio_outputs_needs_a_live_handle() {
        let h = kite_new(None, std::ptr::null_mut());
        let expected = if cfg!(feature = "native-webrtc") {
            KiteStatus::Ok
        } else {
            KiteStatus::Unsupported
        };
        assert_eq!(kite_list_audio_outputs(h), expected);
        assert_eq!(kite_free(h), KiteStatus::Ok);
        assert_eq!(kite_list_audio_outputs(h), KiteStatus::InvalidHandle);
    }

    #[test]
    fn last_error_is_never_null() {
        assert!(!kite_last_error().is_null());
        assert_eq!(fail("boom"), KiteStatus::Failed);
        // SAFETY: just set on this thread, NUL-terminated by CString.
        let text = unsafe { CStr::from_ptr(kite_last_error()) };
        assert_eq!(text.to_str().unwrap(), "boom");
    }

    #[test]
    fn redact_export_scrubs_tokens() {
        let c = CString::new("Authorization: Bearer abc.def").unwrap();
        // SAFETY: `c` is NUL-terminated and outlives the call.
        let out = unsafe { CStr::from_ptr(kite_redact(c.as_ptr())) }
            .to_str()
            .unwrap()
            .to_owned();
        assert!(out.contains("[REDACTED]"), "{out}");
        assert!(!out.contains("abc.def"), "{out}");
        // SAFETY: null is allowed.
        let empty = unsafe { CStr::from_ptr(kite_redact(std::ptr::null())) };
        assert_eq!(empty.to_str().unwrap(), "");
    }

    #[test]
    fn log_to_dir_writes_redacted_lines() {
        let dir = std::env::temp_dir().join(format!("kite-log-{}", std::process::id()));
        let c = CString::new(dir.to_str().unwrap()).unwrap();
        // SAFETY: `c` is NUL-terminated and outlives the call.
        assert_eq!(
            unsafe { kite_log_to_dir(c.as_ptr(), false) },
            KiteStatus::Ok
        );
        tracing::info!(target: "libkite", "Authorization: Bearer abc.def");
        // Synchronous: the line is on disk as soon as the log call returns, with no
        // guard to drop and no wait (a crash or exit right after must not lose it).
        let text: String = std::fs::read_dir(&dir)
            .into_iter()
            .flatten()
            .flatten()
            .filter_map(|e| std::fs::read_to_string(e.path()).ok())
            .collect();
        assert!(text.contains("[REDACTED]"), "{text}");
        assert!(!text.contains("abc.def"), "{text}");
        // SAFETY: as above.
        assert_eq!(
            unsafe { kite_log_to_dir(c.as_ptr(), false) },
            KiteStatus::Failed
        );
        assert!(!kite_last_error().is_null());
        // The appender may still hold the file open (Windows); leftover is harmless.
        let _ = std::fs::remove_dir_all(&dir);
    }

    static FREED_FROM_CALLBACK: AtomicU64 = AtomicU64::new(0);

    unsafe extern "C" fn free_self(user: *mut c_void, _event: *const KiteEvent) {
        let status = kite_free(user as KiteHandle);
        FREED_FROM_CALLBACK.store(status as u64 + 100, Ordering::SeqCst);
    }

    #[test]
    fn free_from_inside_the_callback_is_refused_not_deadlocked() {
        let h = kite_new(Some(free_self), std::ptr::null_mut());
        let engine = engine(h).unwrap();
        let emitter = Emitter {
            callback: Some(free_self),
            user_data: h as usize,
            closed: Mutex::new(false),
        };
        emitter.simple(KiteEventKind::Stats);
        assert_eq!(
            FREED_FROM_CALLBACK.load(Ordering::SeqCst),
            KiteStatus::Failed as u64 + 100
        );
        drop(engine);
        assert_eq!(
            kite_free(h),
            KiteStatus::Ok,
            "still alive, and freeable outside"
        );
    }

    #[test]
    fn no_callback_arrives_after_free_returns() {
        let h = kite_new(Some(count), std::ptr::null_mut());
        let engine = engine(h).unwrap();
        // A plain thread that emits as fast as it can and outlives the engine, like
        // the session's event thread. Only the emitter's own gate can stop it.
        let emitter = Arc::clone(&engine.emitter);
        std::thread::spawn(move || {
            while !emitter.is_closed() {
                emitter.simple(KiteEventKind::Stats);
            }
        });
        drop(engine);
        while CALLS.load(Ordering::SeqCst) < 100 {
            std::thread::yield_now();
        }
        assert_eq!(kite_free(h), KiteStatus::Ok);
        let at_free = CALLS.load(Ordering::SeqCst);
        std::thread::sleep(Duration::from_millis(100));
        assert_eq!(CALLS.load(Ordering::SeqCst), at_free);
    }
}
