#!/usr/bin/env python3
"""Build Pathweft's offline Network view data (vendor/NetworkData).

Inputs are downloaded files (see vendor/NetworkData/SOURCES.md); nothing is fetched here.
Standard library only. Run with `python -I`.

Outputs (in --out):
  ip-country.bin.gz   PWGEO1 IPv4/IPv6 -> country table (DB-IP Lite)
  countries.tsv.gz    CC\tlabelX\tlabelY\tWPF path (Natural Earth 1:50m, Miller projection)
  flags.zip           stored <cc>.png flag icons (famfamfam, ISO 3166-1 alpha-2 only)
  oui.tsv.gz          PREFIX\tVendor (IEEE MA-L/MA-M/MA-S), brands from vendor-brands.tsv
"""
import argparse
import csv
import gzip
import io
import ipaddress
import json
import math
import os
import random
import re
import struct
import tarfile
import zipfile

NONE = 0xFFFF

# ISO 3166-1 alpha-2 officially assigned codes (249).
ISO_A2 = set("""
AD AE AF AG AI AL AM AO AQ AR AS AT AU AW AX AZ BA BB BD BE BF BG BH BI BJ BL BM BN BO BQ BR BS BT BV BW BY BZ
CA CC CD CF CG CH CI CK CL CM CN CO CR CU CV CW CX CY CZ DE DJ DK DM DO DZ EC EE EG EH ER ES ET FI FJ FK FM FO FR
GA GB GD GE GF GG GH GI GL GM GN GP GQ GR GS GT GU GW GY HK HM HN HR HT HU ID IE IL IM IN IO IQ IR IS IT JE JM JO
JP KE KG KH KI KM KN KP KR KW KY KZ LA LB LC LI LK LR LS LT LU LV LY MA MC MD ME MF MG MH MK ML MM MN MO MP MQ MR
MS MT MU MV MW MX MY MZ NA NC NE NF NG NI NL NO NP NR NU NZ OM PA PE PF PG PH PK PL PM PN PR PS PT PW PY QA RE RO
RS RU RW SA SB SC SD SE SG SH SI SJ SK SL SM SN SO SR SS ST SV SX SY SZ TC TD TF TG TH TJ TK TL TM TN TO TR TT TV
TW TZ UA UG UM US UY UZ VA VC VE VG VI VN VU WF WS YE YT ZA ZM ZW
""".split())
assert len(ISO_A2) == 249


def write_gz(path, data):
    # mtime=0 keeps the output byte-reproducible
    with open(path, "wb") as raw, gzip.GzipFile(fileobj=raw, mode="wb", mtime=0, filename="") as gz:
        gz.write(data)


# ---------------------------------------------------------------- IP -> country
def build_ip(dbip_path, out_path, spot):
    v4, v6 = [], []
    with gzip.open(dbip_path, "rt", encoding="ascii", newline="") as f:
        for row in csv.reader(f):
            if len(row) < 3:
                continue
            a, b = ipaddress.ip_address(row[0]), ipaddress.ip_address(row[1])
            cc = row[2].strip().upper()
            if cc == "ZZ" or not re.fullmatch(r"[A-Z]{2}", cc):
                cc = None
            (v4 if a.version == 4 else v6).append((int(a), int(b), cc))
    codes = sorted({cc for lst in (v4, v6) for _, _, cc in lst if cc})
    index = {cc: i for i, cc in enumerate(codes)}

    def table(rows, bits):
        rows.sort()
        out, nxt = [], 0  # nxt = first address not yet covered
        for a, b, cc in rows:
            if a > nxt:
                out.append((nxt, NONE))
            if a < nxt:  # overlap: trim
                a = nxt
                if a > b:
                    continue
            out.append((a, index[cc] if cc else NONE))
            nxt = b + 1
        if nxt < (1 << bits):
            out.append((nxt, NONE))
        return out

    def merge(recs):
        res = []
        for s, i in recs:
            if res and res[-1][1] == i:
                continue
            res.append((s, i))
        return res

    t4 = merge(table(v4, 32))
    t6raw = table(v6, 128)
    t6, seen = [], set()
    for s, i in t6raw:
        k = s >> 64
        if k in seen:
            continue  # collapsed to an existing /64: keep the first
        seen.add(k)
        t6.append((k, i))
    t6 = merge(t6)
    assert t4[0][0] == 0 and t6[0][0] == 0

    buf = io.BytesIO()
    buf.write(b"PWGEO1\0\0")
    buf.write(struct.pack("<IIH", len(t4), len(t6), len(codes)))
    for cc in codes:
        buf.write(cc.encode("ascii"))
    for s, i in t4:
        buf.write(struct.pack("<IH", s, i))
    for s, i in t6:
        buf.write(struct.pack("<QH", s, i))
    write_gz(out_path, buf.getvalue())
    print(f"ip-country: {len(codes)} countries, {len(t4)} IPv4 records (from {len(v4)} ranges), "
          f"{len(t6)} IPv6 records (from {len(v6)} ranges)")

    import bisect
    k4, k6 = [s for s, _ in t4], [s for s, _ in t6]
    for addr in spot:
        ip = ipaddress.ip_address(addr)
        if ip.version == 4:
            i = t4[bisect.bisect_right(k4, int(ip)) - 1][1]
        else:
            i = t6[bisect.bisect_right(k6, int(ip) >> 64) - 1][1]
        print(f"  spot {addr} -> {codes[i] if i != NONE else '(none)'}")


# ---------------------------------------------------------------- map
W = 1000.0
K = W / (2 * math.pi)
LAT_TOP, LAT_BOTTOM = 84.0, -60.0


def miller(lat):
    phi = math.radians(lat)
    return 1.25 * math.log(math.tan(math.pi / 4 + 0.4 * phi))


Y_TOP = miller(LAT_TOP)


def project(lon, lat):
    lat = min(LAT_TOP, max(LAT_BOTTOM, lat))
    return ((lon + 180.0) / 360.0 * W, K * (Y_TOP - miller(lat)))


def area(r):
    s = 0.0
    for i in range(len(r) - 1):
        s += r[i][0] * r[i + 1][1] - r[i + 1][0] * r[i][1]
    return abs(s) / 2


def seg_dist(p, a, b):
    dx, dy = b[0] - a[0], b[1] - a[1]
    if dx == 0 and dy == 0:
        return math.hypot(p[0] - a[0], p[1] - a[1])
    t = max(0.0, min(1.0, ((p[0] - a[0]) * dx + (p[1] - a[1]) * dy) / (dx * dx + dy * dy)))
    return math.hypot(p[0] - a[0] - t * dx, p[1] - a[1] - t * dy)


def dp(pts, eps):
    keep = [False] * len(pts)
    keep[0] = keep[-1] = True
    stack = [(0, len(pts) - 1)]
    while stack:
        i, j = stack.pop()
        best, bi = -1.0, -1
        for k in range(i + 1, j):
            d = seg_dist(pts[k], pts[i], pts[j])
            if d > best:
                best, bi = d, k
        if best > eps:
            keep[bi] = True
            stack += [(i, bi), (bi, j)]
    return [p for p, k in zip(pts, keep) if k]


def simplify_ring(r, eps):
    # closed ring (first == last); split at the farthest point so DP has a real baseline
    if len(r) < 4:
        return r
    far = max(range(len(r)), key=lambda k: (r[k][0] - r[0][0]) ** 2 + (r[k][1] - r[0][1]) ** 2)
    a = dp(r[: far + 1], eps)
    b = dp(r[far:], eps)
    return a[:-1] + b


def unwrap_antimeridian(ring):
    """Keep every ring within one hemisphere of longitudes: if a ring jumps across +-180,
    shift its western half by 360 and clip to the map, which for Natural Earth data does not occur
    (NE already splits at the antimeridian); kept as a guard."""
    lons = [p[0] for p in ring]
    if max(lons) - min(lons) <= 180:
        return [ring]
    shifted = [(lon + 360 if lon < 0 else lon, lat) for lon, lat in ring]
    east = [(min(lon, 180.0), lat) for lon, lat in shifted]
    west = [(max(lon - 360, -180.0), lat) for lon, lat in shifted]
    return [east, west]


def fmt(v):
    s = f"{v:.1f}"
    return "0.0" if s == "-0.0" else s


def build_map(ne_path, out_path, eps=0.3, min_area=0.5):
    with open(ne_path, "r", encoding="utf-8") as f:
        gj = json.load(f)
    countries = {}  # cc -> {"rings": [(outer, [holes])], "label": (x, y, area)}
    for feat in gj["features"]:
        p = feat["properties"]
        cc = p.get("ISO_A2_EH")
        if not cc or cc == "-99":
            cc = p.get("ISO_A2")
        if not cc or cc == "-99" or cc == "AQ":
            continue
        g = feat["geometry"]
        polys = g["coordinates"] if g["type"] == "MultiPolygon" else [g["coordinates"]]
        c = countries.setdefault(cc, {"polys": [], "label": None})
        fa = 0.0
        for poly in polys:
            proj = []
            for ring in poly:
                for part in unwrap_antimeridian(ring):
                    proj.append([project(lon, lat) for lon, lat in part])
            outer, holes = proj[0], proj[1:]
            fa += area(outer)
            c["polys"].append((outer, holes))
        lx, ly = project(p["LABEL_X"], p["LABEL_Y"])
        if c["label"] is None or fa > c["label"][2]:
            c["label"] = (lx, ly, fa)

    lines, stats = [], {}
    for cc in sorted(countries):
        c = countries[cc]
        largest = max(c["polys"], key=lambda ph: area(ph[0]))[0]
        figs = []
        for outer, holes in c["polys"]:
            so = simplify_ring(outer, eps)
            ok = len(so) >= 4 and area(so) >= min_area
            if not ok and outer is largest:
                so = so if len(so) >= 4 else outer
                ok = True
            if not ok:
                continue
            figs.append(so)
            for h in holes:
                sh = simplify_ring(h, eps)
                if len(sh) >= 4 and area(sh) >= min_area:
                    figs.append(sh)
        parts = []
        xs, ys = [], []
        for r in figs:
            pts = r[:-1] if r[0] == r[-1] else r
            xs += [q[0] for q in pts]
            ys += [q[1] for q in pts]
            parts.append("M " + fmt(pts[0][0]) + "," + fmt(pts[0][1]) + " L "
                         + " ".join(fmt(x) + "," + fmt(y) for x, y in pts[1:]) + " Z")
            wide = max(q[0] for q in pts) - min(q[0] for q in pts)
            assert wide <= W / 2, f"{cc} ring spans {wide}"
        lx, ly, _ = c["label"]
        lines.append(f"{cc}\t{fmt(lx)}\t{fmt(ly)}\t{' '.join(parts)}")
        stats[cc] = (min(xs), min(ys), max(xs), max(ys), len(figs))
    data = ("\n".join(lines) + "\n").encode("utf-8")
    write_gz(out_path, data)
    height = K * (Y_TOP - miller(LAT_BOTTOM))
    print(f"countries: {len(lines)} countries, map 1000 x {height:.1f}, "
          f"{len(data)} bytes raw, {os.path.getsize(out_path)} bytes gz")
    for cc in ("ES", "MT", "SG", "LU", "US", "RU", "FJ"):
        if cc in stats:
            b = stats[cc]
            print(f"  {cc}: bounds x {b[0]:.1f}..{b[2]:.1f} y {b[1]:.1f}..{b[3]:.1f}, {b[4]} figures")
        else:
            print(f"  {cc}: MISSING")


# ---------------------------------------------------------------- flags
def build_flags(tgz_path, out_path, exclude):
    entries = {}
    with tarfile.open(tgz_path, "r:gz") as t:
        for m in t.getmembers():
            mt = re.fullmatch(r"package/dist/png/([a-z]{2})\.png", m.name)
            if not mt or not m.isfile():
                continue
            cc = mt.group(1)
            if cc.upper() not in ISO_A2 or cc in exclude:
                continue
            data = t.extractfile(m).read()
            assert data[:8] == b"\x89PNG\r\n\x1a\n", m.name
            entries[cc] = data
    with zipfile.ZipFile(out_path, "w", compression=zipfile.ZIP_STORED) as z:
        for cc in sorted(entries):
            zi = zipfile.ZipInfo(f"{cc}.png", date_time=(1980, 1, 1, 0, 0, 0))
            z.writestr(zi, entries[cc])
    w, h = struct.unpack(">II", entries["es"][16:24])
    print(f"flags: {len(entries)} PNGs ({w}x{h} for es), {os.path.getsize(out_path)} bytes")


# ---------------------------------------------------------------- OUI
LEGAL = [
    r"co\.?\s*,?\s*ltd\.?", r"company\s+limited", r"limited", r"ltd\.?", r"incorporated", r"inc\.?",
    r"corporation", r"corp\.?", r"company", r"l\.?l\.?c\.?", r"gmbh(\s*&\s*co\.?\s*kg)?", r"ag",
    r"s\.?\s?a\.?", r"s\.p\.a\.?", r"b\.?v\.?", r"n\.v\.?", r"pvt\.?", r"pty", r"plc", r"oy", r"ab", r"a/s",
    r"kg", r"se", r"sas", r"s\.l\.?", r"sdn\.?\s*bhd\.?", r"pte\.?", r"k\.k\.?", r"co\.?",
]
LEGAL_RE = re.compile(r"(?:[\s,.\-]+|^)(?:" + "|".join(LEGAL) + r")[\s,.]*$", re.I)


def titlecase_caps(word):
    letters = [ch for ch in word if ch.isalpha()]
    if len(letters) > 4 and all(ch.isupper() for ch in letters):
        out, start = [], True
        for ch in word:
            out.append((ch.upper() if start else ch.lower()) if ch.isalpha() else ch)
            start = not ch.isalpha() and ch not in "'"
        return "".join(out)
    return word


def clean_name(raw):
    s = re.sub(r"\s+", " ", raw).strip()
    for _ in range(6):
        t = LEGAL_RE.sub("", s).strip(" ,.-&")
        if t == s or not t:
            break
        s = t
    s = s.strip(" ,.-")
    return " ".join(titlecase_caps(w) for w in s.split(" "))


def load_brands(path):
    rules = []
    with open(path, "r", encoding="utf-8") as f:
        for ln in f:
            ln = ln.rstrip("\r\n")
            if not ln or ln.startswith("#"):
                continue
            pat, brand = ln.split("\t")
            rules.append((re.compile(pat, re.I), brand))
    return rules


def vendor(raw, rules):
    raw = re.sub(r"\s+", " ", raw).strip()
    cleaned = clean_name(raw)
    for rx, brand in rules:
        if rx.match(raw) or rx.match(cleaned):
            return brand
    return cleaned or raw


def build_oui(paths, brands_path, out_path, examples):
    rules = load_brands(brands_path)
    digits = {"MA-L": 6, "MA-M": 7, "MA-S": 9}
    recs, raws = {}, {}
    for path in paths:
        with open(path, "r", encoding="utf-8", newline="") as f:
            for row in csv.DictReader(f):
                reg, a, org = row["Registry"], row["Assignment"].strip().upper(), row["Organization Name"]
                if reg not in digits or not re.fullmatch(r"[0-9A-F]{%d}" % digits[reg], a):
                    continue
                if not org or org.strip().lower() == "private":
                    continue
                recs[a] = vendor(org, rules)
                raws[a] = org.strip()
    lines = [f"{k}\t{recs[k]}" for k in sorted(recs)]
    write_gz(out_path, ("\n".join(lines) + "\n").encode("utf-8"))
    print(f"oui: {len(lines)} prefixes, {len(set(recs.values()))} distinct vendors, "
          f"{os.path.getsize(out_path)} bytes gz")
    rnd = random.Random(125)
    print("  random samples (raw -> vendor):")
    for k in rnd.sample(sorted(recs), 40):
        print(f"    {k}  {raws[k]!r} -> {recs[k]!r}")
    print("  named examples:")
    for ex in examples:
        print(f"    {ex!r} -> {vendor(ex, rules)!r}")
    for rx in ("SEI Robotics", "Gopod", "GL Technologies"):
        hit = next((k for k in sorted(recs) if raws[k].lower().startswith(rx.lower())), None)
        if hit:
            print(f"    [{hit}] {raws[hit]!r} -> {recs[hit]!r}")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dbip", required=True)
    ap.add_argument("--ne", required=True)
    ap.add_argument("--flags", required=True, help="famfamfam-flags npm .tgz")
    ap.add_argument("--oui", required=True, nargs="+", help="IEEE oui.csv mam.csv oui36.csv")
    ap.add_argument("--out", required=True)
    a = ap.parse_args()
    os.makedirs(a.out, exist_ok=True)
    build_ip(a.dbip, os.path.join(a.out, "ip-country.bin.gz"),
             ["8.8.8.8", "1.1.1.1", "2001:4860:4860::8888"])
    build_map(a.ne, os.path.join(a.out, "countries.tsv.gz"))
    # gg.png is CC BY 2.5 (Silk companion), not public domain: excluded
    build_flags(a.flags, os.path.join(a.out, "flags.zip"), exclude={"gg"})
    build_oui(a.oui, os.path.join(a.out, "vendor-brands.tsv"), os.path.join(a.out, "oui.tsv.gz"), [
        "Seiko Epson Corporation", "ASUSTek COMPUTER INC.", "zte corporation", "HP Inc.",
        "Hewlett Packard", "Hewlett-Packard Company", "Samsung Electronics Co.,Ltd",
        "Hon Hai Precision Ind. Co.,Ltd.", "Murata Manufacturing Co., Ltd.", "AzureWave Technology Inc.",
        "Liteon Technology Corporation", "Intel Corporate", "Apple, Inc.", "Google, Inc.",
        "Amazon Technologies Inc.", "SEI Robotics", "Gopod Group Limited",
        "GL Technologies (Hong Kong) Limited",
    ])


if __name__ == "__main__":
    main()
