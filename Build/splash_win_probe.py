"""Trace the Unity splash window geometry during startup (diagnostic only)."""
import ctypes, ctypes.wintypes as wt, subprocess, time, os
ctypes.windll.shcore.SetProcessDpiAwareness(2)
u = ctypes.windll.user32

def monitors():
    out = []
    @ctypes.WINFUNCTYPE(ctypes.c_bool, wt.HMONITOR, wt.HDC, ctypes.POINTER(wt.RECT), wt.LPARAM)
    def cb(hmon, hdc, lprc, data):
        r = lprc.contents
        out.append((r.left, r.top, r.right, r.bottom))
        return True
    u.EnumDisplayMonitors(None, None, cb, 0)
    return out

def windows_of(pid):
    out = []
    @ctypes.WINFUNCTYPE(ctypes.c_bool, wt.HWND, wt.LPARAM)
    def cb(hwnd, l):
        p = wt.DWORD()
        u.GetWindowThreadProcessId(hwnd, ctypes.byref(p))
        if p.value != pid: return True
        cls = ctypes.create_unicode_buffer(256); u.GetClassNameW(hwnd, cls, 256)
        title = ctypes.create_unicode_buffer(512); u.GetWindowTextW(hwnd, title, 512)
        r = wt.RECT(); u.GetWindowRect(hwnd, ctypes.byref(r))
        out.append((hwnd, cls.value, title.value, bool(u.IsWindowVisible(hwnd)),
                    (r.left, r.top, r.right, r.bottom)))
        return True
    u.EnumWindows(cb, 0)
    return out

print("monitors:", monitors())
log = "E:/projects/Starry Desk Pet/Build/probe_splash_win.log"
try: os.remove(log)
except OSError: pass
p = subprocess.Popen(["./StarryDeskPet.exe", "-logFile", log])
t0 = time.time()
last = {}
for i in range(80):
    t = round(time.time() - t0, 2)
    for hwnd, cls, title, vis, rect in windows_of(p.pid):
        key = (hwnd, cls, title, vis, rect)
        if key != last.get(hwnd):
            last[hwnd] = key
            print(f"{t:5.2f} hwnd={hwnd:#x} cls={cls!r} title={title!r} vis={vis} rect={rect}")
    time.sleep(0.05)
p.terminate()
print("done")
