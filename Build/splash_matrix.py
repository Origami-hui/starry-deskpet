"""Try launch flag combos; capture splash (1.5s) + settled (6s) + host log."""
import ctypes, ctypes.wintypes as wt, subprocess, time, os, json
from PIL import Image, ImageGrab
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

cases = [
    ("plain", []),
    ("winmon2", ["-screen-fullscreen", "0", "-screen-width", "2560",
                 "-screen-height", "1440", "-monitor", "2"]),
    ("winsize", ["-screen-fullscreen", "0", "-screen-width", "2560",
                 "-screen-height", "1440"]),
    ("fs1mon2", ["-screen-fullscreen", "1", "-monitor", "2"]),
]
rows = []
for name, args in cases:
    log = "E:/projects/Starry Desk Pet/Build/mx_%s.log" % name
    try: os.remove(log)
    except OSError: pass
    p = subprocess.Popen(["./StarryDeskPet.exe", "-logFile", log] + args)
    time.sleep(1.5)
    early = ImageGrab.grab(all_screens=True).resize((640, 180))
    r1 = wrect(p.pid)
    time.sleep(4.5)
    late = ImageGrab.grab(all_screens=True).resize((640, 180))
    r2 = wrect(p.pid)
    p.terminate(); time.sleep(0.6)
    host = ""
    try:
        for line in open(log, encoding="utf-8", errors="replace"):
            if "stable host" in line: host = line.strip()
    except OSError: pass
    strip = Image.new("RGB", (1280, 180))
    strip.paste(early, (0, 0)); strip.paste(late, (640, 0))
    d = ImageDraw.Draw(strip) if False else None
    strip.save("Shots/mx_%s.png" % name)
    print(name, "early=", r1, "late=", r2)
    print("   ", host)
    rows.append((name, strip))
sheet = Image.new("RGB", (1280, 180 * len(rows)))
for i, (_, im) in enumerate(rows):
    sheet.paste(im, (0, 180 * i))
sheet.save("Shots/splash_matrix.png")
print("done")
