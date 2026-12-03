//! What the host asks of a stream, and the two pieces of wire text that carry it.
//!
//! Kite only receives video, so quality is a request to the console's encoder: the
//! bitrate cap goes into our SDP offer and the frame size into the
//! `dimensionschanged` config message. Ported from `ui/src/lib/connection/`
//! `streamQuality.ts` and `sdpBitrate.ts`. Pure; default build.

/// A quality preset. `Auto` is 1080p with no bitrate cap.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Quality {
    #[default]
    Auto,
    High,
    Medium,
    Low,
}

impl Quality {
    /// Frame size asked of the console, as (width, height).
    pub fn dimensions(self) -> (u32, u32) {
        match self {
            Self::Auto | Self::High => (1920, 1080),
            Self::Medium | Self::Low => (1280, 720),
        }
    }

    /// Video bitrate cap in kbps. `None` means no cap.
    pub fn max_bitrate_kbps(self) -> Option<u32> {
        match self {
            Self::Auto => None,
            Self::High => Some(15_000),
            Self::Medium => Some(8_000),
            Self::Low => Some(4_000),
        }
    }
}

/// Options fixed for the life of one stream, reconnects included.
#[derive(Debug, Clone, PartialEq)]
pub struct StreamOptions {
    pub quality: Quality,
    /// Negotiate no video at all: nothing is decoded or drawn.
    pub audio_only: bool,
    /// Starting playback gain: 0.0 is mute, 1.0 is unity. Changed later with
    /// `RtcHandle::set_volume`; the engine keeps the latest value across reconnects.
    pub volume: f32,
    /// How many seconds a clip holds. 0 turns clipping off: nothing is buffered.
    pub clip_seconds: u32,
    /// Starting output device, by its friendly name (as 1.x saves it). Empty means
    /// the system default, as does a name no longer present. Changed later with
    /// `RtcHandle::set_audio_device`; kept across reconnects like `volume`.
    pub audio_device: String,
}

/// The longest clip, as in 1.x (15, 30 or 60 s). A 60 s buffer at 17 Mbps is ~130 MB.
pub const MAX_CLIP_SECONDS: u32 = 60;

impl Default for StreamOptions {
    fn default() -> Self {
        Self {
            quality: Quality::Auto,
            audio_only: false,
            volume: 1.0,
            clip_seconds: 30,
            audio_device: String::new(),
        }
    }
}

/// Cap the video bitrate in an SDP offer: `b=AS` and `b=TIAS` lines right after the
/// video section's `c=` line, where RFC 4566 wants them. Any cap already there is
/// replaced; `None` only removes. A video section without a `c=` line is left
/// uncapped.
pub fn cap_video_bitrate(sdp: &str, max_kbps: Option<u32>) -> String {
    let eol = if sdp.contains("\r\n") { "\r\n" } else { "\n" };
    let mut out: Vec<String> = Vec::new();
    let mut in_video = false;
    for line in sdp.split('\n').map(|l| l.trim_end_matches('\r')) {
        if line.starts_with("m=") {
            in_video = line.starts_with("m=video");
        } else if in_video && (line.starts_with("b=AS:") || line.starts_with("b=TIAS:")) {
            continue;
        }
        out.push(line.to_owned());
        if in_video
            && line.starts_with("c=")
            && let Some(kbps) = max_kbps
        {
            out.push(format!("b=AS:{kbps}"));
            out.push(format!("b=TIAS:{}", u64::from(kbps) * 1000));
        }
    }
    out.join(eol)
}

/// Content of the `/streaming/characteristics/dimensionschanged` config message.
pub fn dimensions_content(width: u32, height: u32) -> String {
    format!(
        r#"{{"horizontal":{width},"vertical":{height},"preferredWidth":{width},"preferredHeight":{height},"safeAreaLeft":0,"safeAreaTop":0,"safeAreaRight":{width},"safeAreaBottom":{height}}}"#
    )
}

#[cfg(test)]
mod tests {
    use super::*;

    const SDP: &str = "v=0\r\no=- 0 0 IN IP4 127.0.0.1\r\ns=-\r\nt=0 0\r\n\
        m=audio 9 UDP/TLS/RTP/SAVPF 111\r\nc=IN IP4 0.0.0.0\r\na=rtpmap:111 opus/48000/2\r\n\
        m=video 9 UDP/TLS/RTP/SAVPF 96\r\nc=IN IP4 0.0.0.0\r\na=rtpmap:96 H264/90000\r\n";

    #[test]
    fn default_audio_device_is_the_system_default() {
        assert_eq!(StreamOptions::default().audio_device, "");
    }

    #[test]
    fn presets_match_the_1x_settings() {
        assert_eq!(Quality::Auto.dimensions(), (1920, 1080));
        assert_eq!(Quality::Auto.max_bitrate_kbps(), None);
        assert_eq!(Quality::High.dimensions(), (1920, 1080));
        assert_eq!(Quality::High.max_bitrate_kbps(), Some(15_000));
        assert_eq!(Quality::Medium.dimensions(), (1280, 720));
        assert_eq!(Quality::Medium.max_bitrate_kbps(), Some(8_000));
        assert_eq!(Quality::Low.dimensions(), (1280, 720));
        assert_eq!(Quality::Low.max_bitrate_kbps(), Some(4_000));
    }

    #[test]
    fn cap_goes_right_after_the_video_c_line() {
        let out = cap_video_bitrate(SDP, Some(8000));
        assert!(out.contains(
            "m=video 9 UDP/TLS/RTP/SAVPF 96\r\nc=IN IP4 0.0.0.0\r\nb=AS:8000\r\nb=TIAS:8000000\r\na=rtpmap:96"
        ));
    }

    #[test]
    fn audio_section_is_untouched() {
        let out = cap_video_bitrate(SDP, Some(8000));
        let audio = &out[out.find("m=audio").unwrap()..out.find("m=video").unwrap()];
        assert!(!audio.contains("b="));
    }

    #[test]
    fn an_existing_cap_is_replaced_not_stacked() {
        let twice = cap_video_bitrate(&cap_video_bitrate(SDP, Some(8000)), Some(4000));
        assert!(twice.contains("b=AS:4000"));
        assert!(!twice.contains("b=AS:8000"));
        assert_eq!(twice.matches("b=AS:").count(), 1);
        assert_eq!(twice.matches("b=TIAS:").count(), 1);
    }

    #[test]
    fn no_cap_strips_an_existing_one_and_changes_nothing_else() {
        assert_eq!(
            cap_video_bitrate(&cap_video_bitrate(SDP, Some(8000)), None),
            SDP
        );
        assert_eq!(cap_video_bitrate(SDP, None), SDP);
    }

    #[test]
    fn a_video_section_without_a_c_line_is_left_uncapped() {
        let no_c = SDP.replace(
            "m=video 9 UDP/TLS/RTP/SAVPF 96\r\nc=IN IP4 0.0.0.0",
            "m=video 9 UDP/TLS/RTP/SAVPF 96",
        );
        assert!(!cap_video_bitrate(&no_c, Some(8000)).contains("b=AS:"));
    }

    #[test]
    fn bare_newlines_are_kept() {
        let lf = SDP.replace("\r\n", "\n");
        let out = cap_video_bitrate(&lf, Some(4000));
        assert!(!out.contains('\r'));
        assert!(out.contains("c=IN IP4 0.0.0.0\nb=AS:4000\nb=TIAS:4000000\n"));
    }

    #[test]
    fn dimensions_content_for_720p() {
        assert_eq!(
            dimensions_content(1280, 720),
            r#"{"horizontal":1280,"vertical":720,"preferredWidth":1280,"preferredHeight":720,"safeAreaLeft":0,"safeAreaTop":0,"safeAreaRight":1280,"safeAreaBottom":720}"#
        );
    }

    #[test]
    fn dimensions_content_for_1080p_is_the_text_sent_before_options_existed() {
        assert_eq!(
            dimensions_content(1920, 1080),
            crate::rtc::protocol::CONFIG_ENTRIES[5].content
        );
    }
}
