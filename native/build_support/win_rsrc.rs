// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

use std::fs;
use std::path::{Path, PathBuf};
use std::process::Command;
use std::time::{SystemTime, UNIX_EPOCH};

pub fn read_props_version(path: &Path) -> Option<String> {
    let text = fs::read_to_string(path).ok()?;
    let start = text.find("<Version>")? + "<Version>".len();
    let end = text[start..].find("</Version>")? + start;
    Some(text[start..end].trim().to_string())
}

pub fn parse_version_parts(version: &str) -> [u16; 4] {
    let mut out = [0u16; 4];
    for (i, part) in version.split('.').take(4).enumerate() {
        out[i] = part.trim().parse::<u16>().unwrap_or(0);
    }
    out
}

pub fn current_utc_year() -> i64 {
    let secs = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_secs() as i64)
        .unwrap_or(0);
    let z = secs.div_euclid(86_400) + 719_468;
    let era = if z >= 0 { z } else { z - 146_096 } / 146_097;
    let doe = (z - era * 146_097) as u64;
    let yoe = (doe - doe / 1460 + doe / 36_524 - doe / 146_096) / 365;
    let y = (yoe as i64) + era * 400;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let m = if mp < 10 { mp + 3 } else { mp - 9 };
    y + if m <= 2 { 1 } else { 0 }
}

#[allow(dead_code)]
pub fn parse_ico(ico: &[u8]) -> (Vec<u8>, Vec<(u16, Vec<u8>)>) {
    assert!(ico.len() >= 6);
    let count = u16::from_le_bytes([ico[4], ico[5]]) as usize;
    let mut grp = Vec::with_capacity(6 + count * 14);
    grp.extend_from_slice(&ico[0..6]);
    let mut images = Vec::with_capacity(count);
    for i in 0..count {
        let off = 6 + i * 16;
        let entry = &ico[off..off + 16];
        let size = u32::from_le_bytes([entry[8], entry[9], entry[10], entry[11]]) as usize;
        let img_off = u32::from_le_bytes([entry[12], entry[13], entry[14], entry[15]]) as usize;
        let id = (i as u16) + 1;
        grp.extend_from_slice(&entry[0..12]);
        grp.extend_from_slice(&id.to_le_bytes());
        images.push((id, ico[img_off..img_off + size].to_vec()));
    }
    (grp, images)
}

fn push_u16(buf: &mut Vec<u8>, v: u16) {
    buf.extend_from_slice(&v.to_le_bytes());
}

fn push_u32(buf: &mut Vec<u8>, v: u32) {
    buf.extend_from_slice(&v.to_le_bytes());
}

fn push_utf16z(buf: &mut Vec<u8>, s: &str) {
    for unit in s.encode_utf16() {
        push_u16(buf, unit);
    }
    push_u16(buf, 0);
}

fn align4(buf: &mut Vec<u8>) {
    while buf.len() % 4 != 0 {
        buf.push(0);
    }
}

fn build_string_entry(key: &str, value: &str) -> Vec<u8> {
    let mut b = Vec::new();
    let val_units = value.encode_utf16().count() as u16 + 1;
    push_u16(&mut b, 0);
    push_u16(&mut b, val_units);
    push_u16(&mut b, 1);
    push_utf16z(&mut b, key);
    align4(&mut b);
    push_utf16z(&mut b, value);
    let len = b.len() as u16;
    b[0..2].copy_from_slice(&len.to_le_bytes());
    b
}

fn build_string_table(entries: &[(&str, &str)]) -> Vec<u8> {
    let mut b = Vec::new();
    push_u16(&mut b, 0);
    push_u16(&mut b, 0);
    push_u16(&mut b, 1);
    push_utf16z(&mut b, "040904B0");
    align4(&mut b);
    for (k, v) in entries {
        align4(&mut b);
        b.extend_from_slice(&build_string_entry(k, v));
    }
    let len = b.len() as u16;
    b[0..2].copy_from_slice(&len.to_le_bytes());
    b
}

fn build_string_file_info(entries: &[(&str, &str)]) -> Vec<u8> {
    let mut b = Vec::new();
    push_u16(&mut b, 0);
    push_u16(&mut b, 0);
    push_u16(&mut b, 1);
    push_utf16z(&mut b, "StringFileInfo");
    align4(&mut b);
    b.extend_from_slice(&build_string_table(entries));
    let len = b.len() as u16;
    b[0..2].copy_from_slice(&len.to_le_bytes());
    b
}

fn build_var_file_info() -> Vec<u8> {
    let mut var = Vec::new();
    push_u16(&mut var, 0);
    push_u16(&mut var, 4);
    push_u16(&mut var, 0);
    push_utf16z(&mut var, "Translation");
    align4(&mut var);
    push_u16(&mut var, 0x0409);
    push_u16(&mut var, 0x04B0);
    let vlen = var.len() as u16;
    var[0..2].copy_from_slice(&vlen.to_le_bytes());

    let mut b = Vec::new();
    push_u16(&mut b, 0);
    push_u16(&mut b, 0);
    push_u16(&mut b, 1);
    push_utf16z(&mut b, "VarFileInfo");
    align4(&mut b);
    b.extend_from_slice(&var);
    let len = b.len() as u16;
    b[0..2].copy_from_slice(&len.to_le_bytes());
    b
}

pub fn build_vs_version_info(parts: [u16; 4], entries: &[(&str, &str)]) -> Vec<u8> {
    let ver_ms = ((parts[0] as u32) << 16) | (parts[1] as u32);
    let ver_ls = ((parts[2] as u32) << 16) | (parts[3] as u32);

    let mut b = Vec::new();
    push_u16(&mut b, 0);
    push_u16(&mut b, 52);
    push_u16(&mut b, 0);
    push_utf16z(&mut b, "VS_VERSION_INFO");
    align4(&mut b);

    push_u32(&mut b, 0xFEEF_04BD);
    push_u32(&mut b, 0x0001_0000);
    push_u32(&mut b, ver_ms);
    push_u32(&mut b, ver_ls);
    push_u32(&mut b, ver_ms);
    push_u32(&mut b, ver_ls);
    push_u32(&mut b, 0x0000_003F);
    push_u32(&mut b, 0);
    push_u32(&mut b, 0x0004_0004);
    push_u32(&mut b, 0x0000_0001);
    push_u32(&mut b, 0);
    push_u32(&mut b, 0);
    push_u32(&mut b, 0);

    align4(&mut b);
    b.extend_from_slice(&build_string_file_info(entries));
    align4(&mut b);
    b.extend_from_slice(&build_var_file_info());

    let len = b.len() as u16;
    b[0..2].copy_from_slice(&len.to_le_bytes());
    b
}

fn emit_bytes(s: &mut String, label: &str, data: &[u8]) {
    s.push_str(".align 4\n");
    s.push_str(&format!("{label}:\n"));
    for chunk in data.chunks(16) {
        s.push_str(".byte ");
        for (i, byte) in chunk.iter().enumerate() {
            if i > 0 {
                s.push_str(", ");
            }
            s.push_str(&format!("0x{byte:02X}"));
        }
        s.push('\n');
    }
}

pub fn render_rsrc_asm(
    icons: &[(u16, Vec<u8>)],
    group_icon: Option<&[u8]>,
    vs_data: &[u8],
    manifest: Option<&[u8]>,
) -> String {
    let mut s = String::new();
    s.push_str(".section .rsrc,\"dr\"\n.align 4\n_rsrc_start:\n");

    let mut types: Vec<(u16, &str)> = Vec::new();
    if !icons.is_empty() {
        types.push((3, "_rsrc_icon_l2"));
    }
    if group_icon.is_some() {
        types.push((14, "_rsrc_grp_l2"));
    }
    types.push((16, "_rsrc_ver_l2"));
    if manifest.is_some() {
        types.push((24, "_rsrc_man_l2"));
    }

    s.push_str(&format!(".long 0, 0\n.short 0, 0, 0, {}\n", types.len()));
    for (id, label) in &types {
        s.push_str(&format!(".long {id}, 0x80000000 | ({label} - _rsrc_start)\n"));
    }

    if !icons.is_empty() {
        s.push_str("_rsrc_icon_l2:\n");
        s.push_str(&format!(".long 0, 0\n.short 0, 0, 0, {}\n", icons.len()));
        for (id, _) in icons {
            s.push_str(&format!(
                ".long {id}, 0x80000000 | (_rsrc_icon_{id}_l3 - _rsrc_start)\n"
            ));
        }
    }
    if group_icon.is_some() {
        s.push_str("_rsrc_grp_l2:\n.long 0, 0\n.short 0, 0, 0, 1\n");
        s.push_str(".long 1, 0x80000000 | (_rsrc_grp_l3 - _rsrc_start)\n");
    }
    s.push_str("_rsrc_ver_l2:\n.long 0, 0\n.short 0, 0, 0, 1\n");
    s.push_str(".long 1, 0x80000000 | (_rsrc_ver_l3 - _rsrc_start)\n");
    if manifest.is_some() {
        s.push_str("_rsrc_man_l2:\n.long 0, 0\n.short 0, 0, 0, 1\n");
        s.push_str(".long 1, 0x80000000 | (_rsrc_man_l3 - _rsrc_start)\n");
    }

    for (id, _) in icons {
        s.push_str(&format!(
            "_rsrc_icon_{id}_l3:\n.long 0, 0\n.short 0, 0, 0, 1\n.long 0x0409, (_rsrc_icon_{id}_de - _rsrc_start)\n"
        ));
    }
    if group_icon.is_some() {
        s.push_str("_rsrc_grp_l3:\n.long 0, 0\n.short 0, 0, 0, 1\n.long 0x0409, (_rsrc_grp_de - _rsrc_start)\n");
    }
    s.push_str("_rsrc_ver_l3:\n.long 0, 0\n.short 0, 0, 0, 1\n.long 0x0409, (_rsrc_ver_de - _rsrc_start)\n");
    if manifest.is_some() {
        s.push_str("_rsrc_man_l3:\n.long 0, 0\n.short 0, 0, 0, 1\n.long 0x0409, (_rsrc_man_de - _rsrc_start)\n");
    }

    for (id, bytes) in icons {
        s.push_str(&format!(
            "_rsrc_icon_{id}_de:\n.rva _rsrc_icon_{id}_data\n.long {}\n.long 0, 0\n",
            bytes.len()
        ));
    }
    if let Some(grp) = group_icon {
        s.push_str(&format!(
            "_rsrc_grp_de:\n.rva _rsrc_grp_data\n.long {}\n.long 0, 0\n",
            grp.len()
        ));
    }
    s.push_str(&format!(
        "_rsrc_ver_de:\n.rva _rsrc_ver_data\n.long {}\n.long 0, 0\n",
        vs_data.len()
    ));
    if let Some(man) = manifest {
        s.push_str(&format!(
            "_rsrc_man_de:\n.rva _rsrc_man_data\n.long {}\n.long 0, 0\n",
            man.len()
        ));
    }

    for (id, bytes) in icons {
        emit_bytes(&mut s, &format!("_rsrc_icon_{id}_data"), bytes);
    }
    if let Some(grp) = group_icon {
        emit_bytes(&mut s, "_rsrc_grp_data", grp);
    }
    emit_bytes(&mut s, "_rsrc_ver_data", vs_data);
    if let Some(man) = manifest {
        emit_bytes(&mut s, "_rsrc_man_data", man);
    }
    s
}

pub fn assemble_rsrc(out_dir: &Path, stem: &str, asm: &str) -> PathBuf {
    let asm_path = out_dir.join(format!("{stem}.s"));
    let obj_path = out_dir.join(format!("{stem}.o"));
    fs::write(&asm_path, asm).expect("write resource assembly");
    let status = Command::new("as")
        .args(["--64", "-o"])
        .arg(&obj_path)
        .arg(&asm_path)
        .status()
        .expect("run GNU assembler (as)");
    assert!(status.success(), "as failed assembling {stem}.s");
    obj_path
}
