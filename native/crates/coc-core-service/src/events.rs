// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Fan-out hub for core service events (hotkeys, system power/display/preference changes)
//! delivered over the authenticated event-stream pipe connection.

use std::collections::HashMap;
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::mpsc::{self, Receiver, SyncSender, TrySendError};
use std::sync::Mutex;

/// Bounded per-subscriber queue. A stalled event reader must not grow core memory
/// without limit; hotkey/system events are low-frequency, so a full queue means
/// the reader is no longer draining and new events are dropped instead of blocking
/// control or motion threads.
const SUBSCRIBER_QUEUE_CAPACITY: usize = 256;

pub struct EventHub {
    subscribers: Mutex<HashMap<u64, SyncSender<String>>>,
    next_id: AtomicU64,
}

impl EventHub {
    pub fn new() -> Self {
        Self {
            subscribers: Mutex::new(HashMap::new()),
            next_id: AtomicU64::new(1),
        }
    }

    pub fn subscribe(&self) -> (u64, Receiver<String>) {
        let (sender, receiver) = mpsc::sync_channel(SUBSCRIBER_QUEUE_CAPACITY);
        let id = self.next_id.fetch_add(1, Ordering::Relaxed);
        let mut subscribers = self.subscribers.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        subscribers.insert(id, sender);
        (id, receiver)
    }

    pub fn unsubscribe(&self, id: u64) {
        let mut subscribers = self.subscribers.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        subscribers.remove(&id);
    }

    pub fn publish(&self, line: impl AsRef<str>) {
        let text = line.as_ref();
        if text.is_empty() {
            return;
        }
        let mut line = text.to_string();
        line.retain(|ch| ch != '\r' && ch != '\n');
        line.push('\n');
        let mut subscribers = self.subscribers.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        subscribers.retain(|_, sender| match sender.try_send(line.clone()) {
            Ok(()) | Err(TrySendError::Full(_)) => true,
            Err(TrySendError::Disconnected(_)) => false,
        });
    }

    #[cfg(test)]
    pub fn subscriber_count(&self) -> usize {
        self.subscribers.lock().unwrap_or_else(|poisoned| poisoned.into_inner()).len()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn delivers_lines_to_all_subscribers_and_drops_closed() {
        let hub = EventHub::new();
        let (a, rx_a) = hub.subscribe();
        let (_, rx_b) = hub.subscribe();
        hub.publish("event\thotkey\t89\t0\t89");
        assert_eq!(rx_a.try_recv().unwrap(), "event\thotkey\t89\t0\t89\n");
        assert_eq!(rx_b.try_recv().unwrap(), "event\thotkey\t89\t0\t89\n");
        drop(rx_b);
        hub.publish("event\tsystem\tpower\t0\n");
        assert_eq!(rx_a.try_recv().unwrap(), "event\tsystem\tpower\t0\n");
        assert_eq!(hub.subscriber_count(), 1);
        hub.unsubscribe(a);
        assert_eq!(hub.subscriber_count(), 0);
    }

    #[test]
    fn full_subscriber_queue_drops_new_events_without_blocking() {
        let hub = EventHub::new();
        let (id, rx) = hub.subscribe();
        for index in 0..(SUBSCRIBER_QUEUE_CAPACITY + 32) {
            hub.publish(format!("event\tsystem\tpower\t{}", index));
        }
        assert_eq!(hub.subscriber_count(), 1);
        let mut received = 0usize;
        while rx.try_recv().is_ok() {
            received += 1;
        }
        assert_eq!(received, SUBSCRIBER_QUEUE_CAPACITY);
        hub.publish("event\thotkey\t89\t0\t89");
        assert_eq!(rx.try_recv().unwrap(), "event\thotkey\t89\t0\t89\n");
        hub.unsubscribe(id);
        assert_eq!(hub.subscriber_count(), 0);
    }
}
