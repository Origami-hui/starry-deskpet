"""Diagnostic only: paint a full-screen WHITE window, capture the desktop, then close it.
No window manager / tkinter needed - plain Win32 via ctypes."""
import ctypes
import ctypes.wintypes as wt
import time
from PIL import ImageGrab

user32 = ctypes.windll.user32
gdi32 = ctypes.windll.gdi32

W, H = user32.GetSystemMetrics(0), user32.GetSystemMetrics(1)
hinst = ctypes.windll.kernel32.GetModuleHandleW(None)

WNDPROC = ctypes.WINFUNCTYPE(ctypes.c_longlong, wt.HWND, wt.UINT, wt.WPARAM, wt.LPARAM)
proc = WNDPROC(lambda h, m, w, l: user32.DefWindowProcW(h, m, w, l))


class WNDCLASSEXW(ctypes.Structure):
    _fields_ = [("cbSize", wt.UINT), ("style", wt.UINT), ("lpfnWndProc", WNDPROC),
                ("cbClsExtra", ctypes.c_int), ("cbWndExtra", ctypes.c_int),
                ("hInstance", wt.HINSTANCE), ("hIcon", wt.HICON), ("hCursor", wt.HANDLE),
                ("hbrBackground", wt.HBRUSH), ("lpszMenuName", wt.LPCWSTR),
                ("lpszClassName", wt.LPCWSTR), ("hIconSm", wt.HICON)]


cls = WNDCLASSEXW()
cls.cbSize = ctypes.sizeof(WNDCLASSEXW)
cls.style = 0
cls.lpfnWndProc = proc
cls.hInstance = hinst
cls.lpszClassName = "WhiteBgProbe"
cls.hbrBackground = gdi32.CreateSolidBrush(0xFFFFFF)
user32.RegisterClassExW(ctypes.byref(cls))

WS_POPUP, WS_VISIBLE = 0x80000000, 0x10000000
hwnd = user32.CreateWindowExW(0, "WhiteBgProbe", "whitebg", WS_POPUP | WS_VISIBLE,
                              0, 0, W, H, None, None, hinst, None)
user32.ShowWindow(hwnd, 5)
user32.UpdateWindow(hwnd)
hdc = user32.GetDC(hwnd)
r = wt.RECT(0, 0, W, H)
brush = gdi32.CreateSolidBrush(0xFFFFFF)
user32.FillRect(hdc, ctypes.byref(r), brush)
user32.ReleaseDC(hwnd, hdc)
time.sleep(1.2)

im = ImageGrab.grab(all_screens=True)
im.save("Shots/whitebg_screen.png")
box = (1066, 602, 1446, 1142)   # pet window rect from [PetWindowGeometry] +2px frame
c = im.crop(box)
c.save("Shots/whitebg_pet.png")
px = c.convert("RGB").load()
w, h = c.size
nonwhite = sum(1 for y in range(0, h, 4) for x in range(0, w, 4) if sum(px[x, y]) < 720)
total = len(range(0, w, 4)) * len(range(0, h, 4))
print("screen", im.size, "pet crop", c.size)
print("non-white sample ratio", round(nonwhite / total, 4))
user32.DestroyWindow(hwnd)
