"""Diagnostic only: paint a full-screen window in a given grey level, capture the pet window,
save crop, then close. Usage: python bgprobe.py <0-255> <name>"""
import ctypes
import ctypes.wintypes as wt
import sys
import time
from PIL import ImageGrab

user32 = ctypes.windll.user32
gdi32 = ctypes.windll.gdi32

level = int(sys.argv[1])
name = sys.argv[2]
col = level | (level << 8) | (level << 16)

W, H = user32.GetSystemMetrics(0), user32.GetSystemMetrics(1)
hinst = ctypes.windll.kernel32.GetModuleHandleW(None)
WNDPROC = ctypes.WINFUNCTYPE(ctypes.c_longlong, wt.HWND, wt.UINT, ctypes.c_size_t, ctypes.c_ssize_t)


def wndproc(h, m, w, l):
    return user32.DefWindowProcW(wt.HWND(h), wt.UINT(m), ctypes.c_size_t(w), ctypes.c_ssize_t(l))


proc = WNDPROC(wndproc)


class WNDCLASSEXW(ctypes.Structure):
    _fields_ = [("cbSize", wt.UINT), ("style", wt.UINT), ("lpfnWndProc", WNDPROC),
                ("cbClsExtra", ctypes.c_int), ("cbWndExtra", ctypes.c_int),
                ("hInstance", wt.HINSTANCE), ("hIcon", wt.HICON), ("hCursor", wt.HANDLE),
                ("hbrBackground", wt.HBRUSH), ("lpszMenuName", wt.LPCWSTR),
                ("lpszClassName", wt.LPCWSTR), ("hIconSm", wt.HICON)]


cls = WNDCLASSEXW()
cls.cbSize = ctypes.sizeof(WNDCLASSEXW)
cls.lpfnWndProc = proc
cls.hInstance = hinst
cls.lpszClassName = "BgProbe" + str(level)
cls.hbrBackground = gdi32.CreateSolidBrush(col)
user32.RegisterClassExW(ctypes.byref(cls))

hwnd = user32.CreateWindowExW(0, cls.lpszClassName, "bg", 0x80000000 | 0x10000000,
                              0, 0, W, H, None, None, hinst, None)
user32.ShowWindow(hwnd, 5)
user32.UpdateWindow(hwnd)
hdc = user32.GetDC(hwnd)
r = wt.RECT(0, 0, W, H)
user32.FillRect(hdc, ctypes.byref(r), gdi32.CreateSolidBrush(col))
user32.ReleaseDC(hwnd, hdc)
time.sleep(1.2)

im = ImageGrab.grab(all_screens=True)
im.save("Shots/bg%s_screen.png" % name)
import os
box = tuple(int(v) for v in os.environ.get("PETBOX", "1066,602,1446,1142").split(","))
c = im.crop(box).convert("RGB")
c.save("Shots/bg%s_pet.png" % name)
px = c.load()
w, h = c.size
nz = [(px[x, y], x, y) for y in range(0, h, 3) for x in range(0, w, 3)
      if abs(px[x, y][0] - level) + abs(px[x, y][1] - level) + abs(px[x, y][2] - level) > 12]
print(name, "level", level, "non-bg samples", len(nz))
if nz:
    nz.sort(key=lambda t: sum(t[0]))
    print("  darkest 3:", [(p, (x, y)) for p, x, y in nz[:3]])
    print("  brightest 3:", [(p, (x, y)) for p, x, y in nz[-3:]])
    mx = nz[len(nz) // 2]
    print("  median:", mx[0], "at", mx[1], mx[2])
user32.DestroyWindow(hwnd)
