"""Hide Unity Personal's full-desktop splash behind a topmost mask until the pet is ready."""
import ctypes, ctypes.wintypes as wt, subprocess, sys, time, os

u = ctypes.windll.user32
g = ctypes.windll.gdi32
k = ctypes.windll.kernel32
ctypes.windll.shcore.SetProcessDpiAwareness(2)

W, H = u.GetSystemMetrics(0), u.GetSystemMetrics(1)
hinst = k.GetModuleHandleW(None)
WNDPROC = ctypes.WINFUNCTYPE(ctypes.c_longlong, wt.HWND, wt.UINT, ctypes.c_size_t, ctypes.c_ssize_t)

def wndproc(h, m, w, l):
    return u.DefWindowProcW(wt.HWND(h), wt.UINT(m), ctypes.c_size_t(w), ctypes.c_ssize_t(l))
proc = WNDPROC(wndproc)

class WC(ctypes.Structure):
    _fields_ = [("cbSize", wt.UINT), ("style", wt.UINT), ("lpfnWndProc", WNDPROC),
                ("cbClsExtra", ctypes.c_int), ("cbWndExtra", ctypes.c_int),
                ("hInstance", wt.HINSTANCE), ("hIcon", wt.HICON), ("hCursor", wt.HANDLE),
                ("hbrBackground", wt.HBRUSH), ("lpszMenuName", wt.LPCWSTR),
                ("lpszClassName", wt.LPCWSTR), ("hIconSm", wt.HICON)]

cls = WC(); cls.cbSize = ctypes.sizeof(WC); cls.lpfnWndProc = proc
cls.hInstance = hinst; cls.lpszClassName = "SplashCover2"
cls.hbrBackground = g.CreateSolidBrush(0x1C1C1C)
u.RegisterClassExW(ctypes.byref(cls))

hwnd = u.CreateWindowExW(0x80000, "SplashCover2", "loading", 0, 0, 0, W, H,
                         None, None, hinst, None)
u.SetWindowPos(hwnd, -1, 0, 0, W, H, 0x0001 | 0x0002 | 0x0040)  # TOPMOST|SHOWWINDOW|NOACTIVATE
u.SetLayeredWindowAttributes(hwnd, 0, 255, 0x02)  # LWA_ALPHA opaque
u.ShowWindow(hwnd, 5); u.UpdateWindow(hwnd)

base = os.path.dirname(os.path.abspath(sys.argv[0]))
exe = os.path.join(base, "StarryDeskPet.exe")
log = os.path.join(base, "splash_cover.log")
try: os.remove(log)
except OSError: pass
p = subprocess.Popen([exe, "-logFile", log])

marker = "[PetWindowLayout] stable host:"
deadline = time.time() + 30
ready = False
while time.time() < deadline:
    try:
        with open(log, "r", encoding="utf-8", errors="replace") as f:
            if marker in f.read():
                ready = True; break
    except OSError:
        pass
    time.sleep(0.1)

time.sleep(0.8 if ready else 1.5)
for a in range(255, -1, -25):
    u.SetLayeredWindowAttributes(hwnd, 0, max(0, a), 0x02)
    time.sleep(0.03)
u.DestroyWindow(hwnd)
