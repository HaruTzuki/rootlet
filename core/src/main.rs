// rootlet-core: sniffs the game's UDP traffic and prints inventory changes as JSON lines.
// Run as administrator, and START IT BEFORE the game (the session key comes from the login).
//   {"type":"snapshot","items":[{"id":101279,"count":681}, ...]}   at login
//   {"type":"item","id":101279,"count":676}                        on every change (absolute count)
//   {"type":"artifacts","artifacts":[{"guid":..,"id":38513,"level":0,"main":15006,"rolls":[501054,..],"hidden":[501031],"locked":false}, ...]}   at login
//   {"type":"artifact","guid":..,"id":..,...}   a new artifact dropped (same fields; the guid identifies it)
//   {"type":"avatars","avatars":[{"id":10000002,"level":90,"ascension":6,"equip":[guid,..]}, ...]}   at login (equip = guids of its
//   artifacts and weapon, as of login)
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
const ARTIFACTS_DELETED: u16 = 24623; // field 13 = guids of removed items (enhancement fodder), found with --dump
const ARTIFACT_EQUIP: u16 = 29234; // 5 = artifact guid, 14 = guid of the avatar that now wears it (a swap sends two)
const ARTIFACT_LOCK: u16 = 29103; // the LAST field 6 = artifact guid (the first is a timestamp), 13 = 1 when locked
const AVATARS: u16 = 3249; // all characters (level, ascension), sent at login
const AVATAR_PROPS: u16 = 561; // one character's props changed (level 4001, ascension 1002), found with --dump
const PORTS: [u16; 2] = [22101, 22102];

/// Minimal protobuf reader: the (field number, value) pairs of one message.
/// Varints give `Val::Int`, length-delimited fields give `Val::Bytes` (sub-message or string).
enum Val<'a> {
    Int(u64),
    Bytes(&'a [u8]),
}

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

fn fields(mut b: &[u8]) -> Vec<(u64, Val<'_>)> {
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

/// Every number stored in `field` of `msg`. A `repeated` integer field arrives "packed" (one length-delimited
/// blob of varints); the single-number form is also accepted.
fn ints(msg: &[u8], field: u64) -> Vec<u64> {
    let mut out = Vec::new();
    for (f, v) in fields(msg) {
        match v {
            Val::Int(n) if f == field => out.push(n),
            Val::Bytes(mut b) if f == field => while let Some(n) = varint(&mut b) { out.push(n) },
            _ => {}
        }
    }
    out
}

/// Artifact item: `1: id, 2: guid, 6: { 1: { 1: level+1, 4: main prop id, 5: roll ids, 8: hidden roll ids }, 3: locked }`.
/// `rolls` has one entry per roll (an upgrade adds one), `hidden` is the 4th substat of an artifact that started
/// with 3 (only present below level 4). All ids are keys of the game tables; the app translates them.
/// Weapons carry `6: { 2: ... }` instead, so they return None.
fn artifact(msg: &[u8]) -> Option<serde_json::Value> {
    let equip = sub(msg, 6)?;
    let r = sub(equip, 1)?;
    Some(json!({
        "guid": int(msg, 2)?,
        "id": int(msg, 1)?,
        "level": int(r, 1)?.saturating_sub(1),
        "main": int(r, 4)?,
        "rolls": ints(r, 5),
        "hidden": ints(r, 8),
        "locked": int(equip, 3) == Some(1),
    }))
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

/// True when the Ethernet/IPv4/UDP packet comes FROM the game server (source port 22101/22102).
/// The game library hides the direction, but we need it to notice when the server's data stream stops.
fn from_server(p: &[u8]) -> bool {
    if p.len() < 14 + 20 + 8 || p[12] != 0x08 || p[13] != 0x00 {
        return false; // not IPv4
    }
    let udp = 14 + (p[14] & 0x0f) as usize * 4;
    p.get(udp..udp + 2).is_some_and(|b| PORTS.contains(&u16::from_be_bytes([b[0], b[1]])))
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
            let artifacts: Vec<_> = fields(data)
                .into_iter()
                .filter_map(|(f, v)| match v {
                    Val::Bytes(b) if f == 14 => artifact(b),
                    _ => None,
                })
                .collect();
            emit(json!({"type": "artifacts", "artifacts": artifacts}));
        }
        AVATARS => {
            let avatars: Vec<_> = fields(data)
                .into_iter()
                .filter_map(|(f, v)| match v {
                    Val::Bytes(b) if f == 3 => avatar(b).map(|a| (a, ints(b, 5))), // field 5 = guids of what it wears
                    _ => None,
                })
                .map(|((id, guid, level, ascension), equip)| {
                    guids.insert(guid, id);
                    json!({"id": id, "level": level, "ascension": ascension, "equip": equip})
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
                if let (14, Val::Bytes(b)) = (f, v) {
                    if let Some((id, count)) = item(b) {
                        emit(json!({"type": "item", "id": id, "count": count}));
                    } else if let Some(mut a) = artifact(b) {
                        a["type"] = json!("artifact");
                        emit(a);
                    }
                }
            }
        }
        ARTIFACTS_DELETED => {
            // The app ignores guids that are not artifacts (this packet may also carry other items).
            emit(json!({"type": "artifacts_removed", "guids": ints(data, 13)}));
        }
        ARTIFACT_EQUIP => {
            if let (Some(guid), Some(avatar)) = (int(data, 5), int(data, 14))
                && let Some(id) = guids.get(&avatar)
            {
                emit(json!({"type": "equip", "guid": guid, "avatar": id}));
            }
        }
        ARTIFACT_LOCK => {
            let guid = fields(data).into_iter().filter_map(|(f, v)| if let (6, Val::Int(n)) = (f, v) { Some(n) } else { None }).last();
            if let Some(guid) = guid {
                emit(json!({"type": "artifact_lock", "guid": guid, "locked": int(data, 13) == Some(1)}));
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

    // Diagnostics on stderr (stdout is the JSON contract): how many raw packets arrive vs how many commands we decode.
    let (mut pkts, mut cmds_seen, mut last) = (0u64, 0u64, std::time::Instant::now());
    // Health of the SERVER stream. If a UDP segment is missed during a big message (e.g. the login), the library waits for it
    // forever: server packets keep arriving but no server command is ever decoded again. Then we tell the app to log in again.
    let (mut srv_pkts, mut srv_cmds) = (0u64, 0u64);
    let (mut last_srv_pkt, mut last_srv_cmd, mut stalled) = (None::<std::time::Instant>, None::<std::time::Instant>, false);
    loop {
        let packet = match capture.next_packet() {
            Ok(p) => p,
            Err(e) => {
                eprintln!("capture ended: {e:?}");
                break;
            }
        };
        pkts += 1;
        let bytes = packet.payload.to_vec().clone();
        let srv = from_server(&bytes);
        let now = std::time::Instant::now();
        if srv {
            srv_pkts += 1;
            last_srv_pkt = Some(now);
            last_srv_cmd.get_or_insert(now); // the clock starts with the first server packet
        }
        if last.elapsed().as_secs() >= 10 {
            eprintln!("[diag] raw packets: {pkts}, decoded commands: {cmds_seen}, from server: {srv_pkts} packets / {srv_cmds} commands");
            last = now;
        }
        if let (Some(p), Some(c)) = (last_srv_pkt, last_srv_cmd)
            && !stalled
            && now.duration_since(p).as_secs() < 5
            && now.duration_since(c).as_secs() >= 20
        {
            stalled = true;
            emit(json!({"type": "stalled"}));
        }
        if let Some(GamePacket::Commands(cmds)) = sniffer.receive_packet(bytes) {
            cmds_seen += cmds.len() as u64;
            if srv && !cmds.is_empty() {
                srv_cmds += cmds.len() as u64;
                last_srv_cmd = Some(now);
                if stalled {
                    stalled = false;
                    emit(json!({"type": "recovered"}));
                }
            }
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

    // Direction comes from the UDP source port: the server sends FROM 22101/22102, the client sends TO them.
    #[test]
    fn direction_from_udp_source_port() {
        let mut p = vec![0u8; 14 + 20 + 8 + 4];
        p[12] = 0x08; // IPv4
        p[14] = 0x45; // header length 5 words
        p[34..36].copy_from_slice(&22102u16.to_be_bytes()); // source port
        p[36..38].copy_from_slice(&51000u16.to_be_bytes());
        assert!(from_server(&p));
        p[34..36].copy_from_slice(&51000u16.to_be_bytes());
        p[36..38].copy_from_slice(&22102u16.to_be_bytes());
        assert!(!from_server(&p));
        assert!(!from_server(&p[..10])); // too short must not panic
    }

    // Real new-artifact drop (21789, 2026-12-17): 5-star circlet, Def% main, 3 rolls + 1 hidden substat.
    #[test]
    fn artifact_from_real_drop() {
        let drop = [
            0x08, 0xf1, 0xac, 0x02, 0x10, 0xaf, 0x99, 0x9e, 0x80, 0xd0, 0x84, 0xa4, 0xde, 0x2e, 0x32, 0x17, 0x0a, 0x15, 0x08, 0x01,
            0x20, 0x9e, 0x75, 0x2a, 0x09, 0xbe, 0xca, 0x1e, 0xc6, 0xca, 0x1e, 0xd3, 0xcb, 0x1e, 0x42, 0x03, 0xa7, 0xca, 0x1e,
        ];
        let a = artifact(&drop).unwrap();
        assert_eq!(a["id"], 38513);
        assert_eq!(a["guid"], 3367725109954972847u64);
        assert_eq!(a["level"], 0);
        assert_eq!(a["main"], 15006);
        assert_eq!(a["rolls"], json!([501054, 501062, 501203]));
        assert_eq!(a["hidden"], json!([501031]));
        assert_eq!(a["locked"], false);
        assert_eq!(item(&drop), None); // not mistaken for a material
        let weapon = [0x08, 0xc1, 0x57, 0x32, 0x02, 0x12, 0x00];
        assert!(artifact(&weapon).is_none());
    }

    // Real upgrade (21789, 2026-12-21): the SAME packet as a drop, now with the full state: +4, 4 rolls, hidden substat activated, locked.
    #[test]
    fn artifact_upgrade_is_the_same_message_as_a_drop() {
        let upgrade = [
            0x08, 0xc9, 0xdd, 0x04, 0x10, 0xd2, 0xdf, 0x8e, 0x80, 0xd0, 0x84, 0xa4, 0xde, 0x2e, 0x32, 0x19, 0x0a, 0x15, 0x08, 0x05, 0x10, 0x50, 0x20,
            0x9c, 0x75, 0x2a, 0x0c, 0xf9, 0xcb, 0x1e, 0xd9, 0xca, 0x1e, 0xef, 0xcb, 0x1e, 0xe8, 0xcb, 0x1e, 0x18, 0x01,
        ];
        let a = artifact(&upgrade).unwrap();
        assert_eq!(a["id"], 77513);
        assert_eq!(a["level"], 4);
        assert_eq!(a["rolls"], json!([501241, 501081, 501231, 501224]));
        assert_eq!(a["hidden"], json!([]));
        assert_eq!(a["locked"], true);
    }

    #[test]
    fn deleted_guids_are_a_packed_field_13() {
        let msg = [0x68, 0x01, 0x6a, 0x03, 0x05, 0x81, 0x01]; // 13 as a plain varint (1) and as a packed list [5, 129]
        assert_eq!(ints(&msg, 13), vec![1, 5, 129]);
    }

    // Real packets (2026-12-21). Equip: artifact ...803490 goes to the avatar with guid ...971082. Lock: header has a timestamp as field 6 too.
    #[test]
    fn equip_and_lock_packets() {
        let mut guids = HashMap::new();
        guids.insert(3367725109954971082u64, 10000149u64);
        let equip = [
            0x18, 0x8a, 0x0f, 0x30, 0xaf, 0x97, 0xb2, 0xc0, 0xa9, 0x34, 0x18, 0xb1, 0xeb, 0x02, 0x28, 0xa2, 0xee, 0x93, 0x80, 0xd0, 0x84, 0xa4, 0xde, 0x2e,
            0x52, 0x10, 0x08, 0xb1, 0xeb, 0x02, 0x10, 0xa2, 0xee, 0x93, 0x80, 0xd0, 0x84, 0xa4, 0xde, 0x2e, 0x18, 0x01, 0x70, 0xca, 0x8b, 0x9e, 0x80, 0xd0,
            0x84, 0xa4, 0xde, 0x2e, 0x78, 0x04,
        ];
        assert_eq!(int(&equip, 5), Some(3367725109954803490));
        assert_eq!(guids.get(&int(&equip, 14).unwrap()), Some(&10000149));
        let locked = [0x18, 0xfd, 0x0a, 0x30, 0xbb, 0x80, 0xa2, 0xbf, 0xa9, 0x34, 0x30, 0xad, 0xd7, 0x96, 0x80, 0xd0, 0x84, 0xa4, 0xde, 0x2e, 0x68, 0x01];
        let last6 = fields(&locked).into_iter().filter_map(|(f, v)| if let (6, Val::Int(n)) = (f, v) { Some(n) } else { None }).last();
        assert_eq!(last6, Some(3367725109954849709));
        assert_eq!(int(&locked, 13), Some(1));
    }

    #[test]
    fn avatar_level_and_ascension() {
        let msg = [0x08, 0x85, 0xad, 0xe2, 0x04, 0x10, 0xd2, 0x09, 0x1a, 0x0c, 0x08, 0xe9, 0x07, 0x12, 0x07, 0x08, 0xe9, 0x07, 0x10, 0x00, 0x20, 0x00, 0x1a, 0x0c, 0x08, 0xa1, 0x1f, 0x12, 0x07, 0x08, 0xa1, 0x1f, 0x10, 0x5a, 0x20, 0x5a, 0x1a, 0x0c, 0x08, 0xea, 0x07, 0x12, 0x07, 0x08, 0xea, 0x07, 0x10, 0x06, 0x20, 0x06, 0x20, 0x01];
        assert_eq!(avatar(&msg), Some((10000005, 1234, 90, 6)));
        assert_eq!(avatar(&[0x08, 0x01]), None); // no level prop: not a usable avatar
    }

    #[test]
    fn avatar_equip_list_is_a_packed_field_5() {
        // Real layout (3249): field 5 is a packed list of guids (artifacts + weapon). Two small guids here.
        let msg = [0x08, 0x05, 0x2a, 0x03, 0x01, 0x82, 0x01]; // 1: 5, 5: [1, 130]
        assert_eq!(ints(&msg, 5), vec![1, 130]);
        assert!(ints(&[0x08, 0x05], 5).is_empty()); // a character wearing nothing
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
