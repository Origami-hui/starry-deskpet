"""Detect where the Unity splash renders by sampling tiny center patches of each monitor.

Launches the game with the exact flags the launcher uses, tracks the real game PID,
and samples the CENTER patch of the primary and secondary monitor at high frequency.
The splash is a flat dark-grey fill; whichever monitor's patch turns grey is where
the splash is. Records the Unity window rect alongside.
"""
import ctypes, ctypes.wintypes as wt, subprocess, time, os
from PIL import Image, ImageDraw, ImageGrab

ctypes.windll.shcore.SetProcessDpiAwareness(2)
u = ctypes.windll.user32

def wrect(pid):
    out = []
    @ctypes.WINFUNCTYPE(ctypes.c_bool, wt.HWND, wt.LPARAM)
    def cb(h, l):
        p = wt.DWORD(); u.GetWindowThreadProcessId(h, ctypes.byref(p))
        if p.value != pid: return True
        cls = ctypes.create_unicode_buffer(128); u.GetClassNameW(h, cls, 128)
        if cls.value != "UnityWndClass" or not u.IsWindowVisible(h): return True
        r = wt.RECT(); u.GetWindowRect(h, ctypes.byref(r))
        out.append((r.left, r.top, r.right, r.bottom))
        return True
    u.EnumWindows(cb, 0)
    return out[0] if out else None

def mean_patch(x, y, s=40):
    im = ImageGrab.grab(bbox=(x-s, y-s, x+s, y+s)).convert("RGB")
    px = list(im.getdata())
    n = len(px)
    return tuple(round(sum(p[i] for p in px)/n) for i in range(3))

base = os.path.dirname(os.path.abspath(__file__))
log = os.path.join(base, "pixels.log")
try: os.remove(log)
except OSError: pass

p = subprocess.Popen([
    os.path.join(base, "StarryDeskPet.exe"), "-logFile", log,
    "-screen-fullscreen", "0",
    "-screen-width", "2560", "-screen-height", "1440",
    "-monitor", "2"], cwd=base)

t0 = time.time()
rows = []
for i in range(45):
    target = t0 + i * 0.15
    dt = target - time.time()
    if dt > 0: time.sleep(dt)
    t = round(time.time() - t0, 2)
    # centers: primary (0..2560)->1280, secondary (2560..5120)->3840
    cL = mean_patch(1280, 720)
    cR = mean_patch(3840, 720)
    r = wrect(p.pid)
    rows.append((t, cL, cR, r))
    print("t=%5.2f  L=%-16s R=%-16s rect=%s" % (t, cL, cR, r))

# Save a compact timeline image: for each row, two color swatches + text.
W, H = 640, 20
sheet = Image.new("RGB", (W, H * len(rows)), (30, 30, 30))
d = ImageDraw.Draw(sheet)
for i, (t, cL, cR, r) in enumerate(rows):
    y = i * H
    d.text((2, y+3), "%.2f" % t, fill=(255, 255, 255))
    d.rectangle([60, y+2, 100, y+17], fill=cL)
    d.rectangle([110, y+2, 150, y+17], fill=cR)
    d.text((160, y+3), "L%s R%s %s" % (cL, cR, r), fill=(200, 200, 200))
sheet.save(os.path.join(base, "Shots", "splash_pixels.png"))
p.terminate()
print("SAVED splash_pixels.png")
