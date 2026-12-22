"""Verify the clipped window region against the real desktop.

Checks three things the user reported:
  1. no opaque black strip along the window edge while dragging,
  2. the character's feet are fully inside the region,
  3. an open card taller than the character keeps its bottom edge.

Usage:  python verify_union.py            (closed pet + a live drag)
        python verify_union.py --panel    (opens the settings card)
"""
import ctypes, ctypes.wintypes as wt, subprocess, time, os, sys
from PIL import ImageGrab

ctypes.windll.shcore.SetProcessDpiAwareness(2)
u = ctypes.windll.user32
g = ctypes.windll.gdi32
u.FindWindowW.restype = ctypes.c_void_p
u.FindWindowW.argtypes = [ctypes.c_wchar_p, ctypes.c_wchar_p]

BASE = os.environ.get("PETDIR", r"E:/projects/Starry Desk Pet/Build")
SHOTS = os.path.join(BASE, "Shots")
os.makedirs(SHOTS, exist_ok=True)

PANEL = "--panel" in sys.argv
MENU = "--menu" in sys.argv
LOG = os.path.join(BASE, "union_panel.log" if PANEL else "union_closed.log")

args = [os.path.join(BASE, "StarryDeskPet.exe"), "-logFile", LOG]
if PANEL:
    args.append("-showpanel")
p = subprocess.Popen(args, cwd=BASE)
time.sleep(15 if (PANEL or MENU) else 11)

hwnd = u.FindWindowW("UnityWndClass", None)
if not hwnd:
    print("NO WINDOW")
    p.terminate()
    raise SystemExit(1)

pt = wt.POINT(0, 0)
u.ClientToScreen(hwnd, ctypes.byref(pt))
wr = wt.RECT()
u.GetWindowRect(hwnd, ctypes.byref(wr))


def reg():
    rgn = g.CreateRectRgn(0, 0, 0, 0)
    u.GetWindowRgn(hwnd, rgn)
    box = wt.RECT()
    g.GetRgnBox(rgn, ctypes.byref(box))
    g.DeleteObject(rgn)
    # GetWindowRgn reports WINDOW coordinates (non-client included), so the crop origin is the
    # window's top-left corner, not the client's.
    return (wr.left + box.left, wr.top + box.top, wr.left + box.right, wr.top + box.bottom)


def reg_wait(tries=40):
    """The region is empty for the first frames after launch; poll until it is real."""
    b = reg()
    for _ in range(tries):
        if b[2] - b[0] > 50 and b[3] - b[1] > 50:
            return b
        time.sleep(0.2)
        b = reg()
    return b


def grab(name):
    b = reg_wait()
    im = ImageGrab.grab(all_screens=True).convert("RGB")
    im.crop(b).save(os.path.join(SHOTS, name))
    print(name, "region", (b[2] - b[0], b[3] - b[1]), "at", b)
    return b, im


def black_edge_report(im, b, label):
    """Counts pure-black pixels touching each edge of the crop."""
    crop = im.crop(b)
    w, h = crop.size
    px = crop.load()
    edges = {
        "left": [(x, y) for x in range(0, 3) for y in range(0, h, 4)],
        "right": [(w - 1 - x, y) for x in range(0, 3) for y in range(0, h, 4)],
        "top": [(x, y) for y in range(0, 3) for x in range(0, w, 4)],
        "bottom": [(x, h - 1 - y) for y in range(0, 3) for x in range(0, w, 4)],
    }
    out = []
    for name, pts in edges.items():
        n = sum(1 for (x, y) in pts if px[x, y] == (0, 0, 0))
        out.append("%s=%d/%d" % (name, n, len(pts)))
    print("  black", label, " ".join(out))


b0, im0 = grab("u_panel.png" if PANEL else ("u_menu0.png" if MENU else "u_closed.png"))
if b0[2] - b0[0] < 50:
    print("EMPTY REGION", b0)
    p.terminate()
    raise SystemExit(1)
black_edge_report(im0, b0, "closed")

if not PANEL and not MENU:
    # The window is transparent, so the wallpaper is visible all around the character and colour
    # detection cannot isolate the pet. Instead, try a few heights through the body: the press only
    # starts a carry when it lands on the skeleton, and the first attempt that actually moves the
    # region is the real one.
    done = False
    for frac in (0.55, 0.65, 0.45, 0.60, 0.70, 0.35):
      for xf in (0.5, 0.60, 0.40, 0.66):
        b = reg()
        cx = b[0] + int((b[2] - b[0]) * xf)
        cy = b[1] + int((b[3] - b[1]) * frac)
        u.SetCursorPos(cx, cy)
        time.sleep(0.35)
        u.mouse_event(0x0002, 0, 0, 0, 0)          # left down
        time.sleep(0.25)
        for i in range(1, 5):
            u.SetCursorPos(cx + i * 14, cy)
            time.sleep(0.06)
        time.sleep(0.3)
        b1 = reg()
        if b1[0] != b[0]:
            print("  grabbed at", (cx, cy), "frac", frac)
            bb, im1 = grab("u_drag.png")           # captured while the button is still down
            black_edge_report(im1, bb, "dragging")
            print("  region moved while dragging:", (bb[0] - b0[0], bb[1] - b0[1]))
            for i in range(5, 10):
                u.SetCursorPos(cx + i * 14, cy)
                time.sleep(0.06)
            done = True
        else:
            print("  no carry at frac", frac)
        time.sleep(0.15)
        u.mouse_event(0x0004, 0, 0, 0, 0)          # left up
        time.sleep(0.5)
        if done:
            break
      if done:
          break
    time.sleep(0.2)
    u.mouse_event(0x0004, 0, 0, 0, 0)          # left up
    time.sleep(1.2)
    b2, im2 = grab("u_dropped.png")
    black_edge_report(im2, b2, "dropped")
elif MENU:
    # Right-click the character so the 对话 / 设置 bar pops up beside the head, then check that
    # the window region grew far enough to show all of it.
    hit = None
    for frac in (0.65, 0.55, 0.60):
        b = reg()
        cx = b[0] + int((b[2] - b[0]) * 0.55)
        cy = b[1] + int((b[3] - b[1]) * frac)
        u.SetCursorPos(cx, cy)
        time.sleep(0.3)
        u.mouse_event(0x0008, 0, 0, 0, 0)
        u.mouse_event(0x0010, 0, 0, 0, 0)
        time.sleep(1.0)
        b2 = reg()
        print("  after right-click frac", frac, "region", (b2[2] - b2[0], b2[3] - b2[1]))
        if b2[2] - b2[0] != b[2] - b[0] or b2[0] != b[0]:
            hit = frac
            break
    bm, imm = grab("u_menu.png")
    black_edge_report(imm, bm, "menu")
    if hit is None:
        print("  region unchanged - the menu may sit inside the pet rectangle")
else:
    time.sleep(1.0)

print("log:", LOG)
p.terminate()
