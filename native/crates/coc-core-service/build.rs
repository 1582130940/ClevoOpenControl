// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

include!("../../build_support/win_rsrc.rs");

fn main() {
    let manifest_dir = PathBuf::from(std::env::var("CARGO_MANIFEST_DIR").unwrap());
    let props_path = manifest_dir.join("../../../Directory.Build.props");
    println!("cargo:rerun-if-changed={}", props_path.display());
    println!("cargo:rerun-if-changed=../../build_support/win_rsrc.rs");

    let version_str = read_props_version(&props_path).unwrap_or_else(|| "0.0.0.0".to_string());
    let parts = parse_version_parts(&version_str);
    let copyright = format!("Copyright (c) {} 1582130940", current_utc_year());

    let vs_data = build_vs_version_info(
        parts,
        &[
            ("CompanyName", "1582130940"),
            ("FileDescription", "Clevo Open Control Core Service"),
            ("FileVersion", &version_str),
            ("InternalName", "coc-core-service.exe"),
            ("LegalCopyright", &copyright),
            ("OriginalFilename", "coc-core-service.exe"),
            ("ProductName", "Clevo Open Control"),
            ("ProductVersion", &version_str),
        ],
    );

    let out_dir = PathBuf::from(std::env::var("OUT_DIR").unwrap());
    let asm = render_rsrc_asm(&[], None, &vs_data, None);
    let obj_path = assemble_rsrc(&out_dir, "version_info", &asm);
    println!("cargo:rustc-link-arg={}", obj_path.display());
}
