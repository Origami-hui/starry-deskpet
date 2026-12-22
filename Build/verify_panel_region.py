import ctypes, ctypes.wintypes as wt, subprocess, time, os
from PIL import ImageGrab

ctypes.windll.shcore.SetProcessDpiAwareness(2)
u = ctypes.windll.user32
g = ctypes.windll.gdi32
u.FindWindowW.restype = ctypes.c_void_p
u.FindWindowW.argtypes = [ctypes.c_wchar_p, ctypes.c_wchar_p]

LOG = r"E:/projects/Starry Desk Pet/Build/panel_reg.log"
if os.path.exists(LOG):
    os.remove(LOG)

p = subprocess.Popen(["./StarryDeskPet.exe", "-shotdiag-panel", "-logFile", LOG],
                     cwd=r"E:/projects/Starry Desk Pet/Build")
time.sleep(9)

hwnd = u.FindWindowW("UnityWndClass", None)
r = wt.RECT(); u.GetWindowRect(hwnd, ctypes.byref(r))
rgn = g.CreateRectRgn(0, 0, 0, 0)
u.GetWindowRgn(hwnd, rgn)
box = wt.RECT(); g.GetRgnBox(rgn, ctypes.byref(box)); g.DeleteObject(rgn)
cr = wt.RECT(); u.GetClientRect(hwnd, ctypes.byref(cr))
pt = wt.POINT(0, 0); u.ClientToScreen(hwnd, ctypes.byref(pt))
print("window", (r.left, r.top, r.right, r.bottom))
print("region client", (box.left, box.top, box.right, box.bottom))
print("client origin", (pt.x, pt.y))

px0, py0 = pt.x + box.left, pt.y + box.top
px1, py1 = pt.x + box.right, pt.y + box.bottom
print("content phys", (px0, py0, px1, py1))

im = ImageGrab.grab(all_screens=True).convert("RGB")
print("grab", im.size)
crop = im.crop((px0, py0, px1, py1))
crop.save(r"E:/projects/Starry Desk Pet/Build/Shots/final_panel_raw.png")
print("saved", crop.size)
im.resize((1600, 450)).save(r"E:/projects/Starry Desk Pet/Build/Shots/final_desktop.png")

# freeze, then also grab a "closed" state by terminating
p.terminate()
