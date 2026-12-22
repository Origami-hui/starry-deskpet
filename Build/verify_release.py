import ctypes, ctypes.wintypes as wt, subprocess, time, os
from PIL import ImageGrab

ctypes.windll.shcore.SetProcessDpiAwareness(2)
u = ctypes.windll.user32
g = ctypes.windll.gdi32
u.FindWindowW.restype = ctypes.c_void_p
u.FindWindowW.argtypes = [ctypes.c_wchar_p, ctypes.c_wchar_p]

REL = r"E:/projects/Starry Desk Pet/Release"
LOG = os.path.join(REL, "pet.log")
if os.path.exists(LOG):
    os.remove(LOG)

p = subprocess.Popen([os.path.join(REL, "SplashLauncher.exe")], cwd=REL)
time.sleep(13)

hwnd = u.FindWindowW("UnityWndClass", None)
if not hwnd:
    print("NO WINDOW")
    raise SystemExit(1)
r = wt.RECT(); u.GetWindowRect(hwnd, ctypes.byref(r))
rgn = g.CreateRectRgn(0, 0, 0, 0)
u.GetWindowRgn(hwnd, rgn)
box = wt.RECT(); g.GetRgnBox(rgn, ctypes.byref(box)); g.DeleteObject(rgn)
pt = wt.POINT(0, 0); u.ClientToScreen(hwnd, ctypes.byref(pt))

px0, py0 = pt.x + box.left, pt.y + box.top
px1, py1 = pt.x + box.right, pt.y + box.bottom
print("window", (r.left, r.top, r.right, r.bottom))
print("region client", (box.left, box.top, box.right, box.bottom))
print("pet phys", (px0, py0, px1, py1))

im = ImageGrab.grab(all_screens=True).convert("RGB")
im.crop((px0, py0, px1, py1)).save(r"E:/projects/Starry Desk Pet/Build/Shots/launcher_pet.png")
print("saved", (px1 - px0, py1 - py0))
