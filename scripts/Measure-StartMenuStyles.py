"""SAB-27 (S108): measures StartAllBack's Windows 7 and Plain8 style files (read only) into Pathweft's own code-drawn
styles, StartMenu/StartMenuStyleData.cs.

For each Start-menu part the menu draws, the part's properties (image count and layout, sizing and content margins,
colours, per-DPI glyph thresholds) are kept as numbers, and each of its images is measured column by column: every
pixel column becomes a few colour stops with straight lines between them (no pixel strays more than TOLERANCE from
its line), identical neighbouring columns once. StartMenuStyles draws the images from these stops.

Usage: python -I Measure-StartMenuStyles.py <StartAllBack Styles folder> <output .cs>
"""
import io, struct, sys
import pefile
from PIL import Image

TOLERANCE = 3
STYLES = [("Windows 7", "Windows 7.msstyles"), ("Plain8", "Plain8.msstyles")]
# the StartPanelPriv parts the menu draws (StartMenuSkin's ids) and the SearchBox parts
PANEL_PARTS = {2, 5, 6, 8, 9, 14, 15, 16, 18, 19, 20, 22, 23, 25, 28, 29, 36, 37}
SEARCH_PARTS = {1, 2, 3}
# Windows' TMT_ property ids
IMAGE_COUNT, MIN_DPI1, IMAGE_FILE, IMAGE_FILE1, SIZING, CONTENT, TEXT, FILL, LAYOUT, SIZING_TYPE = 2401, 2420, 3001, 3002, 3601, 3602, 3803, 3802, 4011, 4004


def resources(pe, tname):
    for t in pe.DIRECTORY_ENTRY_RESOURCE.entries:
        if (str(t.name) if t.name else t.id) == tname:
            for e in t.directory.entries:
                d = e.directory.entries[0].data.struct
                yield (str(e.name) if e.name else e.id), pe.get_data(d.OffsetToData, d.Size)


def fit(column):
    """The column's colour stops (index, rgba) with no pixel more than TOLERANCE from the line between its stops."""
    n = len(column)
    stops = [0]
    start = 0
    while start < n - 1:
        end = start + 1
        while end + 1 < n:
            a, b = column[start], column[end + 1]
            ok = True
            for i in range(start + 1, end + 1):
                t = (i - start) / (end + 1 - start)
                if any(abs(a[c] + (b[c] - a[c]) * t - column[i][c]) > TOLERANCE for c in range(4)):
                    ok = False
                    break
            if not ok:
                break
            end += 1
        stops.append(end)
        start = end
    return [(i, column[i]) for i in stops]


def measure(png):
    im = Image.open(io.BytesIO(png)).convert("RGBA")
    w, h = im.size
    px = im.load()
    runs = []  # [count, stops]
    for x in range(w):
        column = [px[x, y] for y in range(h)]
        # fully transparent pixels carry no colour
        column = [(0, 0, 0, 0) if p[3] == 0 else p for p in column]
        stops = fit(column)
        if runs and runs[-1][1] == stops:
            runs[-1][0] += 1
        else:
            runs.append([1, stops])
    data = []
    for count, stops in runs:
        data += [count, len(stops)]
        for y, (r, g, b, a) in stops:
            data += [y, (a << 24) | (r << 16) | (g << 8) | b]
    return w, h, data


def read(path):
    pe = pefile.PE(path, fast_load=True)
    pe.parse_data_directories(directories=[pefile.DIRECTORY_ENTRY["IMAGE_DIRECTORY_ENTRY_RESOURCE"]])
    classes = [c for c in dict(resources(pe, "CMAP"))["CMAP"].decode("utf-16-le").split("\0") if c]
    images = dict(resources(pe, "IMAGE"))
    v = dict(resources(pe, "VARIANT"))["NORMAL"]
    parts = {}
    o = 0
    while o + 32 <= len(v):
        name, typ, cls, part, state, short, _reserved, size = struct.unpack_from("<8i", v, o)
        o += 32
        data = b""
        if not short:
            data = v[o:o + size]
            o += size
            o += (-o) % 8
        if not 0 <= cls < len(classes) or state != 0:
            continue
        c = classes[cls]
        if not ((c.endswith("StartPanelPriv") and part in PANEL_PARTS) or (c == "SearchBox" and part in SEARCH_PARTS)):
            continue
        p = parts.setdefault((c, part), {"dpi": [0] * 7, "min": [0] * 7})
        num = struct.unpack_from("<i", data)[0] if len(data) >= 4 else 0
        if name == IMAGE_FILE and typ == 206: p["image"] = short
        elif IMAGE_FILE1 <= name < IMAGE_FILE1 + 7 and typ == 206: p["dpi"][name - IMAGE_FILE1] = short
        elif MIN_DPI1 <= name < MIN_DPI1 + 7: p["min"][name - MIN_DPI1] = num
        elif name == IMAGE_COUNT: p["count"] = num
        elif name == LAYOUT: p["layout"] = num
        elif name == SIZING_TYPE: p["sizingtype"] = num
        elif name in (SIZING, CONTENT) and typ == 205 and len(data) >= 16:
            p["sizing" if name == SIZING else "content"] = struct.unpack_from("<4i", data)
        elif name in (TEXT, FILL) and typ == 204:
            p["text" if name == TEXT else "fill"] = num & 0xFFFFFF
    used = {i for p in parts.values() for i in [p.get("image", 0)] + p["dpi"] if i}
    return parts, {i: measure(images[i]) for i in sorted(used) if i in images}


def cs_color(v):
    return "null" if v is None else f"0x{v:06X}"


def main():
    folder, out = sys.argv[1], sys.argv[2]
    lines = ["// Generated by scripts/Measure-StartMenuStyles.py from StartAllBack's Windows 7 and Plain8 style files (SAB-27);",
             "// measurements only: the parts' properties and each image's colour stops per pixel column. Do not edit by hand.",
             "namespace FileExplorer.StartMenu;", "", "internal static partial class StartMenuStyles", "{"]
    total_px = total_values = 0
    for style, file in STYLES:
        parts, images = read(f"{folder}/{file}")
        ident = style.replace(" ", "")
        lines.append(f"    static StyleData {ident}() => new(\"{style}\",")
        lines.append("    [")
        for (c, part), p in sorted(parts.items()):
            sizing = p.get("sizing"); content = p.get("content")
            m = lambda t: "null" if t is None else f"[{t[0]}, {t[1]}, {t[2]}, {t[3]}]"
            lines.append(f"        new(\"{c}\", {part}, {p.get('image', 0)}, [{', '.join(map(str, p['dpi']))}], [{', '.join(map(str, p['min']))}], "
                         f"{p.get('count', 0)}, {p.get('layout', -1)}, {p.get('sizingtype', -1)}, {m(sizing)}, {m(content)}, "
                         f"{cs_color(p.get('text'))}, {cs_color(p.get('fill'))}),")
        lines.append("    ],")
        lines.append("    new()")
        lines.append("    {")
        for i, (w, h, data) in images.items():
            total_px += w * h; total_values += len(data)
            body = ", ".join(f"0x{d:X}" if d > 0xFFFF else str(d) for d in data)
            lines.append(f"        [{i}] = new({w}, {h}, [{body}]),")
        lines.append("    });")
        lines.append("")
    lines[-1] = "}"
    with open(out, "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(lines) + "\n")
    print(f"pixels={total_px} values={total_values}")


if __name__ == "__main__":
    main()
