"""Spike: find which packets report an artifact CHANGE (upgrade, lock, equip, delete) after the login snapshot.

  python artifact_hunt.py DIR                  timeline of everything that mentions an artifact guid after the login snapshot
  python artifact_hunt.py DIR --show 12345     raw-decode every packet of that command id (after the snapshot)
  python artifact_hunt.py DIR --after NAME     use the snapshot found at/after a file name prefix (default: the last one)

DIR = a `rootlet-core --dump DIR` folder or Irminsul's packet_log. File names: `<ns>-<cmd>.bin` (core) or
`<date>_<time>-<cmd>.bin` (Irminsul); both sort by time. The command ids change per game patch, so nothing is hard-coded:
the login snapshot is the file with the most artifact-looking items (item: 1 id, 2 guid, 6 { 1 { 1 level+1, 4 main prop } }).
Read-only; python -I.
"""
import argparse, os, sys, time
from collections import defaultdict
from pathlib import Path

DEFAULT = Path(os.environ.get("APPDATA", ".")) / "Irminsul" / "data" / "packet_log"


def varint(b, i):
    n = s = 0
    while True:
        c = b[i]; i += 1
        n |= (c & 0x7F) << s; s += 7
        if c < 0x80:
            return n, i


def parse(b):
    out, i = [], 0
    while i < len(b):
        t, i = varint(b, i)
        f, w = t >> 3, t & 7
        if f == 0: raise ValueError
        if w == 0: v, i = varint(b, i)
        elif w == 1: v, i = b[i:i + 8], i + 8
        elif w == 5: v, i = b[i:i + 4], i + 4
        elif w == 2:
            n, i = varint(b, i); v = b[i:i + n]; i += n
            if len(v) != n: raise ValueError
        else: raise ValueError
        out.append((f, w, v))
    return out


def packed(b):
    out, i = [], 0
    try:
        while i < len(b):
            n, i = varint(b, i); out.append(n)
    except IndexError:
        return []
    return out


def safe(b):
    try: return parse(b)
    except (ValueError, IndexError): return None


def artifact_like(msg):
    """(guid, item id, level, main prop, roll ids, hidden ids, locked) if `msg` looks like an artifact item, else None."""
    fs = safe(msg)
    if not fs: return None
    d = {}
    for f, w, v in fs: d.setdefault(f, (w, v))
    if 1 not in d or 2 not in d or 6 not in d or d[6][0] != 2: return None
    eq = safe(d[6][1])
    if not eq: return None
    e = {f: (w, v) for f, w, v in eq}
    if 1 not in e or e[1][0] != 2: return None
    r = safe(e[1][1])
    if not r: return None
    rd = {f: (w, v) for f, w, v in r}
    if 4 not in rd or rd[4][0] != 0 or 1 not in rd: return None
    return (d[2][1], d[1][1], rd[1][1] - 1, rd[4][1], packed(rd[5][1]) if 5 in rd else [], packed(rd[8][1]) if 8 in rd else [], 3 in e and e[3][1] == 1)


def walk(b, depth=0):
    """Yield every artifact-like message and every varint value inside `b` (nested messages and packed lists included)."""
    fs = safe(b)
    if not fs: return
    a = artifact_like(b)
    if a: yield ("artifact", a)
    for f, w, v in fs:
        if w == 0: yield ("int", v)
        elif w == 2:
            for n in packed(v): yield ("int", n)
            if depth < 5: yield from walk(v, depth + 1)


def stamp(name):
    stem = name.rsplit("-", 1)[0]
    if "_" in stem:  # Irminsul: 2026-12-17_23-25-19.532162
        return stem[11:19]
    return time.strftime("%H:%M:%S", time.localtime(int(stem) / 1e9))  # core --dump: ns since epoch


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("dir", nargs="?", default=DEFAULT, type=Path)
    ap.add_argument("--show", type=int, help="command id to raw-decode")
    ap.add_argument("--after", help="file name prefix: use the first snapshot at/after it")
    a = ap.parse_args()
    files = sorted(p.name for p in a.dir.glob("*.bin"))
    if not files: sys.exit(f"no .bin files in {a.dir}")

    # 1. the login snapshot = the file with the most artifact-looking items (cheap pre-filter: big files only)
    best = None
    for name in files:
        if a.after and name < a.after: continue
        p = a.dir / name
        if p.stat().st_size < 20000: continue
        fs = safe(p.read_bytes())
        if not fs: continue
        n = sum(1 for f, w, v in fs if w == 2 and artifact_like(v))
        if n >= 50 and (best is None or (a.after and not best) or (not a.after and name >= best[0])):
            best = (name, n)
            if a.after: break
    if not best: sys.exit("no artifact snapshot found (is the capture from a login, with the core started BEFORE the game?)")
    snap, n = best
    guids = {x[0] for f, w, v in parse((a.dir / snap).read_bytes()) if w == 2 and (x := artifact_like(v))}
    print(f"login snapshot: {snap}  ({n} artifacts, command {snap.rsplit('-', 1)[-1][:-4]})")
    later = [f for f in files if f > snap]
    print(f"{len(later)} packets after it\n")

    if a.show:
        for name in later:
            if name.endswith(f"-{a.show}.bin"):
                print("=" * 8, name, stamp(name))
                show(a.dir / name)
        return

    # 2. timeline: every later packet that carries a known artifact guid (as a number) or an artifact-looking message
    per_cmd = defaultdict(list)
    for name in later:
        b = (a.dir / name).read_bytes()
        seen_guids, arts = set(), []
        for kind, v in walk(b):
            if kind == "int" and v in guids: seen_guids.add(v)
            elif kind == "artifact": arts.append(v)
        known_arts = [x for x in arts if x[0] in guids]
        new_arts = [x for x in arts if x[0] not in guids]
        if seen_guids or arts:
            per_cmd[name.rsplit("-", 1)[-1][:-4]].append((name, len(b), seen_guids, known_arts, new_arts))
    if not per_cmd:
        print("nothing after the snapshot mentions an artifact: did you upgrade/equip/lock anything?")
        return
    print("command  packets  what")
    for cmd, rows in sorted(per_cmd.items(), key=lambda kv: kv[1][0][0]):
        k = sum(len(r[3]) for r in rows); nw = sum(len(r[4]) for r in rows); g = len({x for r in rows for x in r[2]})
        print(f"{cmd:>7} {len(rows):>8}  {g} known guids mentioned, {k} known-artifact messages (state of an owned artifact), {nw} NEW artifact messages")
    print("\ntimeline (state of known artifacts, level / roll count / hidden / locked):")
    state = {}
    for cmd, rows in per_cmd.items():
        for name, size, gs, known, new in rows:
            for g, iid, lvl, main, rolls, hidden, locked in known:
                print(f"  {stamp(name)}  cmd {cmd:>6}  {size:>6} B  guid ...{str(g)[-6:]}  item {iid}  +{lvl}  rolls {len(rolls)}  hidden {len(hidden)}  locked {locked}")
    print("\nnext: python artifact_hunt.py DIR --show <cmd>   to see the raw fields of one of these commands")


def show(path):
    def rec(b, ind=0, limit=60):
        pad = "  " * ind
        fs = safe(b)
        for k, (f, w, v) in enumerate(fs or []):
            if k >= limit: print(f"{pad}..."); break
            if w != 2: print(f"{pad}{f}: {v if w == 0 else v.hex()}"); continue
            sub = safe(v)
            if sub:
                print(f"{pad}{f}: {{"); rec(v, ind + 1, limit); print(f"{pad}}}")
            else:
                pk = packed(v)
                print(f"{pad}{f}: " + (str(pk) if pk and len(pk) < 40 else v[:24].hex()))
    rec(path.read_bytes())


main()
