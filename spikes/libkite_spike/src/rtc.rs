//! Pulls the real media seam (`DecodedFrame`, `SharedFrame`) out of the app crate by
//! path, so the spike paces frames with the shipping playout queue without compiling
//! Tauri. Spike 1b replaces this with a dependency on the engine itself.
pub type Result<T> = std::result::Result<T, String>;

#[path = "../../../src/rtc/media/mod.rs"]
pub mod media;
