"""Spike: group Irminsul packet_log files by command id, and decode payloads raw.

  python packetlog.py [DIR]                 list command ids (count, size, first/last)
  python packetlog.py [DIR] --since 5       only files modified in the last 5 minutes
  python packetlog.py [DIR] --dump 20892    raw-decode the newest file of that command id
  python packetlog.py --file X.bin          raw-decode one file

File name format assumed: <timestamp>-<command_id>.bin (id = last '-' segment).
No protoc needed: the decoder below is a minimal protobuf wire parser.
"""
import argparse, os, sys, time
from collections import defaultdict
from pathlib import Path

DEFAULT = Path(os.environ["APPDATA"]) / "Irminsul" / "data" / "packet_log"


def varint(b, i):
    n = s = 0
    while True:
        c = b[i]; i += 1
        n |= (c & 0x7F) << s; s += 7
        if c < 0x80:
            return n, i


def parse(b):
    """bytes -> [(field, wiretype, value)]; raises ValueError if not valid protobuf."""
    out, i = [], 0
    try:
        while i < len(b):
            tag, i = varint(b, i)
            f, w = tag >> 3, tag & 7
            if f == 0: raise ValueError
            if w == 0: v, i = varint(b, i)
            elif w == 1: v, i = b[i:i+8], i + 8
            elif w == 5: v, i = b[i:i+4], i + 4
            elif w == 2:
                n, i = varint(b, i); v, i = b[i:i+n], i + n
                if len(v) != n: raise ValueError
            else: raise ValueError
            out.append((f, w, v))
    except IndexError:
        raise ValueError
    return out


def show(b, ind=0, limit=40):
    pad = "  " * ind
    for k, (f, w, v) in enumerate(parse(b)):
        if k >= limit:
            print(f"{pad}... (more fields)"); break
        if w != 2:
            print(f"{pad}{f}: {v if w == 0 else v.hex()}"); continue
        try:
            sub = parse(v)
            if not sub: raise ValueError
            print(f"{pad}{f}: {{"); show(v, ind + 1, limit); print(f"{pad}}}")
        except ValueError:
            t = v.decode("utf8", "replace")
            print(f"{pad}{f}: " + (repr(t) if t.isprintable() else v[:32].hex() + ("..." if len(v) > 32 else "")))


def dump(b):
    try: show(b)
    except ValueError: print("not valid protobuf; first bytes:", b[:64].hex())


def main():
    a = argparse.ArgumentParser()
    a.add_argument("dir", nargs="?", default=DEFAULT, type=Path)
    a.add_argument("--since", type=float, help="minutes")
    a.add_argument("--dump", type=int, help="command id")
    a.add_argument("--file", type=Path)
    a = a.parse_args()
    if a.file:
        return dump(a.file.read_bytes())
    if not a.dir.is_dir():
        sys.exit(f"no such dir: {a.dir}  (is 'log raw packets' on in Irminsul?)")
    cutoff = time.time() - a.since * 60 if a.since else 0
    g = defaultdict(list)
    for p in a.dir.glob("*.bin"):
        st = p.stat()
        if st.st_mtime >= cutoff:
            g[p.stem.rsplit("-", 1)[-1]].append((st.st_mtime, st.st_size, p))
    if a.dump is not None:
        files = sorted(g.get(str(a.dump), []))
        if not files: sys.exit("no files for that id")
        print(files[-1][2]); return dump(files[-1][2].read_bytes())
    fmt = lambda t: time.strftime("%H:%M:%S", time.localtime(t))
    print(f"{'cmd':>6} {'count':>6} {'bytes(min-max)':>16}  first -> last")
    for c, fs in sorted(g.items(), key=lambda kv: -len(kv[1])):
        sz = [s for _, s, _ in fs]
        print(f"{c:>6} {len(fs):>6} {min(sz):>7}-{max(sz):<8}  {fmt(min(fs)[0])} -> {fmt(max(fs)[0])}")


main()
