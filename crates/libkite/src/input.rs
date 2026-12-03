//! What drives the console's controller: a physical pad read here, or the keys the
//! host reports. The pure parts (remap, keyboard layout, wire scaling, send cadence)
//! are in `kite_core::rtc::pad`.

use std::collections::HashSet;
use std::sync::{Mutex, PoisonError};

use kite_core::rtc::pad::{Mapping, is_mapped_key};

/// Input settings and key state, set by host commands and read by the input thread.
#[derive(Default)]
pub(crate) struct Shared {
    mapping: Mutex<Mapping>,
    keys: Mutex<HashSet<String>>,
}

impl Shared {
    pub(crate) fn set_mapping(&self, mapping: Mapping) {
        *self.mapping.lock().unwrap_or_else(PoisonError::into_inner) = mapping;
    }

    /// Record a key going down or up. False, and nothing recorded, if the key does
    /// not drive the controller.
    pub(crate) fn key(&self, code: &str, down: bool) -> bool {
        if !is_mapped_key(code) {
            return false;
        }
        let mut keys = self.keys.lock().unwrap_or_else(PoisonError::into_inner);
        if down {
            keys.insert(code.to_owned());
        } else {
            keys.remove(code);
        }
        true
    }

    pub(crate) fn release_keys(&self) {
        self.keys
            .lock()
            .unwrap_or_else(PoisonError::into_inner)
            .clear();
    }

    /// The pad to send this tick: the physical one through the user's mapping, or
    /// with none connected the keyboard's, if a key is held. The mapping does not
    /// apply to the keyboard.
    #[cfg(any(test, feature = "native-webrtc"))]
    pub(crate) fn state(
        &self,
        physical: Option<kite_core::rtc::pad::PadState>,
    ) -> Option<kite_core::rtc::pad::PadState> {
        use kite_core::rtc::pad::{apply_remap, keyboard_state};
        if let Some(physical) = physical {
            let mapping = self.mapping.lock().unwrap_or_else(PoisonError::into_inner);
            return Some(apply_remap(&physical, &mapping));
        }
        let keys = self.keys.lock().unwrap_or_else(PoisonError::into_inner);
        (!keys.is_empty()).then(|| keyboard_state(keys.iter().map(String::as_str)))
    }
}

/// Decides what to send each tick. One per stream, on its input thread.
#[cfg(feature = "native-webrtc")]
#[derive(Default)]
pub(crate) struct Pump {
    cadence: kite_core::rtc::pad::InputCadence,
}

#[cfg(feature = "native-webrtc")]
impl Pump {
    pub(crate) fn next(&mut self, shared: &Shared) -> Option<kite_core::rtc::input::GamepadFrame> {
        self.cadence
            .next(shared.state(pads::latest()))
            .map(|state| kite_core::rtc::pad::to_frame(&state))
    }
}

/// The process's one controller reader. gilrs starts threads of its own that never
/// stop and its handle may not change thread, so there is one reader for the life of
/// the process, started by the first stream, however many streams follow.
#[cfg(feature = "native-webrtc")]
mod pads {
    use std::sync::{Mutex, Once, PoisonError};
    use std::time::Duration;

    use gilrs::ev::filter::axis_dpad_to_button;
    use gilrs::{Axis, Button, Gilrs, GilrsBuilder};
    use kite_core::rtc::pad::{PadButton, PadState};

    static LATEST: Mutex<Option<PadState>> = Mutex::new(None);
    static START: Once = Once::new();

    /// With no stream running the reader only wakes this often.
    const IDLE_WAIT: Duration = Duration::from_millis(250);

    /// The first connected controller as of its last event, or `None` with no
    /// controller (or no controller subsystem: the keyboard still works).
    pub(super) fn latest() -> Option<PadState> {
        START.call_once(|| {
            // If no thread can be had, there are no controllers.
            let _ = std::thread::Builder::new()
                .name("libkite-pads".into())
                .spawn(read);
        });
        *LATEST.lock().unwrap_or_else(PoisonError::into_inner)
    }

    fn read() {
        // No default filters: they add a radial deadzone of about a quarter of the
        // travel and rescale sticks and triggers, where 1.x sends what the pad
        // reports and applies its own 0.1 deadzone. No force feedback: unused, and
        // it costs a thread.
        let Ok(mut pads) = GilrsBuilder::new()
            .with_default_filters(false)
            .set_update_state(false)
            .with_force_feedback(false)
            .build()
        else {
            return;
        };
        loop {
            // gilrs only updates its picture of a pad as events are applied to it.
            let mut next = pads.next_event_blocking(Some(IDLE_WAIT));
            // Some pads report the D-pad as an axis; this turns it into buttons.
            while let Some(event) = axis_dpad_to_button(next, &mut pads) {
                pads.update(&event);
                next = pads.next_event();
            }
            *LATEST.lock().unwrap_or_else(PoisonError::into_inner) = first_pad(&pads);
        }
    }

    /// The first connected controller, in the Standard Gamepad layout.
    // ponytail: one controller, as in 1.x. The wire format has a pad index if more
    // are wanted.
    fn first_pad(pads: &Gilrs) -> Option<PadState> {
        // ponytail: `Mode` (Guide) never fires on Windows: XInput's public call does
        // not report it. 1.x got it from Chromium, which uses the undocumented
        // XInputGetStateEx. Until that is done here, the host needs its own way to
        // send Guide.
        const BUTTONS: [Button; 17] = [
            Button::South,
            Button::East,
            Button::West,
            Button::North,
            Button::LeftTrigger,
            Button::RightTrigger,
            Button::LeftTrigger2,
            Button::RightTrigger2,
            Button::Select,
            Button::Start,
            Button::LeftThumb,
            Button::RightThumb,
            Button::DPadUp,
            Button::DPadDown,
            Button::DPadLeft,
            Button::DPadRight,
            Button::Mode,
        ];
        let (_, pad) = pads.gamepads().next()?;
        let mut state = PadState::default();
        for (slot, button) in state.buttons.iter_mut().zip(BUTTONS) {
            let value = pad.button_data(button).map_or(0.0, |data| data.value());
            *slot = PadButton {
                pressed: pad.is_pressed(button),
                value: f64::from(value),
            };
        }
        // gilrs has up as positive; the Standard Gamepad layout has down.
        state.axes = [
            f64::from(pad.value(Axis::LeftStickX)),
            -f64::from(pad.value(Axis::LeftStickY)),
            f64::from(pad.value(Axis::RightStickX)),
            -f64::from(pad.value(Axis::RightStickY)),
        ];
        Some(state)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use kite_core::rtc::pad::PadState;

    #[test]
    fn only_keys_that_drive_the_controller_are_recorded() {
        let shared = Shared::default();
        assert!(!shared.key("F5", true));
        assert_eq!(shared.state(None), None);
        assert!(shared.key("Space", true));
        assert!(shared.state(None).unwrap().buttons[0].pressed);
        assert!(shared.key("Space", false));
        assert_eq!(shared.state(None), None);
    }

    #[test]
    fn releasing_all_keys_leaves_nothing_held() {
        let shared = Shared::default();
        shared.key("KeyW", true);
        shared.key("Enter", true);
        shared.release_keys();
        assert_eq!(shared.state(None), None);
    }

    #[test]
    fn a_connected_pad_wins_over_the_keyboard_and_goes_through_the_mapping() {
        let shared = Shared::default();
        shared.key("Space", true);
        let mut pad = PadState::default();
        pad.buttons[1].pressed = true;
        let sent = shared.state(Some(pad)).unwrap();
        assert!(sent.buttons[1].pressed);
        assert!(!sent.buttons[0].pressed, "the held key is ignored");

        shared.set_mapping(Mapping::from_json(r#"{"a":{"kind":"button","index":1}}"#).unwrap());
        assert!(shared.state(Some(pad)).unwrap().buttons[0].pressed);
    }
}
