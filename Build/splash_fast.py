"""Dense capture of splash vs host-expansion under winmon2 flags."""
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

log = "E:/projects/Starry Desk Pet/Build/fast.log"
try: os.remove(log)
except OSError: pass
p = subprocess.Popen(["./StarryDeskPet.exe", "-logFile", log,
    "-screen-fullscreen", "0", "-screen-width", "2560",
    "-screen-height", "1440", "-monitor", "2"])
t0 = time.time()
tiles = []
for i in range(26):
    target = t0 + i * 0.12
    dt = target - time.time()
    if dt > 0: time.sleep(dt)
    img = ImageGrab.grab(all_screens=True).resize((426, 120))
    d = ImageDraw.Draw(img)
    t = round(time.time() - t0, 2)
    r = wrect(p.pid)
    d.rectangle([0, 0, 220, 14], fill=(0, 0, 0))
    d.text((2, 1), "%.2f %s" % (t, r), fill=(255, 255, 0))
    tiles.append(img)
p.terminate()
sheet = Image.new("RGB", (426 * 2, 120 * 13))
for i, im in enumerate(tiles):
    sheet.paste(im, ((i % 2) * 426, (i // 2) * 120))
sheet.save("Shots/splash_fast.png")
print("done")
