"""Test: does fullscreen-on-secondary startup leave a healthy transparent pet afterwards?"""
import ctypes, ctypes.wintypes as wt, subprocess, time, os
from PIL import ImageGrab
ctypes.windll.shcore.SetProcessDpiAwareness(2)
u = ctypes.windll.user32

def wins(pid):
    out = []
    @ctypes.WINFUNCTYPE(ctypes.c_bool, wt.HWND, wt.LPARAM)
    def cb(h, l):
        p = wt.DWORD(); u.GetWindowThreadProcessId(h, ctypes.byref(p))
        if p.value != pid: return True
        cls = ctypes.create_unicode_buffer(128); u.GetClassNameW(h, cls, 128)
        if cls.value != "UnityWndClass": return True
        r = wt.RECT(); u.GetWindowRect(h, ctypes.byref(r))
        ex = u.GetWindowLongW(h, -20)
        out.append((h, bool(u.IsWindowVisible(h)), (r.left, r.top, r.right, r.bottom), hex(ex & 0x80000)))
        return True
    u.EnumWindows(cb, 0)
    return out

log = "E:/projects/Starry Desk Pet/Build/probe_mon2.log"
try: os.remove(log)
except OSError: pass
p = subprocess.Popen(["./StarryDeskPet.exe", "-logFile", log,
                      "-screen-fullscreen", "1", "-monitor", "2"])
for t in [1.2, 3.0, 6.0, 9.0]:
    time.sleep(t - (0 if t == 1.2 else prev))
    prev = t
    ImageGrab.grab(all_screens=True).resize((1280, 360)).save("Shots/mon2_t%s.png" % str(t).replace('.', ''))
    print(t, wins(p.pid))
p.terminate()
