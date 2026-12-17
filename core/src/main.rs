// rootlet-core: sniffs the game's UDP traffic and prints inventory changes as JSON lines.
// Run as administrator, and START IT BEFORE the game (the session key comes from the login).
//   {"type":"snapshot","items":[{"id":101279,"count":681}, ...]}   at login
//   {"type":"item","id":101279,"count":676}                        on every change (absolute count)
//   {"type":"avatars","avatars":[{"id":10000002,"level":90,"ascension":6}, ...]}   at login
//   {"type":"avatar","id":10000002,"level":20,"ascension":null}   when a character levels/ascends (null = unchanged)
// `rootlet-core --dump DIR` also saves raw payloads for spike/packetlog.py.
// Command ids change with game patches: re-find them with spike/packetlog.py and edit here.

use std::collections::HashMap;

use anyhow::Result;
use auto_artifactarium::{GamePacket, GameSniffer};
use base64::{Engine, prelude::BASE64_STANDARD};
use pktmon::{
    Capture,
    filter::{PktMonFilter, TransportProtocol},
};
use serde_json::json;

const SNAPSHOT: u16 = 28546; // full inventory, sent at login
const ITEM_CHANGE: u16 = 21789; // one item, NEW TOTAL count
const AVATARS: u16 = 3249; // all characters (level, ascension), sent at login
const AVATAR_PROPS: u16 = 561; // one character's props changed (level 4001, ascension 1002), found with --dump
const PORTS: [u16; 2] = [22101, 22102];

/// Minimal protobuf reader: the (field number, value) pairs of one message.
/// Varints give `Val::Int`, length-delimited fields give `Val::Bytes` (sub-message or string).
enum Val<'a> {
    Int(u64),
    Bytes(&'a [u8]),
}

fn fields(mut b: &[u8]) -> Vec<(u64, Val<'_>)> {
    fn varint(b: &mut &[u8]) -> Option<u64> {
        let (mut n, mut shift) = (0u64, 0);
        loop {
            let (&c, rest) = b.split_first()?;
            *b = rest;
            n |= u64::from(c & 0x7f) << shift;
            if c < 0x80 {
                return Some(n);
            }
            shift += 7;
        }
    }
    let mut out = Vec::new();
    while !b.is_empty() {
        let Some(tag) = varint(&mut b) else { break };
        let val = match tag & 7 {
            0 => varint(&mut b).map(Val::Int),
            w @ (1 | 5) => {
                let n = if w == 1 { 8 } else { 4 }; // fixed-size fields: not needed, skip
                match b.get(n..) {
                    Some(rest) => { b = rest; continue; }
                    None => None,
                }
            }
            2 => varint(&mut b).and_then(|n| {
                let n = n as usize;
                let v = b.get(..n)?;
                b = &b[n..];
                Some(Val::Bytes(v))
            }),
            _ => None,
        };
        match val {
            Some(v) => out.push((tag >> 3, v)),
            None => break, // malformed: keep what we have
        }
    }
    out
}

fn int(msg: &[u8], field: u64) -> Option<u64> {
    fields(msg).into_iter().find_map(|(f, v)| match v {
        Val::Int(n) if f == field => Some(n),
        _ => None,
    })
}

fn sub(msg: &[u8], field: u64) -> Option<&[u8]> {
    fields(msg).into_iter().find_map(|(f, v)| match v {
        Val::Bytes(b) if f == field => Some(b),
        _ => None,
    })
}

/// Item message: `1: id, 5: { 1: count }`. Weapons/artifacts use another field, so they return None.
fn item(msg: &[u8]) -> Option<(u64, u64)> {
    Some((int(msg, 1)?, int(sub(msg, 5)?, 1)?))
}

/// Props-changed message: `3: repeated { 1: key, 2: value }, 5: avatar guid`. Returns (guid, level, ascension), None if
/// neither changed (e.g. only exp, key 1001).
fn avatar_update(msg: &[u8]) -> Option<(u64, Option<u64>, Option<u64>)> {
    let (mut level, mut ascension) = (None, None);
    for (f, v) in fields(msg) {
        if let (3, Val::Bytes(b)) = (f, v) {
            match (int(b, 1), int(b, 2)) {
                (Some(4001), Some(n)) => level = Some(n),
                (Some(1002), Some(n)) => ascension = Some(n),
                _ => {}
            }
        }
    }
    (level.is_some() || ascension.is_some()).then_some((int(msg, 5)?, level, ascension))
}

/// Avatar message: `1: id, 2: guid, 3: repeated { 1: prop key, 2: { 4: value } }` where key 4001 = level, 1002 = ascension.
/// A zero value may be left out by protobuf, so a missing ascension means 0.
fn avatar(msg: &[u8]) -> Option<(u64, u64, u64, u64)> {
    let prop = |key| {
        fields(msg).into_iter().find_map(|(f, v)| match v {
            Val::Bytes(b) if f == 3 && int(b, 1) == Some(key) => sub(b, 2).and_then(|p| int(p, 4).or_else(|| int(p, 2))),
            _ => None,
        })
    };
    Some((int(msg, 1)?, int(msg, 2).unwrap_or(0), prop(4001)?, prop(1002).unwrap_or(0)))
}

fn emit(v: serde_json::Value) {
    println!("{v}"); // one JSON object per line; stdout is the C# app's input
}

/// `guids` maps an avatar's guid (used by update packets) to its id; filled from the login packet.
fn handle(command_id: u16, data: &[u8], guids: &mut HashMap<u64, u64>) {
    match command_id {
        SNAPSHOT => {
            let items: Vec<_> = fields(data)
                .into_iter()
                .filter_map(|(f, v)| match v {
                    Val::Bytes(b) if f == 14 => item(b),
                    _ => None,
                })
                .map(|(id, count)| json!({"id": id, "count": count}))
                .collect();
            emit(json!({"type": "snapshot", "items": items}));
        }
        AVATARS => {
            let avatars: Vec<_> = fields(data)
                .into_iter()
                .filter_map(|(f, v)| match v {
                    Val::Bytes(b) if f == 3 => avatar(b),
                    _ => None,
                })
                .map(|(id, guid, level, ascension)| {
                    guids.insert(guid, id);
                    json!({"id": id, "level": level, "ascension": ascension})
                })
                .collect();
            emit(json!({"type": "avatars", "avatars": avatars}));
        }
        AVATAR_PROPS => {
            if let Some((guid, level, ascension)) = avatar_update(data)
                && let Some(id) = guids.get(&guid)
            {
                emit(json!({"type": "avatar", "id": id, "level": level, "ascension": ascension}));
            }
        }
        ITEM_CHANGE => {
            for (f, v) in fields(data) {
                if let (14, Val::Bytes(b)) = (f, v)
                    && let Some((id, count)) = item(b)
                {
                    emit(json!({"type": "item", "id": id, "count": count}));
                }
            }
        }
        _ => {}
    }
}

fn main() -> Result<()> {
    let keys: HashMap<u16, String> = serde_json::from_slice(include_bytes!("../keys/gi.json"))?;
    let keys = keys
        .into_iter()
        .map(|(k, v)| Ok((k, BASE64_STANDARD.decode(v)?)))
        .collect::<Result<HashMap<_, _>>>()?;
    let mut sniffer = GameSniffer::new().set_initial_keys(keys);
    let mut guids = HashMap::new();

    // `--dump DIR`: also save every raw command payload there (to find new command ids after a patch).
    let args: Vec<String> = std::env::args().collect();
    let dump = args.iter().position(|a| a == "--dump").and_then(|i| args.get(i + 1)).cloned();
    if let Some(dir) = &dump {
        std::fs::create_dir_all(dir)?;
    }

    let mut capture = Capture::new()?;
    for port in PORTS {
        capture.add_filter(PktMonFilter {
            name: "UDP".into(),
            transport_protocol: Some(TransportProtocol::UDP),
            port: port.into(),
            ..PktMonFilter::default()
        })?;
    }
    capture.start()?;
    eprintln!("capturing on UDP {PORTS:?}; start the game now");

    while let Ok(packet) = capture.next_packet() {
        if let Some(GamePacket::Commands(cmds)) = sniffer.receive_packet(packet.payload.to_vec().clone()) {
            for c in cmds {
                if let Some(dir) = &dump {
                    // Same file naming as Irminsul's packet_log, so spike/packetlog.py reads it.
                    let ns = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH)?.as_nanos();
                    std::fs::write(format!("{dir}/{ns}-{}.bin", c.command_id), &c.proto_data)?;
                }
                handle(c.command_id, &c.proto_data, &mut guids);
            }
        }
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    // Real payload shapes from the spike (7608: 101219 -> 80; 20892 with a weapon that has no count).
    #[test]
    fn item_change_and_snapshot_decode() {
        let one = [0x08, 0xe3, 0x96, 0x06, 0x2a, 0x02, 0x08, 0x50]; // 1: 101219, 5: {1: 80}
        assert_eq!(item(&one), Some((101219, 80)));
        let weapon = [0x08, 0xc1, 0x57, 0x32, 0x02, 0x12, 0x00]; // 1: 11201, 6: {...}
        assert_eq!(item(&weapon), None);
        assert_eq!(fields(&[0x08, 0x96]).len(), 0); // truncated varint must not panic
    }

    #[test]
    fn avatar_level_and_ascension() {
        let msg = [0x08, 0x85, 0xad, 0xe2, 0x04, 0x10, 0xd2, 0x09, 0x1a, 0x0c, 0x08, 0xe9, 0x07, 0x12, 0x07, 0x08, 0xe9, 0x07, 0x10, 0x00, 0x20, 0x00, 0x1a, 0x0c, 0x08, 0xa1, 0x1f, 0x12, 0x07, 0x08, 0xa1, 0x1f, 0x10, 0x5a, 0x20, 0x5a, 0x1a, 0x0c, 0x08, 0xea, 0x07, 0x12, 0x07, 0x08, 0xea, 0x07, 0x10, 0x06, 0x20, 0x06, 0x20, 0x01];
        assert_eq!(avatar(&msg), Some((10000005, 1234, 90, 6)));
        assert_eq!(avatar(&[0x08, 0x01]), None); // no level prop: not a usable avatar
    }

    #[test]
    fn avatar_update_from_real_packet_shape() {
        // Real dump: level 20 (exp reset 1001=0 is ignored), guid in field 5.
        let level_up = [0x18, 0xcb, 0x03, 0x30, 0x8c, 0xdb, 0xd5, 0xb4, 0xa7, 0x34, 0x1a, 0x05, 0x08, 0xe9, 0x07, 0x10, 0x00, 0x1a, 0x05, 0x08, 0xa1, 0x1f, 0x10, 0x14, 0x28, 0x9f, 0x93, 0x95, 0x80, 0xd0, 0x84, 0xa4, 0xde, 0x2e];
        assert_eq!(avatar_update(&level_up), Some((3367725109954824607, Some(20), None)));
        let only_exp = [0x08, 0xcb, 0x03, 0x1a, 0x04, 0x08, 0xe9, 0x07, 0x28, 0x01]; // exp only: nothing we track
        assert_eq!(avatar_update(&only_exp), None);
    }
}
