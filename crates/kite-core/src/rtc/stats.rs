//! Pure stats accumulator: derives bitrate/fps/freezes from the engine's own
//! byte + decoded-frame counters, and carries str0m's receive stats (loss, jitter,
//! RTT, NACK/PLI) in the HUD's units. Ports the bitrate formula from
//! `ui/src/lib/connection/stats.ts`. Default build; unit-tested anywhere.

use std::time::Duration;

use super::StatsSnapshot;

/// H.264's RTP clock: jitter arrives in these ticks.
const VIDEO_RTP_HZ: f32 = 90_000.0;

/// Sample cadence the engine drives this at (ms). Matches the browser's 2 s.
pub const STATS_SAMPLE_MS: f64 = 2000.0;

#[derive(Default)]
pub struct StatsAccumulator {
    bytes_total: u64,
    frames_total: u64,
    freeze_count: u32,
    last_sample_ms: Option<f64>,
    last_bytes: u64,
    last_frames: u64,
    video_paused: bool,
    loss_pct: f32,
    jitter_ms: f32,
    rtt_ms: u32,
    nacks: u64,
    plis: u64,
    width: u32,
    height: u32,
}

impl StatsAccumulator {
    pub fn new() -> Self {
        Self::default()
    }

    /// Add the size of one received **video** access unit.
    pub fn record_video_bytes(&mut self, n: usize) {
        self.bytes_total = self.bytes_total.saturating_add(n as u64);
    }

    /// Set the running total of truly-decoded frames (monotonic).
    pub fn set_frames_decoded(&mut self, total: u64) {
        self.frames_total = total;
    }

    /// Say whether video is deliberately not being decoded (audio-only, or turned
    /// off by the host), so its absence is not counted as a freeze.
    pub fn set_video_paused(&mut self, paused: bool) {
        self.video_paused = paused;
    }

    /// Take str0m's stats for the incoming video. `loss` is a fraction, `jitter` in
    /// RTP ticks, `nacks` and `plis` running totals. A value str0m does not have
    /// yet keeps the last one.
    pub fn record_ingress(
        &mut self,
        loss: Option<f32>,
        jitter: u32,
        rtt: Option<Duration>,
        nacks: u64,
        plis: u64,
    ) {
        if let Some(loss) = loss {
            self.loss_pct = loss * 100.0;
        }
        self.jitter_ms = jitter as f32 * 1000.0 / VIDEO_RTP_HZ;
        if let Some(rtt) = rtt {
            self.record_rtt(rtt);
        }
        self.nacks = nacks;
        self.plis = plis;
    }

    /// A round-trip time from any source (the console may not send the report the
    /// per-stream one comes from).
    pub fn record_rtt(&mut self, rtt: Duration) {
        self.rtt_ms = u32::try_from(rtt.as_millis()).unwrap_or(u32::MAX);
    }

    /// Size of the frames being decoded.
    pub fn set_video_size(&mut self, width: u32, height: u32) {
        (self.width, self.height) = (width, height);
    }

    /// Produce a snapshot for `now_ms`, computing rates over the window since the
    /// previous sample. The first sample establishes a baseline (zero rates).
    pub fn sample(&mut self, now_ms: f64) -> StatsSnapshot {
        let (mut bitrate_kbps, mut fps) = (0u32, 0u32);
        if let Some(prev_ms) = self.last_sample_ms {
            let dt = (now_ms - prev_ms) / 1000.0;
            if dt > 0.0 {
                let bytes_delta = self.bytes_total.saturating_sub(self.last_bytes);
                bitrate_kbps = ((bytes_delta as f64 * 8.0) / dt / 1000.0).round() as u32;
                let frames_delta = self.frames_total.saturating_sub(self.last_frames);
                fps = (frames_delta as f64 / dt).round() as u32;
                if frames_delta == 0 && self.frames_total > 0 && !self.video_paused {
                    self.freeze_count += 1;
                }
            }
        }
        self.last_sample_ms = Some(now_ms);
        self.last_bytes = self.bytes_total;
        self.last_frames = self.frames_total;
        StatsSnapshot {
            bitrate_kbps,
            fps,
            frames_decoded: self.frames_total,
            freeze_count: self.freeze_count,
            loss_pct: self.loss_pct,
            jitter_ms: self.jitter_ms,
            rtt_ms: self.rtt_ms,
            nacks: self.nacks,
            plis: self.plis,
            width: self.width,
            height: self.height,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn receive_stats_are_in_the_huds_units() {
        let mut a = StatsAccumulator::new();
        // 2% lost, 450 ticks of jitter at 90 kHz = 5 ms, RTT 23 ms.
        a.record_ingress(Some(0.02), 450, Some(Duration::from_millis(23)), 7, 2);
        a.set_video_size(1280, 720);
        let s = a.sample(0.0);
        assert!((s.loss_pct - 2.0).abs() < 1e-4, "{}", s.loss_pct);
        assert!((s.jitter_ms - 5.0).abs() < 1e-4, "{}", s.jitter_ms);
        assert_eq!((s.rtt_ms, s.nacks, s.plis), (23, 7, 2));
        assert_eq!((s.width, s.height), (1280, 720));
    }

    #[test]
    fn a_report_without_loss_or_rtt_keeps_the_last_ones() {
        let mut a = StatsAccumulator::new();
        a.record_ingress(Some(0.5), 90, Some(Duration::from_millis(40)), 1, 0);
        a.record_ingress(None, 180, None, 3, 1);
        let s = a.sample(0.0);
        assert!((s.loss_pct - 50.0).abs() < 1e-4);
        assert_eq!(s.rtt_ms, 40);
        assert!((s.jitter_ms - 2.0).abs() < 1e-4);
        assert_eq!((s.nacks, s.plis), (3, 1));
    }

    #[test]
    fn no_new_frames_is_a_freeze_unless_video_is_paused() {
        let mut a = StatsAccumulator::new();
        a.set_frames_decoded(120);
        a.sample(0.0);
        assert_eq!(a.sample(2000.0).freeze_count, 1);
        a.set_video_paused(true);
        assert_eq!(a.sample(4000.0).freeze_count, 1);
        a.set_video_paused(false);
        assert_eq!(a.sample(6000.0).freeze_count, 2);
    }

    #[test]
    fn first_sample_is_baseline_zero_rates() {
        let mut a = StatsAccumulator::new();
        a.record_video_bytes(10_000);
        a.set_frames_decoded(5);
        let s = a.sample(1000.0);
        assert_eq!(s.bitrate_kbps, 0); // no prior window
        assert_eq!(s.fps, 0);
        assert_eq!(s.frames_decoded, 5);
    }

    #[test]
    fn bitrate_uses_bytes_times_8_over_seconds_over_1000() {
        let mut a = StatsAccumulator::new();
        let _ = a.sample(0.0); // baseline at t=0
        a.record_video_bytes(125_000); // 125 KB in 1.0 s → 1000 kbps
        let s = a.sample(1000.0);
        assert_eq!(s.bitrate_kbps, 1000);
    }

    #[test]
    fn fps_is_frame_delta_over_seconds() {
        let mut a = StatsAccumulator::new();
        let _ = a.sample(0.0);
        a.set_frames_decoded(60); // 60 frames in 1.0 s
        let s = a.sample(1000.0);
        assert_eq!(s.fps, 60);
        assert_eq!(s.frames_decoded, 60);
    }

    #[test]
    fn freeze_count_increments_when_flowing_then_no_progress() {
        let mut a = StatsAccumulator::new();
        let _ = a.sample(0.0);
        a.set_frames_decoded(30);
        let _ = a.sample(1000.0); // flowing (30 frames)
        // next window: no new frames
        let s = a.sample(2000.0);
        assert_eq!(s.fps, 0);
        assert_eq!(s.freeze_count, 1);
    }
}
