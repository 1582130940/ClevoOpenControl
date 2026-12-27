// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Minimal line-framed IPC codec shared by the COC Core Service and the WinUI client.
//!
//! Each message is one UTF-8 line of tab-separated fields. Command names, numbers and
//! enum tokens are plain ASCII; text and binary payloads are base64 so tabs and line
//! breaks never enter the frame. The protocol is versioned by the `hello` handshake.

pub const PROTOCOL_VERSION: u32 = 3;
pub const MAX_LINE_BYTES: usize = 8 * 1024 * 1024;

pub enum Response {
    Ok(Vec<String>),
    Err(String, String),
}

pub fn ok(fields: Vec<String>) -> Response {
    Response::Ok(fields)
}

pub fn err(code: &str, message: impl Into<String>) -> Response {
    Response::Err(code.to_string(), message.into())
}

pub fn format_response(response: Response) -> String {
    match response {
        Response::Ok(fields) if fields.is_empty() => "ok".to_string(),
        Response::Ok(fields) => format!("ok\t{}", fields.join("\t")),
        Response::Err(code, message) => format!("err\t{}\t{}", sanitize(&code), b64_encode(message.as_bytes())),
    }
}

pub fn b64_encode(data: &[u8]) -> String {
    const TABLE: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    let mut out = String::with_capacity((data.len() + 2) / 3 * 4);
    let mut i = 0;
    while i + 3 <= data.len() {
        let n = ((data[i] as u32) << 16) | ((data[i + 1] as u32) << 8) | data[i + 2] as u32;
        out.push(TABLE[((n >> 18) & 63) as usize] as char);
        out.push(TABLE[((n >> 12) & 63) as usize] as char);
        out.push(TABLE[((n >> 6) & 63) as usize] as char);
        out.push(TABLE[(n & 63) as usize] as char);
        i += 3;
    }
    match data.len() - i {
        1 => {
            let n = (data[i] as u32) << 16;
            out.push(TABLE[((n >> 18) & 63) as usize] as char);
            out.push(TABLE[((n >> 12) & 63) as usize] as char);
            out.push('=');
            out.push('=');
        }
        2 => {
            let n = ((data[i] as u32) << 16) | ((data[i + 1] as u32) << 8);
            out.push(TABLE[((n >> 18) & 63) as usize] as char);
            out.push(TABLE[((n >> 12) & 63) as usize] as char);
            out.push(TABLE[((n >> 6) & 63) as usize] as char);
            out.push('=');
        }
        _ => {}
    }
    out
}

pub fn b64_decode(text: &str) -> Result<Vec<u8>, ()> {
    let bytes = text.as_bytes();
    if bytes.len() % 4 != 0 {
        return Err(());
    }
    let mut out = Vec::with_capacity(bytes.len() / 4 * 3);
    let mut i = 0;
    while i < bytes.len() {
        let a = val(bytes[i])?;
        let b = val(bytes[i + 1])?;
        let c = if bytes[i + 2] == b'=' { None } else { Some(val(bytes[i + 2])?) };
        let d = if bytes[i + 3] == b'=' { None } else { Some(val(bytes[i + 3])?) };
        if c.is_none() && d.is_some() {
            return Err(());
        }
        out.push(((a << 2) | (b >> 4)) as u8);
        if let Some(c) = c {
            out.push(((b << 4) | (c >> 2)) as u8);
            if let Some(d) = d {
                out.push(((c << 6) | d) as u8);
            }
        }
        i += 4;
    }
    Ok(out)
}

fn val(byte: u8) -> Result<u8, ()> {
    match byte {
        b'A'..=b'Z' => Ok(byte - b'A'),
        b'a'..=b'z' => Ok(byte - b'a' + 26),
        b'0'..=b'9' => Ok(byte - b'0' + 52),
        b'+' => Ok(62),
        b'/' => Ok(63),
        _ => Err(()),
    }
}

pub fn b64_text(text: &str) -> String {
    b64_encode(text.as_bytes())
}

pub fn parse_b64_text(field: &str) -> Result<String, ()> {
    String::from_utf8(b64_decode(field)?).map_err(|_| ())
}

pub fn parse_i32(field: &str) -> Result<i32, ()> {
    field.parse::<i32>().map_err(|_| ())
}

pub fn parse_u64(field: &str) -> Result<u64, ()> {
    field.parse::<u64>().map_err(|_| ())
}

pub fn parse_bool(field: &str) -> Result<bool, ()> {
    match field {
        "0" => Ok(false),
        "1" => Ok(true),
        _ => Err(()),
    }
}

pub fn bool_field(value: bool) -> String {
    if value { "1".to_string() } else { "0".to_string() }
}

pub fn sanitize(text: &str) -> String {
    text.chars().filter(|c| *c != '\r' && *c != '\n' && *c != '\t').take(64).collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn base64_roundtrip_handles_padding() {
        for data in [b"".as_slice(), b"a", b"ab", b"abc", &[0, 255, 1, 2, 3, 4, 5]] {
            let encoded = b64_encode(data);
            assert_eq!(b64_decode(&encoded).unwrap(), data);
        }
    }

    #[test]
    fn invalid_base64_is_rejected() {
        assert!(b64_decode("!!!!").is_err());
        assert!(b64_decode("abc").is_err());
        assert!(b64_decode("a===").is_err());
    }

    #[test]
    fn responses_are_single_line_and_decodable() {
        let text = format_response(err("denied", "line\nbreak"));
        assert!(!text.contains('\n'));
        let fields: Vec<&str> = text.split('\t').collect();
        assert_eq!(fields[0], "err");
        assert_eq!(fields[1], "denied");
        assert_eq!(parse_b64_text(fields[2]).unwrap(), "line\nbreak");
    }
}
