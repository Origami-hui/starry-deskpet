"""Reproduce the "black rim appears only while the pet is moving" report.

Drags the character in a continuous horizontal wave for a few seconds and grabs the real
desktop several times *during* the motion, then counts near-black pixels inside the window
region. A static shot is taken for reference: if the rim is a per-frame artefact the moving
shots will carry black pixels the static one does not.

Usage:  python probe_motion.py [-noredraw] [-fullclear] [-clipdiag]
Any argument starting with '-' is forwarded to the player.
"""
import ctypes
import math
import os
import subprocess
import sys
import threading
import time
from ctypes import wintypes as wt

from PIL import Image, ImageChops, ImageGrab
BASE = os.environ.get("PETDIR", r"E:/projects/Starry Desk Pet/Build")
SHOTS = os.path.join(BASE, "Shots")
EXE = os.path.join(BASE, "StarryDeskPet.exe")
LOG = os.path.join(BASE, "motion.log")
TAG = "m_" + "".join(a.lstrip("-") for a in sys.argv[1:] if a.startswith("-")) or "m_plain"

u = ctypes.windll.user32
g = ctypes.windll.gdi32
u.SetProcessDPIAware()


def hwnd():
    return u.FindWindowW("UnityWndClass", None)


def region():
    """Window-relative region box -> virtual-screen box."""
    h = hwnd()
    if not h:
        return None
    rgn = g.CreateRectRgn(0, 0, 0, 0)
    if not u.GetWindowRgn(h, rgn):
        g.DeleteObject(rgn)
        return None
    box = wt.RECT()
    g.GetRgnBox(rgn, ctypes.byref(box))
    g.DeleteObject(rgn)
    wr = wt.RECT()
    u.GetWindowRect(h, ctypes.byref(wr))
    if box.right - box.left < 40 or box.bottom - box.top < 40:
        return None
    return (wr.left + box.left, wr.top + box.top, wr.left + box.right, wr.top + box.bottom)


def grab(name):
    im = ImageGrab.grab(all_screens=True).convert("RGB")
    im.save(os.path.join(SHOTS, name))
    return im


def black_stats(im, box, thr=10):
    """Count near-black pixels inside `box` and return (count, bbox or None)."""
    x0, y0, x1, y1 = box
    x0 = max(0, x0); y0 = max(0, y0)
    x1 = min(im.size[0], x1); y1 = min(im.size[1], y1)
    if x1 - x0 < 4 or y1 - y0 < 4:
        return 0, None
    crop = im.crop((x0, y0, x1, y1)).convert("L")
    hist = crop.histogram()
    n = sum(hist[: thr + 1])
    if n == 0:
        return 0, None
    mask = crop.point(lambda v: 255 if v <= thr else 0)
    bb = mask.getbbox()
    return n, (x0 + bb[0], y0 + bb[1], x0 + bb[2], y0 + bb[3]) if bb else (n, None)


def pet_box(im, box):
    """Bounding box of the strongly coloured (character) pixels inside `box`."""
    x0, y0, x1, y1 = box
    x0 = max(0, x0); y0 = max(0, y0)
    x1 = min(im.size[0], x1); y1 = min(im.size[1], y1)
    hsv = im.crop((x0, y0, x1, y1)).convert("HSV")
    sat, val = hsv.split()[1], hsv.split()[2]
    mask = ImageChops.multiply(sat.point(lambda v: 255 if v > 60 else 0),
                               val.point(lambda v: 255 if v > 90 else 0))
    bb = mask.getbbox()
    if not bb:
        return None
    return (x0 + bb[0], y0 + bb[1], x0 + bb[2], y0 + bb[3])


def main():
    switches = [a for a in sys.argv[1:] if a.startswith("-")]
    if os.path.exists(LOG):
        os.remove(LOG)
    proc = subprocess.Popen([EXE, "-logFile", LOG] + switches, cwd=BASE)

    box = None
    for _ in range(120):
        time.sleep(0.25)
        box = region()
        if box:
            break
    if not box:
        print("no region; abort")
        proc.terminate()
        return

    print("region", box, "size", (box[2] - box[0], box[3] - box[1]))

    im = grab(TAG + "_static.png")
    n0, b0 = black_stats(im, box)
    pb = pet_box(im, box)
    print("static: black=%d bbox=%s pet=%s" % (n0, b0, pb))

    if not pb:
        print("pet not detected; abort")
        proc.terminate()
        return

    cx = (pb[0] + pb[2]) // 2
    cy = pb[1] + int((pb[3] - pb[1]) * 0.45)
    u.SetCursorPos(cx, cy)
    time.sleep(0.35)
    u.mouse_event(0x0002, 0, 0, 0, 0)          # left down
    time.sleep(0.25)

    start = region()
    stop = threading.Event()

    def wave():
        t0 = time.time()
        while not stop.is_set():
            t = time.time() - t0
            u.SetCursorPos(cx + int(120 * math.sin(t * 2 * math.pi * 1.1)),
                           cy + int(24 * math.sin(t * 1.4 * math.pi)))
            time.sleep(0.004)

    th = threading.Thread(target=wave, daemon=True)
    th.start()
    time.sleep(0.15)

    shots = []
    for i in range(8):
        shots.append((i, grab("%s_move%d.png" % (TAG, i)), region()))

    stop.set()
    th.join()
    time.sleep(0.5)
    u.mouse_event(0x0004, 0, 0, 0, 0)          # left up
    time.sleep(1.2)

    end = region()
    print("region start", start, "end", end)

    worst = 0
    for i, im, rb in shots:
        if rb is None:
            continue
        n, bb = black_stats(im, rb)
        worst = max(worst, n)
        print("  move%d: region=%s black=%d bbox=%s" % (i, (rb[2] - rb[0], rb[3] - rb[1]), n, bb))

    time.sleep(0.6)
    im = grab(TAG + "_settled.png")
    rb = region()
    n1, b1 = black_stats(im, rb)
    print("settled: black=%d bbox=%s" % (n1, b1))

    print("WORST_MOVING_BLACK=%d  STATIC=%d  SETTLED=%d" % (worst, n0, n1))
    time.sleep(0.4)
    proc.terminate()


if __name__ == "__main__":
    main()
