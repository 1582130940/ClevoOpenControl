// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Portable domain logic for Clevo Open Control.

pub mod battery_rules;

pub mod cleanup_rules;

pub mod display_rules;

pub mod fan_curve;

pub mod gpu_rules;

pub mod hardware_rules;

pub mod fan_rules;

pub mod fan_telemetry;

pub mod lighting_rules;

pub mod nvidia_rules;

pub mod power_rules;

pub mod fan_table;

pub mod legacy_fan;

pub mod trend_codec;

pub mod update_rules;

pub mod runtime_policy;
