//! Audio output: a pure, bounded sample ring (unit-tested in the default build)
//! drained by a cpal output stream (gated behind `native-webrtc`).

use std::collections::VecDeque;
use std::sync::Mutex;
use std::sync::atomic::{AtomicBool, AtomicU32, Ordering};

/// A bounded interleaved-i16 sample ring. The decode side `push`es; the audio
/// callback `fill`s. On overflow the oldest samples are dropped (favor latency
/// over backlog); on underrun the tail is filled with silence. `fill` applies a
/// per-output gain (volume), read lock-free from `gain`.
///
/// With a non-zero `prebuffer`, `fill` plays silence until that many samples
/// are queued, and re-arms after any underrun: a bursty producer (IPC-fed
/// audio) then costs one short gap instead of a crackle on every late chunk.
pub struct AudioRing {
    buf: Mutex<VecDeque<i16>>,
    cap: usize,
    prebuffer: usize,
    /// Written only while `buf` is locked; atomic just to keep `fill` `&self`.
    primed: AtomicBool,
    /// Output gain as f32 bits; 1.0 = unity. Applied in `fill`.
    gain: AtomicU32,
}

impl AudioRing {
    pub fn new(cap: usize) -> Self {
        Self::with_prebuffer(cap, 0)
    }

    /// A ring that holds playback back until `prebuffer` samples are queued.
    pub fn with_prebuffer(cap: usize, prebuffer: usize) -> Self {
        Self {
            buf: Mutex::new(VecDeque::with_capacity(cap)),
            cap,
            prebuffer: prebuffer.min(cap),
            primed: AtomicBool::new(prebuffer == 0),
            gain: AtomicU32::new(1.0_f32.to_bits()),
        }
    }

    /// Set the output gain. 0.0 = mute, 1.0 = unity; clamped to [0, 2].
    pub fn set_gain(&self, gain: f32) {
        self.gain
            .store(gain.clamp(0.0, 2.0).to_bits(), Ordering::Relaxed);
    }

    /// The output gain set last (1.0 until set).
    pub fn gain(&self) -> f32 {
        f32::from_bits(self.gain.load(Ordering::Relaxed))
    }

    pub fn push(&self, samples: &[i16]) {
        let mut buf = self.buf.lock().unwrap();
        buf.extend(samples.iter().copied());
        while buf.len() > self.cap {
            buf.pop_front();
        }
    }

    /// Fill `out` from the ring (gain-scaled); any shortfall becomes silence (0).
    pub fn fill(&self, out: &mut [i16]) {
        let gain = self.gain();
        let mut buf = self.buf.lock().unwrap();
        if !self.primed.load(Ordering::Relaxed) {
            if buf.len() < self.prebuffer {
                out.fill(0);
                return;
            }
            self.primed.store(true, Ordering::Relaxed);
        }
        if self.prebuffer > 0 && buf.len() < out.len() {
            self.primed.store(false, Ordering::Relaxed);
        }
        for slot in out.iter_mut() {
            let s = buf.pop_front().unwrap_or(0);
            *slot = if gain == 1.0 {
                s
            } else {
                (s as f32 * gain).clamp(i16::MIN as f32, i16::MAX as f32) as i16
            };
        }
    }
}

/// Which of `names` (the output devices, in cpal's order) to open for `requested`.
/// `None` means the system default: asked for with an empty name, or the name is
/// gone. Exact friendly-name match, as 1.x's `audio_out::Player::open`, so a
/// device saved by 1.x picks the same device here.
pub fn pick_device(names: &[String], requested: &str) -> Option<usize> {
    if requested.is_empty() {
        return None;
    }
    names.iter().position(|n| n == requested)
}

#[cfg(feature = "native-webrtc")]
mod cpal_sink {
    use std::sync::Arc;
    use std::sync::atomic::{AtomicBool, Ordering};

    use cpal::traits::{DeviceTrait, HostTrait, StreamTrait};

    use super::{AudioRing, pick_device};
    use crate::rtc::media::AudioPcm;
    use crate::rtc::{Result, RtcError};

    /// Output devices with their friendly names (empty when cpal can't name one).
    fn named_devices(host: &cpal::Host) -> Vec<(cpal::Device, String)> {
        host.output_devices()
            .map(|devs| {
                devs.map(|d| {
                    let name = d
                        .description()
                        .map(|desc| desc.name().to_owned())
                        .unwrap_or_default();
                    (d, name)
                })
                .collect()
            })
            .unwrap_or_default()
    }

    /// Names of the output devices, for a picker. Empty if they can't be listed.
    pub fn output_devices() -> Vec<String> {
        named_devices(&cpal::default_host())
            .into_iter()
            .map(|(_, name)| name)
            .filter(|name| !name.is_empty())
            .collect()
    }

    /// Plays 48 kHz stereo PCM through one output device. Holds the cpal stream
    /// alive; `submit` pushes decoded PCM into the shared ring.
    pub struct AudioSink {
        ring: Arc<AudioRing>,
        failed: Arc<AtomicBool>,
        _stream: cpal::Stream,
    }

    impl AudioSink {
        /// ~200 ms of 48 kHz stereo buffered (favor low latency).
        const RING_CAP: usize = 48_000 * 2 / 5;

        /// Open the output device named `device`, or the system default when it
        /// is empty or no longer present.
        pub fn new(device: &str) -> Result<Self> {
            let host = cpal::default_host();
            let mut devices = named_devices(&host);
            let names: Vec<String> = devices.iter().map(|(_, n)| n.clone()).collect();
            let named = pick_device(&names, device).map(|i| devices.swap_remove(i).0);
            if named.is_none() && !device.is_empty() {
                tracing::warn!("audio device {device:?} not found, using default");
            }
            let device = named
                .or_else(|| host.default_output_device())
                .ok_or_else(|| RtcError::Decode("no audio output device".into()))?;
            // cpal 0.18 turned SampleRate from a newtype into a plain alias, so
            // the rate is written bare rather than wrapped.
            let config = cpal::StreamConfig {
                channels: 2,
                sample_rate: 48_000,
                buffer_size: cpal::BufferSize::Default,
            };
            let ring = Arc::new(AudioRing::new(Self::RING_CAP));
            let failed = Arc::new(AtomicBool::new(false));
            let (cb_ring, cb_failed) = (ring.clone(), failed.clone());
            let stream = device
                // 0.18 takes the config by value; nothing reads it afterwards.
                .build_output_stream(
                    config,
                    move |out: &mut [i16], _| cb_ring.fill(out),
                    move |e| {
                        tracing::warn!("cpal stream error: {e}");
                        cb_failed.store(true, Ordering::Relaxed);
                    },
                    None,
                )
                .map_err(|e| RtcError::Decode(format!("build audio stream: {e}")))?;
            stream
                .play()
                .map_err(|e| RtcError::Decode(format!("play audio stream: {e}")))?;
            Ok(Self {
                ring,
                failed,
                _stream: stream,
            })
        }

        pub fn submit(&self, pcm: &AudioPcm) {
            self.ring.push(&pcm.samples);
        }

        /// Set the playback volume (0.0 = mute, 1.0 = unity).
        pub fn set_volume(&self, gain: f32) {
            self.ring.set_gain(gain);
        }

        /// The playback volume set last.
        pub fn volume(&self) -> f32 {
            self.ring.gain()
        }

        /// The stream reported an error (e.g. its device was unplugged); it will
        /// play nothing more and should be replaced.
        pub fn failed(&self) -> bool {
            self.failed.load(Ordering::Relaxed)
        }
    }
}

#[cfg(feature = "native-webrtc")]
pub use cpal_sink::{AudioSink, output_devices};

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn pick_device_matches_by_exact_name_else_default() {
        let names = ["Speakers".to_owned(), "Headphones".to_owned()];
        assert_eq!(pick_device(&names, "Headphones"), Some(1));
        assert_eq!(pick_device(&names, ""), None, "empty = system default");
        assert_eq!(pick_device(&names, "Gone"), None, "missing = default");
        assert_eq!(
            pick_device(&names, "headphones"),
            None,
            "case-sensitive, as 1.x"
        );
    }

    #[test]
    fn ring_pushes_and_drains_in_order() {
        let ring = AudioRing::new(8);
        ring.push(&[1, 2, 3, 4]);
        let mut out = [0i16; 2];
        ring.fill(&mut out);
        assert_eq!(out, [1, 2]);
        ring.fill(&mut out);
        assert_eq!(out, [3, 4]);
    }

    #[test]
    fn underrun_fills_silence() {
        let ring = AudioRing::new(8);
        ring.push(&[5]);
        let mut out = [9i16; 3];
        ring.fill(&mut out);
        assert_eq!(out, [5, 0, 0]);
    }

    #[test]
    fn gain_scales_samples_on_fill() {
        let ring = AudioRing::new(8);
        ring.set_gain(0.5);
        ring.push(&[100, -100]);
        let mut out = [0i16; 2];
        ring.fill(&mut out);
        assert_eq!(out, [50, -50]);
    }

    #[test]
    fn gain_zero_mutes_and_clamps_high_gain() {
        let muted = AudioRing::new(8);
        muted.set_gain(0.0);
        muted.push(&[1000, -2000]);
        let mut out = [0i16; 2];
        muted.fill(&mut out);
        assert_eq!(out, [0, 0]);

        // 2x gain on a near-max sample clamps to i16::MAX, not wrap.
        let loud = AudioRing::new(8);
        loud.set_gain(2.0);
        loud.push(&[20_000]);
        let mut one = [0i16; 1];
        loud.fill(&mut one);
        assert_eq!(one, [i16::MAX]);
    }

    #[test]
    fn overflow_drops_oldest() {
        let ring = AudioRing::new(4);
        ring.push(&[1, 2, 3, 4, 5, 6]); // 6 > 4 → keep newest 4
        let mut out = [0i16; 4];
        ring.fill(&mut out);
        assert_eq!(out, [3, 4, 5, 6]);
    }

    #[test]
    fn prebuffer_holds_playback_until_filled_and_rearms_after_underrun() {
        let ring = AudioRing::with_prebuffer(16, 4);
        let mut out = [9i16; 2];

        ring.push(&[1, 2, 3]);
        ring.fill(&mut out);
        assert_eq!(out, [0, 0], "below the prebuffer: silence, samples kept");

        ring.push(&[4]);
        ring.fill(&mut out);
        assert_eq!(out, [1, 2], "prebuffer reached: plays in order");

        ring.fill(&mut out);
        assert_eq!(out, [3, 4]);

        // Empty now: the underrun re-arms, so a lone late sample waits.
        ring.fill(&mut out);
        assert_eq!(out, [0, 0]);
        ring.push(&[5]);
        ring.fill(&mut out);
        assert_eq!(out, [0, 0], "re-armed: waits for the prebuffer again");
    }
}
