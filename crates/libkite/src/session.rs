//! Lifecycle of the one stream an engine can hold: connect, cancel, replace, end.
//!
//! Everything slow (signing in, starting the stream, closing it) runs on worker
//! threads, so the commands that call in here return at once. A generation number
//! names the stream the host currently wants: every connect and disconnect bumps it,
//! and a worker that finds its generation is no longer current closes what it started.
//!
//! `Disconnected` reaches the host once per stream that ended by itself and once per
//! accepted disconnect, unless a connect or `kite_free` was issued before the latter
//! could be sent.
//! A stream replaced by a connect closes silently.

use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::thread::JoinHandle;
use std::time::Duration;

use crate::{Emitter, KiteEndReason, KiteEventKind};

/// How often the controller is read and sent: the 1.x gamepad poll rate.
const INPUT_EVERY: Duration = Duration::from_millis(16);

/// What this module needs from a running stream. A fake stands in for tests.
pub(crate) trait Stream: Send + 'static {
    /// Read the controller and send what is due. Called on the session's input
    /// thread only, every `INPUT_EVERY`.
    fn pump_input(&self);
    /// Close the stream and wait until it is closed on the console.
    fn stop(self);
}

/// One event from a stream, ready to be delivered.
pub(crate) type Deliver = Box<dyn FnOnce(&Emitter) + Send>;

pub(crate) enum Event {
    Deliver(Deliver),
    /// The stream ended by itself; this tells the host why. Nothing follows it.
    Ended(Deliver),
}

/// Blocks for the stream's next event; ends when the stream has ended.
pub(crate) type Events = Box<dyn Iterator<Item = Event> + Send>;

struct Slot<S> {
    generation: u64,
    connecting: bool,
    stream: Option<S>,
    /// A disconnect was accepted and its `Disconnected` has not been sent yet.
    owes_disconnected: bool,
    /// `shutdown` has run: nothing may start any more.
    shut: bool,
    workers: Vec<JoinHandle<()>>,
}

pub(crate) struct Sessions<S: Stream> {
    slot: Arc<Mutex<Slot<S>>>,
    emitter: Arc<Emitter>,
}

fn lock<S>(slot: &Mutex<Slot<S>>) -> MutexGuard<'_, Slot<S>> {
    slot.lock().unwrap_or_else(PoisonError::into_inner)
}

impl<S: Stream> Sessions<S> {
    pub(crate) fn new(emitter: Arc<Emitter>) -> Self {
        Self {
            slot: Arc::new(Mutex::new(Slot {
                generation: 0,
                connecting: false,
                stream: None,
                owes_disconnected: false,
                shut: false,
                workers: Vec::new(),
            })),
            emitter,
        }
    }

    /// Replace whatever is running with a new stream. `start` does the slow work and
    /// runs on a worker thread. Fails if that thread cannot be created, or after
    /// `shutdown`.
    pub(crate) fn connect(
        &self,
        start: impl FnOnce() -> Result<(S, Events), String> + Send + 'static,
    ) -> std::io::Result<()> {
        let mut slot = lock(&self.slot);
        if slot.shut {
            return Err(std::io::Error::other("the engine was freed"));
        }
        slot.generation += 1;
        slot.connecting = true;
        slot.owes_disconnected = false;
        let generation = slot.generation;
        let previous = slot.stream.take();
        let (shared, emitter) = (Arc::clone(&self.slot), Arc::clone(&self.emitter));
        let worker = std::thread::Builder::new()
            .name("libkite-session".into())
            .spawn(move || run(shared, emitter, generation, previous, start));
        match worker {
            Ok(worker) => {
                slot.workers.retain(|w| !w.is_finished());
                slot.workers.push(worker);
                Ok(())
            }
            Err(e) => {
                slot.connecting = false;
                Err(e)
            }
        }
    }

    /// End the stream, or cancel a connect that has not finished. Returns false when
    /// there was neither. Does not wait: `Disconnected` is emitted once it is closed,
    /// unless a connect is issued first.
    pub(crate) fn disconnect(&self) -> bool {
        let mut slot = lock(&self.slot);
        let was_active = slot.connecting || slot.stream.is_some();
        slot.generation += 1;
        slot.connecting = false;
        slot.owes_disconnected |= was_active;
        // With no stream yet, the cancelled connect's own worker closes and reports.
        if let Some(stream) = slot.stream.take() {
            let (shared, emitter) = (Arc::clone(&self.slot), Arc::clone(&self.emitter));
            let worker = std::thread::Builder::new()
                .name("libkite-close".into())
                .spawn(move || finish(&shared, &emitter, Some(stream)));
            // ponytail: if no thread can be had, the stream was dropped with the closure
            // (the engine sees its command channel close and ends by itself) and
            // `Disconnected` is never sent. Report it from `kite_disconnect` if a host
            // ever hits this.
            if let Ok(worker) = worker {
                slot.workers.push(worker);
            }
        }
        was_active
    }

    /// Run `f` on the running stream. `None` when there is none (not connected, or
    /// still connecting). `f` must not block: the slot is locked while it runs.
    pub(crate) fn with_stream<R>(&self, f: impl FnOnce(&S) -> R) -> Option<R> {
        lock(&self.slot).stream.as_ref().map(f)
    }

    /// End everything and wait for it: the stream is closed on the console and no
    /// worker thread is left running when this returns.
    pub(crate) fn shutdown(&self) {
        let (stream, workers) = {
            let mut slot = lock(&self.slot);
            slot.generation += 1;
            slot.connecting = false;
            slot.shut = true;
            (slot.stream.take(), std::mem::take(&mut slot.workers))
        };
        if let Some(stream) = stream {
            stream.stop();
        }
        for worker in workers {
            let _ = worker.join();
        }
    }
}

/// Close what a disconnect or a replacing connect left behind, then send the
/// `Disconnected` a disconnect is still owed.
fn finish<S: Stream>(slot: &Mutex<Slot<S>>, emitter: &Emitter, stream: Option<S>) {
    if let Some(stream) = stream {
        stream.stop();
    }
    let owed = std::mem::take(&mut lock(slot).owes_disconnected);
    if owed {
        emitter.ended(KiteEndReason::HostClosed, "closed by the host");
    }
}

/// Body of the session worker thread.
fn run<S: Stream>(
    slot: Arc<Mutex<Slot<S>>>,
    emitter: Arc<Emitter>,
    generation: u64,
    previous: Option<S>,
    start: impl FnOnce() -> Result<(S, Events), String>,
) {
    let current = |slot: &Mutex<Slot<S>>| lock(slot).generation == generation;
    // Take the stream out of the slot if it is still this worker's.
    let take = |slot: &Mutex<Slot<S>>| {
        let mut guard = lock(slot);
        (guard.generation == generation)
            .then(|| guard.stream.take())
            .flatten()
    };
    if let Some(previous) = previous {
        previous.stop();
    }
    if !current(&slot) {
        return finish(&slot, &emitter, None);
    }
    let (stream, events) = match start() {
        Ok(started) => started,
        Err(message) => {
            let mut guard = lock(&slot);
            if guard.generation != generation {
                drop(guard);
                return finish(&slot, &emitter, None);
            }
            guard.connecting = false;
            drop(guard);
            emitter.text(KiteEventKind::Error, &message);
            return;
        }
    };
    {
        let mut guard = lock(&slot);
        if guard.generation != generation {
            // Cancelled or replaced while starting: never became the host's stream.
            drop(guard);
            return finish(&slot, &emitter, Some(stream));
        }
        guard.stream = Some(stream);
        guard.connecting = false;
        let shared = Arc::clone(&slot);
        let idle = std::thread::Builder::new()
            .name("libkite-input".into())
            .spawn(move || {
                loop {
                    std::thread::sleep(INPUT_EVERY);
                    let guard = lock(&shared);
                    match &guard.stream {
                        Some(stream) if guard.generation == generation => stream.pump_input(),
                        _ => break,
                    }
                }
            });
        if let Ok(idle) = idle {
            guard.workers.push(idle);
        }
    }
    for event in events {
        match event {
            // The check and the delivery are not one step: an event already on its way
            // can still arrive just after a disconnect or a replacing connect.
            Event::Deliver(deliver) if current(&slot) => deliver(&emitter),
            Event::Deliver(_) => {}
            Event::Ended(tell) => {
                // Clear the slot before telling the host, so a disconnect sent in answer
                // finds nothing to end.
                if let Some(ended) = take(&slot) {
                    tell(&emitter);
                    ended.stop();
                }
                return;
            }
        }
    }
    // Ended without saying so. Clear it so the slot does not hold a dead handle.
    if let Some(ended) = take(&slot) {
        ended.stop();
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::KiteEvent;
    use std::ffi::{CStr, c_void};
    use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering};
    use std::sync::mpsc;
    use std::time::Instant;

    #[derive(Default)]
    struct Probe {
        stopped: AtomicBool,
        pumps: AtomicUsize,
    }

    /// Stopping it ends its event stream, as closing a real stream does.
    struct Fake(Arc<Probe>, mpsc::Sender<Option<Event>>);

    impl Stream for Fake {
        fn pump_input(&self) {
            self.0.pumps.fetch_add(1, Ordering::SeqCst);
        }
        fn stop(self) {
            self.0.stopped.store(true, Ordering::SeqCst);
            let _ = self.1.send(None);
        }
    }

    type Log = Mutex<Vec<(KiteEventKind, String)>>;

    unsafe extern "C" fn record(user: *mut c_void, event: *const KiteEvent) {
        // SAFETY: `user` is the leaked log from `sessions`; the event is valid for the call.
        let (log, event) = unsafe { (&*(user as *const Log), &*event) };
        let text = if event.text.is_null() {
            String::new()
        } else {
            // SAFETY: non-null `text` is NUL-terminated and valid during the callback.
            unsafe { CStr::from_ptr(event.text) }
                .to_string_lossy()
                .into_owned()
        };
        log.lock().unwrap().push((event.kind, text));
    }

    /// Sessions whose events are recorded in the returned log.
    fn sessions() -> (Sessions<Fake>, &'static Log) {
        let log: &'static Log = Box::leak(Box::default());
        let emitter = Emitter {
            callback: Some(record),
            user_data: log as *const Log as usize,
            closed: Mutex::new(false),
        };
        (Sessions::new(Arc::new(emitter)), log)
    }

    fn events(log: &Log) -> Vec<(KiteEventKind, String)> {
        log.lock().unwrap().clone()
    }

    fn closed_by_host() -> Vec<(KiteEventKind, String)> {
        vec![(KiteEventKind::Disconnected, "closed by the host".into())]
    }

    /// Fail, not hang, when the thing waited for never happens.
    fn wait(what: &str, done: impl Fn() -> bool) {
        let deadline = Instant::now() + Duration::from_secs(5);
        while !done() {
            assert!(Instant::now() < deadline, "timed out waiting for {what}");
            std::thread::yield_now();
        }
    }

    fn live(probe: &Probe) {
        wait("idle input", || probe.pumps.load(Ordering::SeqCst) > 0);
    }

    /// A stream that starts when `go` is sent, then yields the events sent on the
    /// second sender until it is stopped.
    #[allow(clippy::type_complexity)]
    fn gated(
        probe: &Arc<Probe>,
    ) -> (
        impl FnOnce() -> Result<(Fake, Events), String> + Send + 'static,
        mpsc::Sender<()>,
        mpsc::Sender<Option<Event>>,
    ) {
        let (go, started) = mpsc::channel::<()>();
        let (send, incoming) = mpsc::channel::<Option<Event>>();
        let probe = Arc::clone(probe);
        let end_on_stop = send.clone();
        let start = move || {
            let _ = started.recv();
            let events: Events = Box::new(std::iter::from_fn(move || incoming.recv().ok()?));
            Ok((Fake(probe, end_on_stop), events))
        };
        (start, go, send)
    }

    #[test]
    fn disconnect_cancels_a_connect_that_has_not_finished() {
        let (s, log) = sessions();
        let probe = Arc::new(Probe::default());
        let (start, go, _send) = gated(&probe);
        s.connect(start).unwrap();
        assert!(s.disconnect(), "a connect in flight counts as active");
        // Fails if the worker saw the cancel before starting, and dropped the gate.
        let _ = go.send(());
        s.shutdown();
        assert_eq!(probe.pumps.load(Ordering::SeqCst), 0, "never live");
        assert_eq!(events(log), closed_by_host());
    }

    #[test]
    fn a_cancelled_connect_that_then_fails_still_reports_disconnected() {
        let (s, log) = sessions();
        let (go, started) = mpsc::channel::<()>();
        let (entered, in_start) = mpsc::channel::<()>();
        s.connect(move || {
            let _ = entered.send(());
            let _ = started.recv();
            Err::<(Fake, Events), _>("no".to_string())
        })
        .unwrap();
        // Cancel only once the connect is under way, so it does go on to fail.
        in_start.recv().unwrap();
        assert!(s.disconnect());
        go.send(()).unwrap();
        s.shutdown();
        assert_eq!(events(log), closed_by_host());
    }

    #[test]
    fn replacing_a_connect_that_has_not_finished_is_silent() {
        let (s, log) = sessions();
        let (first, second) = (Arc::new(Probe::default()), Arc::new(Probe::default()));
        let (start1, go1, _send1) = gated(&first);
        let (start2, go2, _send2) = gated(&second);
        s.connect(start1).unwrap();
        s.connect(start2).unwrap();
        // The first worker may see it was replaced before starting, and drop its gate.
        let _ = go1.send(());
        go2.send(()).unwrap();
        live(&second);
        assert!(!second.stopped.load(Ordering::SeqCst));
        assert_eq!(first.pumps.load(Ordering::SeqCst), 0);
        s.shutdown();
        assert!(second.stopped.load(Ordering::SeqCst));
        assert_eq!(events(log), vec![]);
    }

    #[test]
    fn a_second_connect_closes_a_running_stream_silently() {
        let (s, log) = sessions();
        let (first, second) = (Arc::new(Probe::default()), Arc::new(Probe::default()));
        let (start1, go1, _send1) = gated(&first);
        let (start2, go2, _send2) = gated(&second);
        s.connect(start1).unwrap();
        go1.send(()).unwrap();
        live(&first);
        s.connect(start2).unwrap();
        go2.send(()).unwrap();
        live(&second);
        assert!(first.stopped.load(Ordering::SeqCst));
        s.shutdown();
        assert_eq!(events(log), vec![]);
    }

    #[test]
    fn disconnect_closes_a_running_stream_and_reports_it_once() {
        let (s, log) = sessions();
        let probe = Arc::new(Probe::default());
        let (start, go, _send) = gated(&probe);
        s.connect(start).unwrap();
        go.send(()).unwrap();
        live(&probe);
        assert!(s.disconnect());
        assert!(!s.disconnect(), "nothing left to end");
        s.shutdown();
        assert!(probe.stopped.load(Ordering::SeqCst));
        assert_eq!(events(log), closed_by_host());
    }

    #[test]
    fn with_stream_reaches_only_a_running_stream() {
        let (s, _log) = sessions();
        let probe = Arc::new(Probe::default());
        let (start, go, _send) = gated(&probe);
        assert_eq!(s.with_stream(|_| ()), None, "not connected");
        s.connect(start).unwrap();
        assert_eq!(s.with_stream(|_| ()), None, "still connecting");
        go.send(()).unwrap();
        live(&probe);
        assert_eq!(s.with_stream(|_| 7), Some(7));
        s.shutdown();
        assert_eq!(s.with_stream(|_| ()), None, "closed");
    }

    #[test]
    fn a_stream_that_ends_by_itself_leaves_nothing_to_disconnect() {
        let (s, log) = sessions();
        let probe = Arc::new(Probe::default());
        let (start, go, send) = gated(&probe);
        s.connect(start).unwrap();
        go.send(()).unwrap();
        live(&probe);
        let connected: Deliver = Box::new(|e| e.simple(KiteEventKind::Connected));
        let _ = send.send(Some(Event::Deliver(connected)));
        let lost: Deliver = Box::new(|e| e.ended(KiteEndReason::ConnectionFailed, "lost"));
        let _ = send.send(Some(Event::Ended(lost)));
        wait("the stream's Disconnected", || events(log).len() == 2);
        // The host may answer that event with a disconnect: it must find nothing.
        assert!(!s.disconnect());
        s.shutdown();
        assert!(probe.stopped.load(Ordering::SeqCst));
        assert_eq!(
            events(log),
            vec![
                (KiteEventKind::Connected, String::new()),
                (KiteEventKind::Disconnected, "lost".into())
            ]
        );
    }

    #[test]
    fn shutdown_closes_the_stream_and_leaves_no_worker_running() {
        let (s, _log) = sessions();
        let probe = Arc::new(Probe::default());
        let (start, go, _send) = gated(&probe);
        s.connect(start).unwrap();
        go.send(()).unwrap();
        live(&probe);
        s.shutdown();
        assert!(probe.stopped.load(Ordering::SeqCst));
        let after = probe.pumps.load(Ordering::SeqCst);
        std::thread::sleep(INPUT_EVERY * 4);
        assert_eq!(probe.pumps.load(Ordering::SeqCst), after);
        assert!(lock(&s.slot).workers.is_empty());
        let (again, _go, _send) = gated(&probe);
        assert!(s.connect(again).is_err(), "nothing starts after shutdown");
    }

    #[test]
    fn a_failed_start_is_reported_and_leaves_nothing_active() {
        let (s, log) = sessions();
        s.connect(|| Err::<(Fake, Events), _>("no".to_string()))
            .unwrap();
        wait("the error", || !events(log).is_empty());
        assert!(!s.disconnect());
        s.shutdown();
        assert_eq!(events(log), vec![(KiteEventKind::Error, "no".into())]);
    }
}
