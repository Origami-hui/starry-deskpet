import math, re
from PIL import Image, ImageDraw

PATHS = {
    "Send":     "M21.2 3.4 L3.2 10.2 L10.4 13.4 L13.6 20.6 Z M21.2 3.4 L13.6 13.4",
    "Trash":    "M3.6 6.4 H20.4 M9 6.4 V4.2 H15 V6.4 M5.8 6.4 V19.8 H18.2 V6.4 M10.2 9.8 V16.6 M13.8 9.8 V16.6",
    "Pencil":   "M16.6 3.4 L20.6 7.4 L8.6 19.4 L3.4 20.6 L4.6 15.4 Z M13.8 6.2 L17.8 10.2",
    "Download": "M12 3.6 V15.4 M7.2 10.8 L12 15.6 L16.8 10.8 M4.6 20.2 H19.4",
    "Plus":     "M12 4.4 V19.6 M4.4 12 H19.6",
    "List":     "M4.2 6.8 H19.8 M4.2 12 H19.8 M4.2 17.2 H19.8",
    "Close":    "M6.4 6.4 L17.6 17.6 M17.6 6.4 L6.4 17.6",
}
STROKE = 2.0

def parse(d):
    subs, cur, p, start = [], [], (0, 0), (0, 0)
    toks = re.findall(r"[MLHVZmlhvz]|-?\d*\.?\d+", d)
    i, cmd = 0, None
    while i < len(toks):
        t = toks[i]
        if t.isalpha():
            cmd = t; i += 1
            if cmd in "Zz":
                if len(cur) > 1:
                    cur.append(start); subs.append(cur)
                cur = []
                p = start
            continue
        rel = cmd.islower()
        c = cmd.upper()
        if c == "M":
            x, y = float(toks[i]), float(toks[i+1]); i += 2
            p = (p[0]+x, p[1]+y) if rel else (x, y)
            start = p
            if len(cur) > 1:
                subs.append(cur)
            cur = [p]; cmd = "l" if rel else "L"
        elif c == "L":
            x, y = float(toks[i]), float(toks[i+1]); i += 2
            p = (p[0]+x, p[1]+y) if rel else (x, y)
            cur.append(p)
        elif c == "H":
            x = float(toks[i]); i += 1
            p = (p[0]+x if rel else x, p[1]); cur.append(p)
        elif c == "V":
            y = float(toks[i]); i += 1
            p = (p[0], p[1]+y if rel else y); cur.append(p)
        else:
            raise SystemExit("unexpected " + c)
    if len(cur) > 1:
        subs.append(cur)
    return subs

def render(d, px=96, ss=4, color=(60, 60, 68)):
    H = px * ss
    img = Image.new("L", (H, H), 0)
    dr = ImageDraw.Draw(img)
    s = H / 24.0
    w = max(1, int(round(STROKE * s)))
    for sub in parse(d):
        pts = [(x * s, y * s) for x, y in sub]
        dr.line(pts, fill=255, width=w, joint="curve")
        r = w / 2.0
        for (x, y) in pts:                       # round caps / joins
            dr.ellipse([x - r, y - r, x + r, y + r], fill=255)
    small = img.resize((px, px), Image.LANCZOS)
    out = Image.new("RGBA", (px, px), (255, 255, 255, 255))
    mask = small
    fg = Image.new("RGBA", (px, px), color + (255,))
    out = Image.composite(fg, out, mask)
    return out

if __name__ == "__main__":
    cell = 96
    sheet = Image.new("RGBA", (cell * len(PATHS), cell + 40), (255, 255, 255, 255))
    d2 = ImageDraw.Draw(sheet)
    for k, (name, p) in enumerate(PATHS.items()):
        sheet.paste(render(p, cell), (k * cell, 0))
        d2.text((k * cell + 8, cell + 12), name, fill=(0, 0, 0, 255))
    sheet.save("E:/projects/Starry Desk Pet/Build/icon_preview.png")
    # small-size proof: what the 16-20px UI actually sees
    small = Image.new("RGBA", (40 * len(PATHS), 40), (255, 255, 255, 255))
    for k, (name, p) in enumerate(PATHS.items()):
        small.paste(render(p, 18), (k * 40 + 11, 11))
    small.resize((40 * len(PATHS) * 4, 160), Image.NEAREST).save(
        "E:/projects/Starry Desk Pet/Build/icon_preview_small.png")
    print("ok")
