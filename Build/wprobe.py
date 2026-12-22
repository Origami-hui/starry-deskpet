"""Diagnostic: white backdrop + auto-locate the pet by frame diff, then save a tight crop."""
import ctypes
import ctypes.wintypes as wt
import time
from PIL import ImageGrab, ImageChops

ctypes.windll.shcore.SetProcessDpiAwareness(2)
user32 = ctypes.windll.user32
gdi32 = ctypes.windll.gdi32
W, H = user32.GetSystemMetrics(0), user32.GetSystemMetrics(1)
hinst = ctypes.windll.kernel32.GetModuleHandleW(None)
WNDPROC = ctypes.WINFUNCTYPE(ctypes.c_longlong, wt.HWND, wt.UINT, ctypes.c_size_t, ctypes.c_ssize_t)


def wndproc(h, m, w, l):
    return user32.DefWindowProcW(wt.HWND(h), wt.UINT(m), ctypes.c_size_t(w), ctypes.c_ssize_t(l))


proc = WNDPROC(wndproc)


class WC(ctypes.Structure):
    _fields_ = [("cbSize", wt.UINT), ("style", wt.UINT), ("lpfnWndProc", WNDPROC),
                ("cbClsExtra", ctypes.c_int), ("cbWndExtra", ctypes.c_int),
                ("hInstance", wt.HINSTANCE), ("hIcon", wt.HICON), ("hCursor", wt.HANDLE),
                ("hbrBackground", wt.HBRUSH), ("lpszMenuName", wt.LPCWSTR),
                ("lpszClassName", wt.LPCWSTR), ("hIconSm", wt.HICON)]


cls = WC(); cls.cbSize = ctypes.sizeof(WC); cls.lpfnWndProc = proc; cls.hInstance = hinst
cls.lpszClassName = "BgWhiteProbe"; cls.hbrBackground = gdi32.CreateSolidBrush(0xFFFFFF)
user32.RegisterClassExW(ctypes.byref(cls))
hwnd = user32.CreateWindowExW(0, "BgWhiteProbe", "bg", 0x80000000 | 0x10000000, 0, 0, W, H,
                              None, None, hinst, None)
user32.ShowWindow(hwnd, 5)
hdc = user32.GetDC(hwnd); r = wt.RECT(0, 0, W, H)
user32.FillRect(hdc, ctypes.byref(r), gdi32.CreateSolidBrush(0xFFFFFF)); user32.ReleaseDC(hwnd, hdc)
time.sleep(1.2)

a = ImageGrab.grab(all_screens=True)
time.sleep(0.7)
b = ImageGrab.grab(all_screens=True)
d = ImageChops.difference(a.convert("RGB"), b.convert("RGB"))
box = d.getbbox()
print("diff bbox", box)
a.save("Shots/w_auto_screen.png")
if box:
    x0, y0, x1, y1 = box
    a.crop((max(0, x0 - 30), max(0, y0 - 30), min(W, x1 + 30), min(H, y1 + 30))).save("Shots/w_auto_pet.png")
    px = a.convert("RGB").load()
    print("corner sample", px[20, 20])
user32.DestroyWindow(hwnd)
