import ctypes, ctypes.wintypes as wt, subprocess, time, os, re
from PIL import ImageGrab

ctypes.windll.shcore.SetProcessDpiAwareness(2)
u = ctypes.windll.user32
g = ctypes.windll.gdi32
u.FindWindowW.restype = ctypes.c_void_p
u.FindWindowW.argtypes = [ctypes.c_wchar_p, ctypes.c_wchar_p]

LOG = r"E:/projects/Starry Desk Pet/Build/reg.log"
if os.path.exists(LOG):
    os.remove(LOG)

p = subprocess.Popen(["./StarryDeskPet.exe", "-logFile", LOG],
                     cwd=r"E:/projects/Starry Desk Pet/Build")
time.sleep(11)

hwnd = u.FindWindowW("UnityWndClass", None)
print("hwnd", hex(hwnd or 0))
if not hwnd:
    print("NO WINDOW")
    raise SystemExit(1)

r = wt.RECT()
u.GetWindowRect(hwnd, ctypes.byref(r))
print("window rect(phys)", (r.left, r.top, r.right, r.bottom),
      "size", (r.right - r.left, r.bottom - r.top))

# query the window region (client coords)
rgn = g.CreateRectRgn(0, 0, 0, 0)
res = u.GetWindowRgn(hwnd, rgn)
print("GetWindowRgn ret", res)
box = wt.RECT()
g.GetRgnBox(rgn, ctypes.byref(box))
print("region box(client)", (box.left, box.top, box.right, box.bottom))
g.DeleteObject(rgn)

# physical pet rect = window rect + client offset
rf = wt.RECT()
u.GetClientRect(hwnd, ctypes.byref(rf))
pt = wt.POINT(0, 0)
u.ClientToScreen(hwnd, ctypes.byref(pt))
print("client size", (rf.right, rf.bottom), "client origin(phys)", (pt.x, pt.y))

px0, py0 = pt.x + box.left, pt.y + box.top
px1, py1 = pt.x + box.right, pt.y + box.bottom
print("PET PHYS RECT", (px0, py0, px1, py1))

im = ImageGrab.grab(all_screens=True).convert("RGB")
print("screen grab", im.size)
crop = im.crop((px0, py0, px1, py1))
crop.save(r"E:/projects/Starry Desk Pet/Build/Shots/reg_pet.png")
print("saved crop", crop.size)

# also a context shot: whole secondary screen scaled
im.resize((1280, 360)).save(r"E:/projects/Starry Desk Pet/Build/Shots/reg_full.png")

p.terminate()
