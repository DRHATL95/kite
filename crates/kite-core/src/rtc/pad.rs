//! From a controller or the keyboard to the frame that goes on the wire.
//!
//! A [`PadState`] is one controller in the W3C Standard Gamepad layout. A physical
//! pad's state is re-indexed by the user's [`Mapping`]; with no pad, held keys make a
//! virtual one. [`to_frame`] turns either into a [`GamepadFrame`], and
//! [`InputCadence`] decides which ticks send one.
//!
//! Ported from `ui/src/lib/connection/controllerMapping.ts` and `input.ts`. Pure;
//! default build. Reading the device is the caller's job.

use super::input::{
    BTN_A, BTN_B, BTN_DPAD_DOWN, BTN_DPAD_LEFT, BTN_DPAD_RIGHT, BTN_DPAD_UP, BTN_LEFT_SHOULDER,
    BTN_LEFT_THUMB, BTN_MENU, BTN_NEXUS, BTN_RIGHT_SHOULDER, BTN_RIGHT_THUMB, BTN_VIEW, BTN_X,
    BTN_Y, GamepadFrame,
};

/// A stick axis closer to rest than this reads as 0. Per axis, not radial.
pub const STICK_DEADZONE: f64 = 0.1;
/// How far a stick or trigger must travel to press a button it is mapped to.
pub const AXIS_ACTIVE_THRESHOLD: f64 = 0.5;
/// With nothing held, a neutral frame is still sent every this many ticks (about
/// once a second at the 16 ms poll rate).
pub const IDLE_FRAME_EVERY: u32 = 62;

/// Standard Gamepad button indices used by name here.
const LEFT_TRIGGER: usize = 6;
const RIGHT_TRIGGER: usize = 7;

#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct PadButton {
    pub pressed: bool,
    /// 0.0 to 1.0. Only meaningful for the triggers (6 and 7).
    pub value: f64,
}

/// One controller in the Standard Gamepad layout: buttons 0-16, and axes left X,
/// left Y, right X, right Y in -1.0 to 1.0 with **down and right positive**.
#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct PadState {
    pub buttons: [PadButton; 17],
    pub axes: [f64; 4],
}

/// Where an output takes its value from on the physical pad.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Source {
    None,
    /// Standard Gamepad button index, 0-16.
    Button(u8),
    /// Half of an axis (0-3): its positive or its negative direction.
    Axis {
        axis: u8,
        positive: bool,
    },
}

#[derive(Debug, Clone, Copy)]
enum Destination {
    Digital(usize),
    Trigger(usize),
    Stick { axis: usize, positive: bool },
}

/// The 25 things a mapping can feed, by the id the settings file uses.
const OUTPUTS: [(&str, Destination); 25] = [
    ("a", Destination::Digital(0)),
    ("b", Destination::Digital(1)),
    ("x", Destination::Digital(2)),
    ("y", Destination::Digital(3)),
    ("lb", Destination::Digital(4)),
    ("rb", Destination::Digital(5)),
    ("lt", Destination::Trigger(LEFT_TRIGGER)),
    ("rt", Destination::Trigger(RIGHT_TRIGGER)),
    ("dpadUp", Destination::Digital(12)),
    ("dpadDown", Destination::Digital(13)),
    ("dpadLeft", Destination::Digital(14)),
    ("dpadRight", Destination::Digital(15)),
    ("lsUp", stick(1, false)),
    ("lsDown", stick(1, true)),
    ("lsLeft", stick(0, false)),
    ("lsRight", stick(0, true)),
    ("ls", Destination::Digital(10)),
    ("rsUp", stick(3, false)),
    ("rsDown", stick(3, true)),
    ("rsLeft", stick(2, false)),
    ("rsRight", stick(2, true)),
    ("rs", Destination::Digital(11)),
    ("view", Destination::Digital(8)),
    ("menu", Destination::Digital(9)),
    ("guide", Destination::Digital(16)),
];

const fn stick(axis: usize, positive: bool) -> Destination {
    Destination::Stick { axis, positive }
}

/// Unmapped, an output reads the control it is named after.
fn default_source(destination: Destination) -> Source {
    match destination {
        Destination::Digital(i) | Destination::Trigger(i) => Source::Button(i as u8),
        Destination::Stick { axis, positive } => Source::Axis {
            axis: axis as u8,
            positive,
        },
    }
}

/// The user's controller remap: an override per output, the rest left as they are.
#[derive(Debug, Clone, Default, PartialEq)]
pub struct Mapping([Option<Source>; 25]);

impl Mapping {
    /// Read the 1.x settings format: an object of output id to source, such as
    /// `{"a":{"kind":"button","index":1},"lsUp":{"kind":"axis","axis":1,"sign":-1},
    /// "rb":{"kind":"none"}}`. Ids this build does not know and entries that are not
    /// a valid source are skipped, so a file from a newer build still loads.
    pub fn from_json(json: &str) -> Result<Self, String> {
        let value: serde_json::Value =
            serde_json::from_str(json).map_err(|e| format!("controller mapping: {e}"))?;
        let entries = value
            .as_object()
            .ok_or("controller mapping: not a JSON object")?;
        let mut mapping = Self::default();
        for (slot, (id, _)) in mapping.0.iter_mut().zip(OUTPUTS) {
            *slot = entries.get(id).and_then(parse_source);
        }
        Ok(mapping)
    }
}

fn parse_source(raw: &serde_json::Value) -> Option<Source> {
    match raw.get("kind")?.as_str()? {
        "none" => Some(Source::None),
        "button" => {
            let index = raw.get("index")?.as_u64()?;
            (index <= 16).then_some(Source::Button(index as u8))
        }
        "axis" => {
            let axis = raw.get("axis")?.as_u64()?;
            let positive = match raw.get("sign")?.as_i64()? {
                1 => true,
                -1 => false,
                _ => return None,
            };
            (axis <= 3).then_some(Source::Axis {
                axis: axis as u8,
                positive,
            })
        }
        _ => None,
    }
}

/// How far a source is pushed, 0.0 to 1.0. Buttons other than the triggers go by
/// `pressed`, because some drivers report a pressed button with value 0. A resting
/// stick inside the deadzone counts as 0.
fn source_magnitude(state: &PadState, source: Source) -> f64 {
    match source {
        Source::None => 0.0,
        Source::Button(index) => {
            let Some(button) = state.buttons.get(usize::from(index)) else {
                return 0.0;
            };
            if matches!(usize::from(index), LEFT_TRIGGER | RIGHT_TRIGGER) {
                button.value.clamp(0.0, 1.0)
            } else if button.pressed {
                1.0
            } else {
                0.0
            }
        }
        Source::Axis { axis, positive } => {
            let value = state.axes.get(usize::from(axis)).copied().unwrap_or(0.0);
            let magnitude = (if positive { value } else { -value }).max(0.0);
            if magnitude < STICK_DEADZONE {
                0.0
            } else {
                magnitude
            }
        }
    }
}

/// Re-index a physical pad into the pad the console should see.
pub fn apply_remap(state: &PadState, mapping: &Mapping) -> PadState {
    let mut out = PadState::default();
    let mut plus = [0.0_f64; 4];
    let mut minus = [0.0_f64; 4];
    for ((_, destination), custom) in OUTPUTS.iter().zip(mapping.0) {
        let magnitude = source_magnitude(state, custom.unwrap_or(default_source(*destination)));
        match *destination {
            Destination::Digital(i) => {
                let on = magnitude >= AXIS_ACTIVE_THRESHOLD;
                out.buttons[i] = PadButton {
                    pressed: on,
                    value: if on { 1.0 } else { 0.0 },
                };
            }
            Destination::Trigger(i) => {
                out.buttons[i] = PadButton {
                    pressed: magnitude > 0.0,
                    value: magnitude,
                };
            }
            Destination::Stick { axis, positive } => {
                if positive {
                    plus[axis] = magnitude;
                } else {
                    minus[axis] = magnitude;
                }
            }
        }
    }
    for (axis, value) in out.axes.iter_mut().enumerate() {
        *value = (plus[axis] - minus[axis]).clamp(-1.0, 1.0);
    }
    out
}

#[derive(Debug, Clone, Copy)]
enum KeyBinding {
    Button(usize),
    Axis(usize, f64),
}

/// The fixed keyboard layout, by W3C `KeyboardEvent.code`. Guide has no key: the
/// obvious one (backquote) toggles the diagnostics HUD.
fn key_binding(code: &str) -> Option<KeyBinding> {
    use KeyBinding::{Axis, Button};
    Some(match code {
        "KeyW" => Axis(1, -1.0),
        "KeyS" => Axis(1, 1.0),
        "KeyA" => Axis(0, -1.0),
        "KeyD" => Axis(0, 1.0),
        "KeyI" => Axis(3, -1.0),
        "KeyK" => Axis(3, 1.0),
        "KeyJ" => Axis(2, -1.0),
        "KeyL" => Axis(2, 1.0),
        "Space" => Button(0),
        "ControlLeft" | "ControlRight" => Button(1),
        "KeyE" => Button(2),
        "KeyQ" => Button(3),
        "KeyZ" => Button(4),
        "KeyC" => Button(5),
        "Digit1" => Button(LEFT_TRIGGER),
        "Digit3" => Button(RIGHT_TRIGGER),
        "Backspace" => Button(8),
        "Enter" => Button(9),
        "KeyR" => Button(10),
        "KeyT" => Button(11),
        "ArrowUp" => Button(12),
        "ArrowDown" => Button(13),
        "ArrowLeft" => Button(14),
        "ArrowRight" => Button(15),
        _ => return None,
    })
}

/// Whether this key drives the controller, so the host knows to keep it from
/// anything else.
pub fn is_mapped_key(code: &str) -> bool {
    key_binding(code).is_some()
}

/// The virtual pad made by the keys held down. Opposite directions cancel.
pub fn keyboard_state<'a>(held: impl IntoIterator<Item = &'a str>) -> PadState {
    let mut state = PadState::default();
    for code in held {
        match key_binding(code) {
            Some(KeyBinding::Button(i)) => {
                state.buttons[i] = PadButton {
                    pressed: true,
                    value: 1.0,
                };
            }
            Some(KeyBinding::Axis(axis, value)) => state.axes[axis] += value,
            None => {}
        }
    }
    for value in &mut state.axes {
        *value = value.clamp(-1.0, 1.0);
    }
    state
}

/// The wire values for a pad: button bits, deadzoned sticks, analog triggers. Y is
/// not negated here; the packet encoder does that.
pub fn to_frame(state: &PadState) -> GamepadFrame {
    const BITS: [(usize, u16); 15] = [
        (0, BTN_A),
        (1, BTN_B),
        (2, BTN_X),
        (3, BTN_Y),
        (4, BTN_LEFT_SHOULDER),
        (5, BTN_RIGHT_SHOULDER),
        (8, BTN_VIEW),
        (9, BTN_MENU),
        (10, BTN_LEFT_THUMB),
        (11, BTN_RIGHT_THUMB),
        (12, BTN_DPAD_UP),
        (13, BTN_DPAD_DOWN),
        (14, BTN_DPAD_LEFT),
        (15, BTN_DPAD_RIGHT),
        (16, BTN_NEXUS),
    ];
    let stick = |value: f64| {
        let value = if value.abs() < STICK_DEADZONE {
            0.0
        } else {
            value
        };
        (value * 32767.0).round().clamp(-32767.0, 32767.0) as i16
    };
    let trigger = |index: usize| {
        (state.buttons[index].value.max(0.0) * 65535.0)
            .round()
            .min(65535.0) as u16
    };
    GamepadFrame {
        buttons: BITS
            .iter()
            .filter(|(index, _)| state.buttons[*index].pressed)
            .fold(0, |bits, (_, bit)| bits | bit),
        left_thumb_x: stick(state.axes[0]),
        left_thumb_y: stick(state.axes[1]),
        right_thumb_x: stick(state.axes[2]),
        right_thumb_y: stick(state.axes[3]),
        left_trigger: trigger(LEFT_TRIGGER),
        right_trigger: trigger(RIGHT_TRIGGER),
    }
}

/// Which poll ticks send a frame. With a pad connected or a key held, every tick.
/// With neither, one neutral frame at once (so nothing stays held on the console)
/// and then one every [`IDLE_FRAME_EVERY`] ticks.
#[derive(Debug, Default)]
pub struct InputCadence {
    was_active: bool,
    idle_ticks: u32,
}

impl InputCadence {
    /// `state` is the pad to send this tick, or `None` when there is no input device
    /// in use. Returns what to send, if anything.
    pub fn next(&mut self, state: Option<PadState>) -> Option<PadState> {
        if state.is_some() {
            self.was_active = true;
            self.idle_ticks = 0;
            return state;
        }
        self.idle_ticks += 1;
        if std::mem::take(&mut self.was_active) || self.idle_ticks >= IDLE_FRAME_EVERY {
            self.idle_ticks = 0;
            return Some(PadState::default());
        }
        None
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::rtc::input::encode_gamepad;

    fn pressed(indices: &[usize]) -> PadState {
        let mut state = PadState::default();
        for &i in indices {
            state.buttons[i] = PadButton {
                pressed: true,
                value: 1.0,
            };
        }
        state
    }

    fn mapping(json: &str) -> Mapping {
        Mapping::from_json(json).unwrap()
    }

    #[test]
    fn there_are_25_outputs_and_each_defaults_to_its_own_control() {
        let (mut digital, mut trigger, mut sticks) = (0, 0, 0);
        for (_, destination) in OUTPUTS {
            match destination {
                Destination::Digital(_) => digital += 1,
                Destination::Trigger(_) => trigger += 1,
                Destination::Stick { .. } => sticks += 1,
            }
        }
        assert_eq!((digital, trigger, sticks), (15, 2, 8));
    }

    #[test]
    fn an_empty_mapping_sends_exactly_what_the_pad_reports() {
        let mut busy = pressed(&[0, 3, 5, 9, 12, 16]);
        busy.buttons[LEFT_TRIGGER] = PadButton {
            pressed: true,
            value: 0.4,
        };
        busy.axes = [0.25, -0.8, 1.0, -1.0];
        for state in [PadState::default(), pressed(&[1]), busy] {
            let direct = encode_gamepad(&to_frame(&state), 7, 123.0);
            let remapped = encode_gamepad(
                &to_frame(&apply_remap(&state, &Mapping::default())),
                7,
                123.0,
            );
            assert_eq!(direct, remapped);
        }
    }

    #[test]
    fn a_digital_button_goes_by_pressed_and_a_trigger_by_its_value() {
        let mut state = PadState::default();
        state.buttons[0] = PadButton {
            pressed: true,
            value: 0.0,
        };
        state.buttons[RIGHT_TRIGGER] = PadButton {
            pressed: false,
            value: 0.3,
        };
        assert_eq!(source_magnitude(&state, Source::Button(0)), 1.0);
        assert_eq!(source_magnitude(&state, Source::Button(7)), 0.3);
        assert_eq!(source_magnitude(&state, Source::None), 0.0);
        assert_eq!(source_magnitude(&state, Source::Button(40)), 0.0);
    }

    #[test]
    fn swapping_a_and_b() {
        let swap = mapping(r#"{"a":{"kind":"button","index":1},"b":{"kind":"button","index":0}}"#);
        let out = apply_remap(&pressed(&[0]), &swap);
        assert!(out.buttons[1].pressed);
        assert!(!out.buttons[0].pressed);
        assert_eq!(to_frame(&out).buttons, BTN_B);
    }

    #[test]
    fn a_button_mapped_to_a_trigger_pulls_it_fully() {
        let map = mapping(r#"{"rt":{"kind":"button","index":5}}"#);
        assert_eq!(
            to_frame(&apply_remap(&pressed(&[5]), &map)).right_trigger,
            65535
        );
    }

    #[test]
    fn a_stick_mapped_to_a_button_presses_it_at_half_travel() {
        let map = mapping(r#"{"a":{"kind":"axis","axis":0,"sign":1}}"#);
        let mut state = PadState::default();
        state.axes[0] = 0.49;
        assert!(!apply_remap(&state, &map).buttons[0].pressed);
        state.axes[0] = 0.5;
        assert!(apply_remap(&state, &map).buttons[0].pressed);
        state.axes[0] = -1.0;
        assert!(!apply_remap(&state, &map).buttons[0].pressed);
    }

    #[test]
    fn opposite_halves_of_a_stick_combine() {
        // Left-stick left from LB, right from RB: both held cancel out.
        let map = mapping(
            r#"{"lsLeft":{"kind":"button","index":4},"lsRight":{"kind":"button","index":5}}"#,
        );
        assert_eq!(apply_remap(&pressed(&[4]), &map).axes[0], -1.0);
        assert_eq!(apply_remap(&pressed(&[5]), &map).axes[0], 1.0);
        assert_eq!(apply_remap(&pressed(&[4, 5]), &map).axes[0], 0.0);
    }

    #[test]
    fn a_resting_stick_mapped_to_a_trigger_does_not_pull_it() {
        let map = mapping(r#"{"lt":{"kind":"axis","axis":1,"sign":1}}"#);
        let mut state = PadState::default();
        state.axes[1] = 0.09;
        assert_eq!(apply_remap(&state, &map).buttons[LEFT_TRIGGER].value, 0.0);
        state.axes[1] = 0.6;
        assert_eq!(apply_remap(&state, &map).buttons[LEFT_TRIGGER].value, 0.6);
    }

    #[test]
    fn an_output_mapped_to_none_never_fires() {
        let map = mapping(r#"{"a":{"kind":"none"}}"#);
        assert!(!apply_remap(&pressed(&[0]), &map).buttons[0].pressed);
    }

    #[test]
    fn unknown_ids_and_malformed_entries_are_skipped() {
        let map = mapping(
            r#"{"futureOutput":{"kind":"button","index":2},
                "a":{"kind":"button","index":99},
                "b":{"kind":"axis","axis":0,"sign":0},
                "x":"nonsense",
                "y":{"kind":"button","index":0}}"#,
        );
        let out = apply_remap(&pressed(&[0, 1]), &map);
        assert!(out.buttons[0].pressed, "a kept its default");
        assert!(out.buttons[1].pressed, "b kept its default");
        assert!(out.buttons[3].pressed, "y now follows button 0");
    }

    #[test]
    fn a_mapping_that_is_not_a_json_object_is_an_error() {
        assert!(Mapping::from_json("not json").is_err());
        assert!(Mapping::from_json("[1,2]").is_err());
        assert_eq!(Mapping::from_json("{}"), Ok(Mapping::default()));
    }

    #[test]
    fn keys_make_a_pad_and_opposite_directions_cancel() {
        let state = keyboard_state(["KeyW", "KeyD", "Space", "Digit3", "F5"]);
        assert_eq!(state.axes, [1.0, -1.0, 0.0, 0.0]);
        assert!(state.buttons[0].pressed);
        assert_eq!(to_frame(&state).right_trigger, 65535);
        assert_eq!(keyboard_state(["KeyA", "KeyD"]).axes[0], 0.0);
        assert_eq!(
            to_frame(&keyboard_state(["ControlLeft", "ControlRight"])).buttons,
            BTN_B
        );
        assert!(is_mapped_key("ArrowUp"));
        assert!(!is_mapped_key("Backquote"));
    }

    #[test]
    fn frame_values_match_the_wire_scaling() {
        let mut state = pressed(&[0, 9, 16]);
        state.axes = [0.09, -0.1, 1.0, -2.0];
        state.buttons[LEFT_TRIGGER].value = 0.5;
        state.buttons[RIGHT_TRIGGER].value = 7.0;
        let frame = to_frame(&state);
        assert_eq!(frame.buttons, BTN_A | BTN_MENU | BTN_NEXUS);
        assert_eq!(frame.left_thumb_x, 0, "inside the deadzone");
        assert_eq!(
            frame.left_thumb_y, -3277,
            "at the deadzone edge, not negated here"
        );
        assert_eq!(frame.right_thumb_x, 32767);
        assert_eq!(frame.right_thumb_y, -32767);
        assert_eq!(frame.left_trigger, 32768);
        assert_eq!(frame.right_trigger, 65535);
    }

    #[test]
    fn cadence_sends_every_tick_while_active_then_releases_at_once() {
        let mut cadence = InputCadence::default();
        let held = pressed(&[0]);
        assert_eq!(cadence.next(Some(held)), Some(held));
        assert_eq!(cadence.next(Some(held)), Some(held));
        assert_eq!(cadence.next(None), Some(PadState::default()), "release");
        assert_eq!(cadence.next(None), None);
    }

    #[test]
    fn cadence_sends_a_neutral_frame_about_once_a_second_when_idle() {
        let mut cadence = InputCadence::default();
        let sent: Vec<bool> = (0..IDLE_FRAME_EVERY * 2)
            .map(|_| cadence.next(None).is_some())
            .collect();
        let ticks: Vec<usize> = sent
            .iter()
            .enumerate()
            .filter_map(|(i, s)| s.then_some(i + 1))
            .collect();
        assert_eq!(ticks, [62, 124]);
    }
}
