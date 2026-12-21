// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

fn main() {
    println!("cargo:rerun-if-changed=build.rs");
    // MinGW otherwise stamps both the PE header and the export table at link time.
    if std::env::var("TARGET").as_deref() == Ok("x86_64-pc-windows-gnu") {
        println!("cargo:rustc-link-arg-cdylib=-Wl,--no-insert-timestamp");
    }
}
