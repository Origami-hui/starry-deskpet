"""Black-rim-during-motion probe, measured against a clean white backdrop.

Paints the virtual screen white (topmost, created before the pet so the pet stacks above it),
launches the pet, locates the character by colour saturation, then drags it in two ways:

  * a smooth wave (what a normal drag looks like)
  * square jumps of ~120px every ~30ms (a hard flick: ~40px of motion per rendered frame)

and grabs the real desktop several times during each phase. Any pure-black pixel near the
window-region border is the reported rim; the character's own dark pixels are excluded by
measuring only a band along the region edge.

Usage:  python probe_motion2.py [-noredraw] [-fullclear] [-clipdiag]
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
LOG = os.path.join(BASE, "motion2.log")
TAG = "q_" + ("".join(a.lstrip("-") for a in sys.argv[1:] if a.startswith("-")) or "plain")

ctypes.windll.shcore.SetProcessDpiAwareness(2)
u = ctypes.windll.user32
g = ctypes.windll.gdi32

VX, VY = u.GetSystemMetrics(76), u.GetSystemMetrics(77)
VW, VH = u.GetSystemMetrics(78), u.GetSystemMetrics(79)
print("virtual screen", (VX, VY, VW, VH))

WNDPROC = ctypes.WINFUNCTYPE(ctypes.c_ssize_t, wt.HWND, wt.UINT, wt.WPARAM, wt.LPARAM)


def _proc(h, m, w, l):
    u.DefWindowProcW(h, m, wt.WPARAM(w), wt.LPARAM(l))
    return 0


PROC = WNDPROC(_proc)


class W(ctypes.Structure):
    _fields_ = [("cbSize", wt.UINT), ("style", wt.UINT), ("lpfnWndProc", WNDPROC),
                ("cbClsExtra", ctypes.c_int), ("cbWndExtra", ctypes.c_int),
                ("hInstance", wt.HINSTANCE), ("hIcon", wt.HICON), ("hCursor", wt.HANDLE),
                ("hbrBackground", wt.HBRUSH), ("lpszMenuName", wt.LPCWSTR),
                ("lpszClassName", wt.LPCWSTR), ("hIconSm", wt.HICON)]


def make_white_backdrop():
    hinst = ctypes.windll.kernel32.GetModuleHandleW(None)
    cls = W()
    cls.cbSize = ctypes.sizeof(W)
    cls.lpfnWndProc = PROC
    cls.hInstance = hinst
    cls.lpszClassName = "PetProbeWhite"
    cls.hbrBackground = g.CreateSolidBrush(0xFFFFFF)
    u.RegisterClassExW(ctypes.byref(cls))
    hwnd = u.CreateWindowExW(0, "PetProbeWhite", "w",
                             0x80000000 | 0x10000000 | 0x8, VX, VY, VW, VH,
                             None, None, hinst, None)
    u.SetWindowPos(hwnd, ctypes.c_void_p(-1), VX, VY, VW, VH, 0x0010 | 0x0040)
    u.ShowWindow(hwnd, 5)
    u.UpdateWindow(hwnd)
    hdc = u.GetDC(hwnd)
    rect = wt.RECT(0, 0, VW, VH)
    u.FillRect(hdc, ctypes.byref(rect), g.CreateSolidBrush(0xFFFFFF))
    u.ReleaseDC(hwnd, hdc)
    return hwnd


def region():
    h = u.FindWindowW("UnityWndClass", None)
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


def band_black(im, box, band=6, thr=14):
    """Near-black pixels inside a `band`-wide frame along the region edge (no bottom strip)."""
    x0, y0, x1, y1 = box
    x0 = max(0, x0); y0 = max(0, y0)
    x1 = min(im.size[0], x1); y1 = min(im.size[1], y1) - 40
    if x1 - x0 < 12 or y1 - y0 < 12:
        return 0, None, 0
    crop = im.crop((x0, y0, x1, y1))
    w, h = crop.size
    l = crop.convert("L")
    mask = l.point(lambda v: 255 if v <= thr else 0)
    # keep only the frame band
    inner = Image.new("L", (w, h), 0)
    inner.paste(255, (band, band, w - band, h - band))
    frame = ImageChops.invert(inner)
    edge = ImageChops.multiply(mask, frame)
    bb = edge.getbbox()
    total = sum(mask.histogram()[1:])          # every near-black pixel in the crop
    if not bb:
        return 0, None, total
    return int(sum(edge.histogram()[1:])), (x0 + bb[0], y0 + bb[1], x0 + bb[2], y0 + bb[3]), total


def char_box(im, box):
    """Character silhouette: strongly coloured pixels (the backdrop is neutral white)."""
    x0, y0, x1, y1 = box
    crop = im.crop((x0, y0, x1, y1))
    hsv = crop.convert("HSV")
    sat, val = hsv.split()[1], hsv.split()[2]
    mask = ImageChops.multiply(sat.point(lambda v: 255 if v > 70 else 0),
                               val.point(lambda v: 255 if v > 70 else 0))
    bb = mask.getbbox()
    if not bb:
        return None
    return (x0 + bb[0], y0 + bb[1], x0 + bb[2], y0 + bb[3])


def main():
    switches = [a for a in sys.argv[1:] if a.startswith("-")]
    backdrop = make_white_backdrop()
    time.sleep(0.5)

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
        proc.terminate(); u.DestroyWindow(backdrop)
        return
    time.sleep(2.5)

    box = region()
    im = grab(TAG + "_static.png")
    cb = char_box(im, box)
    n0, e0, t0 = band_black(im, box)
    print("region %s size %dx%d" % (box, box[2] - box[0], box[3] - box[1]))
    print("static: edge_black=%d %s all_black=%d char=%s" % (n0, e0, t0, cb))
    if not cb:
        print("character not found on the backdrop; abort")
        proc.terminate(); u.DestroyWindow(backdrop)
        return

    bw = cb[2] - cb[0]
    bh = cb[3] - cb[1]
    mid = (cb[0] + cb[2]) // 2
    cand = [(mid, cb[1] + int(bh * f)) for f in (0.55, 0.65, 0.45, 0.72)]
    cand += [(mid + int(bw * dx), cb[1] + int(bh * f))
             for dx in (-0.18, 0.18, 0) for f in (0.6, 0.7)]
    rmid = (box[0] + box[2]) // 2
    cand += [(rmid, box[3] - int((box[3] - box[1]) * f)) for f in (0.22, 0.3, 0.38)]

    grabbed = False
    for cx, cy in cand:
        u.SetCursorPos(cx, cy)
        time.sleep(0.28)
        r0 = region()
        u.mouse_event(0x0002, 0, 0, 0, 0)     # left down
        time.sleep(0.2)
        u.SetCursorPos(cx + 26, cy)
        time.sleep(0.28)
        r1 = region()
        if r0 and r1 and (abs(r1[0] - r0[0]) + abs(r1[1] - r0[1]) > 8):
            grabbed = True
            print("grab at", (cx, cy), "->", r1)
            break
        u.mouse_event(0x0004, 0, 0, 0, 0)     # left up, try next point
        time.sleep(0.25)
    if not grabbed:
        print("could not grab the character; abort")
        proc.terminate(); u.DestroyWindow(backdrop)
        return
    cx += 26

    before = region()
    stop = threading.Event()
    phase = {"mode": "wave"}
    t0m = time.time()

    def mover():
        while not stop.is_set():
            t = time.time() - t0m
            if phase["mode"] == "wave":
                u.SetCursorPos(cx + int(150 * math.sin(t * 2.2 * math.pi)),
                               cy + int(26 * math.sin(t * 1.4 * math.pi)))
            else:                                  # square jumps: a hard flick
                j = int((t * 30) % 2)
                u.SetCursorPos(cx + (120 if j else -120), cy)
            time.sleep(0.004)

    th = threading.Thread(target=mover, daemon=True)
    th.start()
    time.sleep(0.3)

    shots = []
    for i in range(6):
        shots.append(("wave%d" % i, grab("%s_wave%d.png" % (TAG, i)), region()))
    phase["mode"] = "flick"
    time.sleep(0.2)
    for i in range(6):
        shots.append(("flick%d" % i, grab("%s_flick%d.png" % (TAG, i)), region()))

    stop.set()
    th.join()
    time.sleep(0.6)
    u.mouse_event(0x0004, 0, 0, 0, 0)      # left up
    time.sleep(1.5)

    after = region()
    moved = None if not (before and after) else (after[0] - before[0], after[1] - before[1])
    print("region before", before, "after", after, "delta", moved)

    worst = 0
    for name, im, rb in shots:
        if rb is None:
            continue
        n, bb, total = band_black(im, rb)
        worst = max(worst, n)
        print("  %-8s region=%dx%d at (%d,%d) edge_black=%d %s all=%d" %
              (name, rb[2] - rb[0], rb[3] - rb[1], rb[0], rb[1], n, bb, total))

    time.sleep(0.8)
    im = grab(TAG + "_settled.png")
    n1, e1, t1 = band_black(im, region())
    print("settled: edge_black=%d %s all=%d" % (n1, e1, t1))
    print("WORST_EDGE_MOVING=%d  STATIC_EDGE=%d  SETTLED_EDGE=%d" % (worst, n0, n1))

    time.sleep(0.3)
    proc.terminate()
    time.sleep(0.5)
    u.DestroyWindow(backdrop)


if __name__ == "__main__":
    main()
