"""Cold-ish verification: dense capture started BEFORE launching the pet.

Detects the Unity splash frame by pixel signature (a flat dark-grey fill covering
one whole monitor) and reports which monitor it lands on. Annotates each tile
with timestamp and the Unity window rect.
"""
import ctypes, ctypes.wintypes as wt, subprocess, time, os
from PIL import Image, ImageDraw, ImageGrab

ctypes.windll.shcore.SetProcessDpiAwareness(2)
u = ctypes.windll.user32
VW, VH = int(u.GetSystemMetrics(78)), int(u.GetSystemMetrics(79))  # virtual desktop
PW = int(u.GetSystemMetrics(0))                                    # primary width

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

base = os.path.dirname(os.path.abspath(__file__))
log = os.path.join(base, "coldverify.log")
try: os.remove(log)
except OSError: pass

# Start capture EARLY, then launch. Avoid missing the first splash frames.
N, DT = 64, 0.09
tiles, meta = [], []
t0 = time.time()
proc_holder = {}
def delayed_launch():
    time.sleep(0.25)
    proc_holder["p"] = subprocess.Popen(
        [os.path.join(base, "SplashLauncher.exe")], cwd=base)

import threading
threading.Thread(target=delayed_launch, daemon=True).start()

for i in range(N):
    target = t0 + i * DT
    dt = target - time.time()
    if dt > 0: time.sleep(dt)
    full = ImageGrab.grab(all_screens=True).convert("RGB")
    t = round(time.time() - t0, 2)
    p = proc_holder.get("p")
    r = wrect(p.pid) if p else None
    meta.append((t, r, full))

    # --- pixel signature: sample centers of left half and right half -----------
    w, h = full.size
    sw, sh = int(w * 0.25), int(h * 0.5)   # left-monitor center
    dw, dh = int(w * 0.75), int(h * 0.5)   # right-monitor center
    cL = full.getpixel((sw, sh)); cR = full.getpixel((dw, dh))

    tile = full.resize((512, 144))
    d = ImageDraw.Draw(tile)
    d.rectangle([0, 0, 512, 13], fill=(0, 0, 0))
    d.text((2, 1), "t=%.2f  L%s R%s  rect=%s" % (t, cL, cR, r), fill=(255, 255, 0))
    tiles.append(tile)

for t, r, im in meta:
    tag = im.getpixel((int(im.size[0]*0.25), int(im.size[1]*0.5)))
    tag2 = im.getpixel((int(im.size[0]*0.75), int(im.size[1]*0.5)))
    print("t=%.2f rect=%s L=%s R=%s" % (t, r, tag, tag2))

sheet = Image.new("RGB", (512 * 2, 144 * (N // 2)))
for i, im in enumerate(tiles):
    sheet.paste(im, ((i % 2) * 512, (i // 2) * 144))
sheet.save(os.path.join(base, "Shots", "splash_coldverify.png"))
print("SAVED", VW, VH, "primary_w", PW)
