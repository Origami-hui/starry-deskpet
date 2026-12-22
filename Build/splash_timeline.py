"""Contact sheet: splash vs Unity window rect over the first 3 seconds (default launch)."""
import ctypes, ctypes.wintypes as wt, subprocess, time, os
from PIL import Image, ImageDraw
ctypes.windll.shcore.SetProcessDpiAwareness(2)
u = ctypes.windll.user32
from PIL import ImageGrab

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

log = "E:/projects/Starry Desk Pet/Build/probe_timeline.log"
try: os.remove(log)
except OSError: pass
p = subprocess.Popen(["./StarryDeskPet.exe", "-logFile", log])
t0 = time.time()
tiles = []
for i in range(24):
    dt = t0 + i * 0.15 - time.time()
    if dt > 0: time.sleep(dt)
    img = ImageGrab.grab(all_screens=True).resize((480, 135))
    d = ImageDraw.Draw(img)
    t = round(time.time() - t0, 2)
    rect = wrect(p.pid)
    d.rectangle([0, 0, 200, 16], fill=(0, 0, 0))
    d.text((2, 2), "t=%.2f %s" % (t, rect), fill=(255, 255, 0))
    tiles.append(img)
p.terminate()
sheet = Image.new("RGB", (480 * 4, 135 * 6))
for i, im in enumerate(tiles):
    sheet.paste(im, ((i % 4) * 480, (i // 4) * 135))
sheet.save("Shots/splash_timeline.png")
print("done")
