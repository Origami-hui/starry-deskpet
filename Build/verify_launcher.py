"""Final verification: run the packaged SplashLauncher and capture startup timeline."""
import subprocess, time, ctypes, ctypes.wintypes as wt
from PIL import Image, ImageDraw, ImageGrab
ctypes.windll.shcore.SetProcessDpiAwareness(2)
u = ctypes.windll.user32

def wrect(pid):
    out = []
    @ctypes.WINFUNCTYPE(ctypes.c_bool, wt.HWND, wt.LPARAM)
    def cb(h, l):
        p = wt.DWORD(); u.GetWindowThreadProcessId(h, ctypes.byref(p))
        if p.value != pid: return True
        c = ctypes.create_unicode_buffer(128); u.GetClassNameW(h, c, 128)
        if c.value != "UnityWndClass" or not u.IsWindowVisible(h): return True
        r = wt.RECT(); u.GetWindowRect(h, ctypes.byref(r))
        out.append((r.left, r.top, r.right, r.bottom))
        return True
    u.EnumWindows(cb, 0)
    return out[0] if out else None

def unity_pid():
    found = []
    @ctypes.WINFUNCTYPE(ctypes.c_bool, wt.HWND, wt.LPARAM)
    def cb(h, l):
        p = wt.DWORD(); u.GetWindowThreadProcessId(h, ctypes.byref(p))
        c = ctypes.create_unicode_buffer(128); u.GetClassNameW(h, c, 128)
        if c.value == "UnityWndClass": found.append(p.value)
        return True
    u.EnumWindows(cb, 0)
    return found[0] if found else None

subprocess.Popen(["./SplashLauncher.exe"])
t0 = time.time()
tiles = []
for i in range(14):
    target = t0 + i * 0.25
    dt = target - time.time()
    if dt > 0: time.sleep(dt)
    img = ImageGrab.grab(all_screens=True).resize((512, 144))
    d = ImageDraw.Draw(img)
    d.line([(256, 0), (256, 144)], fill=(255, 0, 0), width=1)
    pid = unity_pid()
    r = wrect(pid) if pid else None
    d.rectangle([0, 0, 260, 13], fill=(0, 0, 0))
    d.text((2, 1), "%.2fs %s" % (time.time() - t0, r), fill=(255, 255, 0))
    tiles.append(img)
sheet = Image.new("RGB", (512 * 2, 144 * 7))
for i, im in enumerate(tiles):
    sheet.paste(im, ((i % 2) * 512, (i // 2) * 144))
sheet.save("Shots/verify_launcher.png")
print("done")
