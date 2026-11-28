//! `SharedFrame`: the cross-thread render seam. The engine's decode thread `put`s
//! decoded frames; the GTK thread takes them for display.
//!
//! Two ways to take:
//! - [`take_due`](SharedFrame::take_due): paced playout for the app window. Frames
//!   wait in a short queue and come out on their own timestamps plus a small fixed
//!   delay, so uneven arrival is shown evenly.
//! - [`take_latest`](SharedFrame::take_latest): the freshest frame, dropping the
//!   rest. Used by the standalone GLArea renderer and the examples.
//!
//! Why the queue: frames arrive 60 a second but in bursts (measured 2026-11-16: gaps
//! of 8 ms and 28 ms alternating). With a single latest-wins slot polled every 16 ms,
//! 12 to 22 frames a second were overwritten unseen and gameplay showed 37 to 48 fps.

use std::collections::VecDeque;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

use crate::rtc::media::DecodedFrame;

/// Frames held for playout. More than this means the display is not keeping up, and
/// the oldest are dropped so latency stays bounded.
const QUEUE_CAP: usize = 8; // SPIKE (throwaway): was 4
/// How long a frame waits past its timestamp-derived slot. Covers the measured arrival
/// jitter (about +-12 ms) at the cost of that much latency.
const PLAYOUT_DELAY: Duration = Duration::from_millis(12);
/// SPIKE (throwaway): KITE_SPIKE_PLAYOUT_MS=<ms> overrides the playout delay.
fn playout_delay() -> Duration {
    static D: std::sync::OnceLock<Duration> = std::sync::OnceLock::new();
    *D.get_or_init(|| {
        std::env::var("KITE_SPIKE_PLAYOUT_MS")
            .ok()
            .and_then(|v| v.parse().ok())
            .map_or(PLAYOUT_DELAY, Duration::from_millis)
    })
}
/// A frame further than this from its slot means the timeline broke (stream restart,
/// freeze, clock drift): start a new timeline from that frame instead of waiting.
const RESYNC: Duration = Duration::from_millis(100);

/// SPIKE (throwaway): client-side latency. The engine notes when each frame's first
/// packet arrived; `put` and `take_due` measure from there to "decoded" and "taken
/// for drawing". Cumulative percentiles are printed every 600 frames.
#[derive(Default)]
struct Latency {
    arrivals: VecDeque<(u64, Instant)>,
    decoded_ms: Vec<f32>,
    taken_ms: Vec<f32>,
    late_ms: Vec<f32>,
    depth: Vec<f32>,
}
static REANCHOR: std::sync::atomic::AtomicU32 = std::sync::atomic::AtomicU32::new(0);
static NEWLINE: std::sync::atomic::AtomicU32 = std::sync::atomic::AtomicU32::new(0);
static LATENCY: Mutex<Latency> = Mutex::new(Latency {
    arrivals: VecDeque::new(),
    decoded_ms: Vec::new(),
    taken_ms: Vec::new(),
    late_ms: Vec::new(),
    depth: Vec::new(),
});

pub fn spike_note_arrival(pts_micros: u64, at: Instant) {
    let mut l = LATENCY.lock().unwrap();
    l.arrivals.push_back((pts_micros, at));
    if l.arrivals.len() > 256 {
        l.arrivals.pop_front();
    }
}

fn spike_measure(pts_micros: u64, taken: bool) {
    spike_measure2(pts_micros, taken, 0.0, 0.0)
}
fn spike_measure2(pts_micros: u64, taken: bool, late: f32, depth: f32) {
    let mut l = LATENCY.lock().unwrap();
    if taken {
        l.late_ms.push(late);
        l.depth.push(depth);
    }
    let Some(&(_, at)) = l.arrivals.iter().find(|(p, _)| *p == pts_micros) else {
        return;
    };
    let ms = at.elapsed().as_secs_f32() * 1000.0;
    if !taken {
        l.decoded_ms.push(ms);
        return;
    }
    l.taken_ms.push(ms);
    if l.taken_ms.len() % 600 == 0 {
        let pct = |v: &Vec<f32>| {
            let mut s = v.clone();
            s.sort_by(f32::total_cmp);
            let at = |q: f32| s[((s.len() - 1) as f32 * q) as usize];
            format!("p50={:.1} p95={:.1} p99={:.1}", at(0.5), at(0.95), at(0.99))
        };
        eprintln!(
            "[spike] LATENCY n={} arrival->decoded {} | arrival->drawn {} ms | taken late by {} ms | depth {} | reanchor={} newline={}",
            l.taken_ms.len(),
            pct(&l.decoded_ms),
            pct(&l.taken_ms),
            pct(&l.late_ms),
            pct(&l.depth),
            REANCHOR.load(Ordering::Relaxed),
            NEWLINE.load(Ordering::Relaxed)
        );
    }
}

#[derive(Default)]
struct Playout {
    queue: VecDeque<DecodedFrame>,
    /// (frame timestamp, local time) pair that anchors the timeline.
    base: Option<(u64, Instant)>,
}

impl Playout {
    /// SPIKE (throwaway): keep the timeline on the earliest arrival seen. Without this
    /// a first frame that came late holds every later frame back by that lateness
    /// (measured 2026-11-27: a steady 54 ms from arrival to draw instead of 16 ms).
    // ponytail: only ever moves earlier; a sender clock running slow is left to RESYNC.
    fn note_arrival(&mut self, pts: u64, now: Instant) {
        if let Some((pts0, t0)) = self.base
            && let Some(d) = pts.checked_sub(pts0)
            && t0 + Duration::from_micros(d) > now
        {
            // Shift the line, keep its origin: frames still queued are older than
            // this one and must stay on the same timeline.
            self.base = now.checked_sub(Duration::from_micros(d)).map(|t| (pts0, t));
            REANCHOR.fetch_add(1, Ordering::Relaxed);
        }
    }

    /// Local time the front frame is due, anchoring the timeline to it when there is
    /// none or when it has drifted more than [`RESYNC`] from `now`.
    fn front_due(&mut self, now: Instant) -> Option<Instant> {
        let pts = self.queue.front()?.pts_micros;
        let due = self.base.and_then(|(pts0, t0)| {
            let due = t0 + Duration::from_micros(pts.checked_sub(pts0)?) + playout_delay();
            let off = if due > now { due - now } else { now - due };
            (off <= RESYNC).then_some(due)
        });
        Some(due.unwrap_or_else(|| {
            // New timeline: this frame is due now. SPIKE (throwaway): later frames
            // wait the full playout delay past it. Anchoring at `now - delay` (as
            // before) left them no margin at all when this frame was a fast one.
            self.base = Some((pts, now));
            NEWLINE.fetch_add(1, Ordering::Relaxed);
            now
        }))
    }
}

#[derive(Default)]
pub struct SharedFrame {
    playout: Mutex<Playout>,
    pending: AtomicBool,
    cleared: AtomicBool,
}

impl SharedFrame {
    pub fn new() -> Arc<Self> {
        Arc::new(Self::default())
    }

    pub fn put(&self, frame: DecodedFrame) {
        // SPIKE (throwaway): gaps between the last arrivals, printed on overflow.
        static GAPS: Mutex<(Option<Instant>, VecDeque<f32>)> = Mutex::new((None, VecDeque::new()));
        let gaps: Vec<f32> = {
            let mut g = GAPS.lock().unwrap();
            let now = Instant::now();
            if let Some(prev) = g.0.replace(now) {
                g.1.push_back((now - prev).as_secs_f32() * 1000.0);
                if g.1.len() > 12 {
                    g.1.pop_front();
                }
            }
            g.1.iter().map(|v| (v * 10.0).round() / 10.0).collect()
        };
        spike_measure(frame.pts_micros, false);
        let mut p = self.playout.lock().unwrap();
        p.note_arrival(frame.pts_micros, Instant::now());
        p.queue.push_back(frame);
        if p.queue.len() > QUEUE_CAP {
            // SPIKE (throwaway): why did the queue fill? Show each queued frame's
            // timestamp step and how far its slot is from now.
            let now = Instant::now();
            let pts: Vec<u64> = p.queue.iter().map(|f| f.pts_micros).collect();
            let steps: Vec<i64> = pts.windows(2).map(|w| w[1] as i64 - w[0] as i64).collect();
            let front_in_ms = p.base.map(|(pts0, t0)| {
                let due = t0 + Duration::from_micros(pts[0].saturating_sub(pts0)) + playout_delay();
                (due.max(now) - now).as_secs_f32() * 1000.0 - (now.max(due) - due).as_secs_f32() * 1000.0
            });
            eprintln!("[spike] QUEUE OVERFLOW: pts steps(us)={steps:?} front due in {front_in_ms:?} ms; arrival gaps(ms)={gaps:?}");
            // Behind: keep the newest frame only and start a new timeline from it.
            let keep = p.queue.len() - 1;
            p.queue.drain(..keep);
            p.base = None;
        }
        self.pending.store(true, Ordering::Release);
    }

    /// The next frame, if its playout time has come.
    pub fn take_due(&self, now: Instant) -> Option<DecodedFrame> {
        let mut p = self.playout.lock().unwrap();
        let due = p.front_due(now)?;
        if due > now {
            return None;
        }
        let depth = p.queue.len() as f32;
        let frame = p.queue.pop_front();
        if let Some(f) = &frame {
            spike_measure2(f.pts_micros, true, (now - due).as_secs_f32() * 1000.0, depth);
        }
        self.pending.store(!p.queue.is_empty(), Ordering::Release);
        frame
    }

    /// True when [`take_due`](Self::take_due) would return a frame at `now`.
    pub fn has_due(&self, now: Instant) -> bool {
        self.has_pending()
            && self
                .playout
                .lock()
                .unwrap()
                .front_due(now)
                .is_some_and(|due| due <= now)
    }

    /// The freshest frame, discarding any older ones still queued.
    pub fn take_latest(&self) -> Option<DecodedFrame> {
        let mut p = self.playout.lock().unwrap();
        let frame = p.queue.pop_back();
        p.queue.clear();
        p.base = None;
        self.pending.store(false, Ordering::Release);
        frame
    }

    /// Drop any unconsumed frames and tell the renderer to forget its picture.
    /// Called when a stream ends so its last frame never lingers on screen.
    pub fn clear(&self) {
        *self.playout.lock().unwrap() = Playout::default();
        self.pending.store(false, Ordering::Release);
        self.cleared.store(true, Ordering::Release);
    }

    /// True once after each [`clear`](Self::clear).
    pub fn take_cleared(&self) -> bool {
        self.cleared.swap(false, Ordering::AcqRel)
    }

    pub fn has_pending(&self) -> bool {
        self.pending.load(Ordering::Acquire)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::rtc::media::{DecodedFrame, FramePixels, PixelFormat};

    fn frame(tag: u8) -> DecodedFrame {
        DecodedFrame {
            width: 2,
            height: 2,
            pts_micros: tag as u64,
            pixels: FramePixels::Cpu {
                format: PixelFormat::I420,
                planes: vec![vec![tag; 4], vec![tag; 1], vec![tag; 1]],
                strides: vec![2, 1, 1],
            },
        }
    }

    #[test]
    fn clear_drops_the_frame_and_reports_once() {
        let sink = SharedFrame::new();
        sink.put(frame(3));
        sink.clear();
        assert!(!sink.has_pending() && sink.take_latest().is_none());
        assert!(sink.take_cleared());
        assert!(!sink.take_cleared(), "reported once");
    }

    #[test]
    fn take_latest_is_none_when_empty() {
        let sink = SharedFrame::new();
        assert!(sink.take_latest().is_none());
    }

    #[test]
    fn put_then_take_returns_the_frame_once() {
        let sink = SharedFrame::new();
        sink.put(frame(7));
        let got = sink.take_latest().expect("a frame");
        assert_eq!(got.pts_micros, 7);
        assert!(sink.take_latest().is_none(), "consumed — slot now empty");
    }

    #[test]
    fn has_pending_tracks_put_and_take() {
        let sink = SharedFrame::new();
        assert!(!sink.has_pending(), "empty → nothing pending");
        sink.put(frame(1));
        assert!(sink.has_pending(), "after put → pending");
        let _ = sink.take_latest();
        assert!(!sink.has_pending(), "after take → not pending");
    }

    #[test]
    fn put_replaces_an_unconsumed_frame_latest_wins() {
        let sink = SharedFrame::new();
        sink.put(frame(1));
        sink.put(frame(2)); // 1 was never taken → dropped
        assert_eq!(sink.take_latest().unwrap().pts_micros, 2);
        assert!(sink.take_latest().is_none());
    }

    fn at(ms: u64) -> DecodedFrame {
        let mut f = frame(0);
        f.pts_micros = ms * 1000;
        f
    }

    #[test]
    fn take_due_paces_a_burst_by_timestamp() {
        let sink = SharedFrame::new();
        let t = Instant::now();
        // Two frames 16 ms apart in stream time arrive together.
        sink.put(at(1000));
        sink.put(at(1016));
        assert_eq!(
            sink.take_due(t).unwrap().pts_micros,
            1_000_000,
            "first frame starts the timeline"
        );
        assert!(
            sink.take_due(t + Duration::from_millis(8)).is_none(),
            "second is not due yet"
        );
        assert!(sink.has_pending() && !sink.has_due(t + Duration::from_millis(8)));
        assert_eq!(
            sink.take_due(t + Duration::from_millis(16) + PLAYOUT_DELAY)
                .unwrap()
                .pts_micros,
            1_016_000
        );
        assert!(!sink.has_pending());
    }

    #[test]
    fn a_late_first_frame_does_not_delay_the_rest() {
        let sink = SharedFrame::new();
        // Frame 0 is shown 40 ms late; frame 1 (16 ms later in stream time) arrives now.
        sink.put(at(1000));
        std::thread::sleep(Duration::from_millis(40));
        assert!(sink.take_due(Instant::now()).is_some());
        sink.put(at(1016));
        assert!(
            sink.take_due(Instant::now() + PLAYOUT_DELAY + Duration::from_millis(1))
                .is_some(),
            "due one playout delay after it arrived, not 16 ms after the late frame"
        );
    }

    #[test]
    fn take_due_resyncs_after_a_gap_instead_of_waiting() {
        let sink = SharedFrame::new();
        let t = Instant::now();
        sink.put(at(1000));
        assert!(sink.take_due(t).is_some());
        // Half a second of nothing, then a frame whose timestamp jumped 5 s.
        sink.put(at(6000));
        assert!(
            sink.take_due(t + Duration::from_millis(500)).is_some(),
            "shown at once on a new timeline"
        );
    }

    #[test]
    fn put_past_the_cap_keeps_only_the_newest() {
        let sink = SharedFrame::new();
        for i in 0..=QUEUE_CAP as u64 {
            sink.put(at(1000 + 16 * i));
        }
        let t = Instant::now();
        assert_eq!(
            sink.take_due(t).unwrap().pts_micros,
            (1000 + 16 * QUEUE_CAP as u64) * 1000
        );
        assert!(sink.take_due(t).is_none());
    }

    #[test]
    fn shared_across_threads() {
        use std::sync::Arc;
        let sink = SharedFrame::new();
        let w = Arc::clone(&sink);
        std::thread::spawn(move || w.put(frame(9))).join().unwrap();
        assert_eq!(sink.take_latest().unwrap().pts_micros, 9);
    }
}
