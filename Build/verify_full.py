"""Verify the full-desktop (single window) build against a real desktop screenshot.

The window is now one borderless topmost surface covering the whole virtual desktop, so the
checks are: (1) window rect == client rect == desktop, i.e. no caption/frame anywhere, (2) the
character sits exactly on its saved rectangle, (3) nothing black or cut at the pet edges, (4) the
card is fully visible and the pet is still grabbable beside it.
"""
import ctypes
import ctypes.wintypes as wt
import json
import math
import os
import subprocess
import sys
import time

from PIL import Image, ImageGrab

ctypes.windll.shcore.SetProcessDpiAwareness(2)
u = ctypes.windll.user32

BASE = os.environ.get("PETDIR", r"E:/projects/Starry Desk Pet/Build")
EXE = os.path.join(BASE, "StarryDeskPet.exe")
SHOTS = r"E:/projects/Starry Desk Pet/Build/Shots"
CFG = os.path.join(os.environ.get("LOCALAPPDATA", "") + "Low", "DefaultCompany",
                   "Starry Desk Pet", "pet-config.json")

PANEL = "--panel" in sys.argv
DRAG = "--drag" in sys.argv
TAG = "full_panel" if PANEL else ("full_drag" if DRAG else "full_closed")
LOG = os.path.join(BASE, TAG + ".log")
if os.path.exists(LOG):
    os.remove(LOG)


def cfg_pet():
    d = json.load(open(CFG, encoding="utf-8-sig"))
    return (int(d["windowX"]), int(d["windowY"]), int(d["windowWidth"]), int(d["windowHeight"]))


def hwnd():
    return u.FindWindowW("UnityWndClass", None)


def window_rects():
    h = hwnd()
    wr, cr = wt.RECT(), wt.RECT()
    u.GetWindowRect(h, ctypes.byref(wr))
    u.GetClientRect(h, ctypes.byref(cr))
    pt = wt.POINT(0, 0)
    u.ClientToScreen(h, ctypes.byref(pt))
    return (wr.left, wr.top, wr.right - wr.left, wr.bottom - wr.top,
            cr.right, cr.bottom, pt.x, pt.y)


def style_flags():
    h = hwnd()
    style = u.GetWindowLongW(h, -16) & 0xFFFFFFFF
    ex = u.GetWindowLongW(h, -20) & 0xFFFFFFFF
    return style, ex


def shot(name, box=None):
    im = ImageGrab.grab(all_screens=True).convert("RGB")
    if box:
        im = im.crop(box)
    path = os.path.join(SHOTS, name)
    im.save(path)
    return im


def black_edges(im, label, band=6):
    """Count near-black pixels along a thin band inside each edge of the crop."""
    px = im.load()
    w, h = im.size
    counts = {}
    counts["top"] = sum(1 for y in range(band) for x in range(w) if max(px[x, y]) <= 12)
    counts["bottom"] = sum(1 for y in range(h - band, h) for x in range(w) if max(px[x, y]) <= 12)
    counts["left"] = sum(1 for x in range(band) for y in range(h) if max(px[x, y]) <= 12)
    counts["right"] = sum(1 for x in range(w - band, w) for y in range(h) if max(px[x, y]) <= 12)
    print("  %s black px / total: %s" % (label, {k: "%d/%d" % (v, len(range(band)) * (w if k in ("top", "bottom") else h))
                                                 for k, v in counts.items()}))
    return counts


def region_empty_check(delay=3.0):
    """The old build clipped the window; make sure no region is applied now."""
    h = hwnd()
    g = ctypes.windll.gdi32
    rgn = g.CreateRectRgn(0, 0, 0, 0)
    kind = u.GetWindowRgn(h, rgn)
    g.DeleteObject(rgn)
    return kind


def main():
    args = [EXE, "-logFile", LOG, "-popupwindow"]
    if PANEL:
        args.append("-showpanel")
    proc = subprocess.Popen(args, cwd=BASE)
    try:
        for _ in range(40):
            if hwnd():
                break
            time.sleep(0.5)

        for _ in range(60):
            if "full-desktop host" in open(LOG, encoding="utf-8", errors="ignore").read():
                break
            time.sleep(0.5)
        time.sleep(4.0 if PANEL else 6.0)

        x, y, w, h = cfg_pet()
        print("saved pet", (x, y, w, h))

        wr = window_rects()
        sw, sh = u.GetSystemMetrics(78), u.GetSystemMetrics(79)
        print("window(left,top,w,h) client(w,h) clientOrigin:", wr)
        print("desktop:", (sw, sh), "| region kind:", region_empty_check(), "(0 = none)")
        style, ex = style_flags()
        print("style=0x%08X popup=%s caption=%s thick=%s | ex=0x%08X layered=%s" %
              (style, bool(style & 0x80000000), bool(style & 0x00C00000),
               bool(style & 0x00040000), ex, bool(ex & 0x00080000)))

        box = (max(0, x - 16), max(0, y - 16), min(sw, x + w + 16), min(sh, y + h + 16))
        im = shot(TAG + ".png", box)
        black_edges(im, "pet")

        if PANEL:
            b2 = (max(0, x - 430), max(0, y - 40), min(sw, x + w + 460), min(sh, y + h + 60))
            shot(TAG + "_panelarea.png", b2)

        if DRAG:
            # A quick horizontal flick: the region/clip artefacts only ever appeared in motion.
            cx = x + w // 2
            cy = y + int(h * 0.55)
            u.SetCursorPos(cx, cy)
            time.sleep(0.4)
            u.mouse_event(0x0002, 0, 0, 0, 0)
            time.sleep(0.25)
            for i in range(1, 9):
                u.SetCursorPos(cx + i * 18, cy)
                time.sleep(0.03)
            shot(TAG + "_moving.png", (max(0, x - 60), max(0, y - 40), min(sw, x + w + 200), min(sh, y + h + 60)))
            for i in range(9, 14):
                u.SetCursorPos(cx + i * 18, cy)
                time.sleep(0.03)
            time.sleep(0.4)
            u.mouse_event(0x0004, 0, 0, 0, 0)
            time.sleep(0.8)
            shot(TAG + "_settled.png", (max(0, x - 60), max(0, y - 40), min(sw, x + w + 200), min(sh, y + h + 60)))
        print("screenshots ->", SHOTS)
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=8)
        except Exception:
            proc.kill()


if __name__ == "__main__":
    main()
