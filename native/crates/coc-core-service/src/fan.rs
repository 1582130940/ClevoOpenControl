// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Fan telemetry sampling owned by the COC Core Service.
//!
//! The service reads DCHU package 12, validates the scratch mirror and decodes the
//! existing Rust fan-status layout. A short cache deduplicates concurrent readers while
//! callers that need a verification sample pass `fresh`.

use std::sync::Mutex;
use std::time::{Duration, Instant};

use coc_core::fan_telemetry::{decode_fan_status, FanStatusData};

use crate::dchu::Dchu;

const CACHE_LIFETIME: Duration = Duration::from_millis(350);

struct CachedSample {
    at: Instant,
    data: FanStatusData,
}

pub struct FanSampler {
    cached: Mutex<Option<CachedSample>>,
}

impl FanSampler {
    pub fn new() -> Self {
        Self { cached: Mutex::new(None) }
    }

    /// Returns the latest decoded EC fan telemetry sample. `fresh` bypasses the
    /// deduplication cache used by routine telemetry/fan-scheduler ticks.
    pub fn sample(&self, dchu: &Dchu, fresh: bool) -> Option<FanStatusData> {
        let mut cached = self.cached.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        if !fresh {
            if let Some(sample) = cached.as_ref() {
                if sample.at.elapsed() < CACHE_LIFETIME {
                    return Some(sample.data);
                }
            }
        }
        let (status, scratch) = dchu.get_buffer(12).ok()?;
        // Match DchuProtocol.TryGetBuffer: the DLL echoes the command and the scratch
        // container must mirror byte 0 at offset 256 or the output is incomplete.
        if status != 12 || scratch.len() < 257 || scratch[0] != scratch[256] {
            return None;
        }
        let data = decode_fan_status(&scratch)?;
        *cached = Some(CachedSample { at: Instant::now(), data });
        Some(data)
    }

    pub fn clear(&self) {
        *self.cached.lock().unwrap_or_else(|poisoned| poisoned.into_inner()) = None;
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn cache_lifetime_is_short() {
        assert!(CACHE_LIFETIME <= Duration::from_millis(400));
    }
}
