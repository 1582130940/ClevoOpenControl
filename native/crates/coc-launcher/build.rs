// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

include!("../../build_support/win_rsrc.rs");

fn main() {
    let manifest_dir = PathBuf::from(std::env::var("CARGO_MANIFEST_DIR").unwrap());
    let props_path = manifest_dir.join("../../../Directory.Build.props");
    let ico_path = manifest_dir.join("../../../ClevoOpenControl/Assets/app.ico");
    let app_manifest_path = manifest_dir.join("../../../ClevoOpenControl/app.manifest");
    println!("cargo:rerun-if-changed={}", props_path.display());
    println!("cargo:rerun-if-changed={}", ico_path.display());
    println!("cargo:rerun-if-changed={}", app_manifest_path.display());
    println!("cargo:rerun-if-changed=../../build_support/win_rsrc.rs");

    let version_str = read_props_version(&props_path).unwrap_or_else(|| "0.0.0.0".to_string());
    let parts = parse_version_parts(&version_str);
    let copyright = format!("Copyright (c) {} 1582130940", current_utc_year());

    let vs_data = build_vs_version_info(
        parts,
        &[
            ("CompanyName", "1582130940"),
            ("FileDescription", "Clevo Open Control"),
            ("FileVersion", &version_str),
            ("InternalName", "ClevoOpenControl.exe"),
            ("LegalCopyright", &copyright),
            ("OriginalFilename", "ClevoOpenControl.exe"),
            ("ProductName", "Clevo Open Control"),
            ("ProductVersion", &version_str),
        ],
    );

    let ico_bytes = fs::read(&ico_path).expect("read app.ico");
    let (group_icon, icon_images) = parse_ico(&ico_bytes);
    let manifest_bytes = fs::read(&app_manifest_path).expect("read app.manifest");

    let out_dir = PathBuf::from(std::env::var("OUT_DIR").unwrap());
    let asm = render_rsrc_asm(&icon_images, Some(&group_icon), &vs_data, Some(&manifest_bytes));
    let obj_path = assemble_rsrc(&out_dir, "launcher_rsrc", &asm);
    println!("cargo:rustc-link-arg={}", obj_path.display());
}
