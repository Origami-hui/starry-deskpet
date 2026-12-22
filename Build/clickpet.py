"""Diagnostic only: find the pet on screen, right-click its centre, capture the result."""
import ctypes
import time

ctypes.windll.shcore.SetProcessDpiAwareness(2)   # physical pixels for SetCursorPos
from PIL import ImageGrab

im = ImageGrab.grab(all_screens=True)
w, h = im.size
px = im.load()
xs, ys = [], []
for y in range(0, h, 2):
    for x in range(0, w, 2):
        r, g, b = px[x, y][:3]
        # the character is the only saturated thing on screen; the UI around it is neutral
        mx, mn = max(r, g, b), min(r, g, b)
        if mx - mn > 60 and mx > 90:
            xs.append(x)
            ys.append(y)
print("saturated sample count", len(xs))
if not xs:
    raise SystemExit("pet not found")
cx, cy = (min(xs) + max(xs)) // 2, (min(ys) + max(ys)) // 2
print("pet bbox", (min(xs), min(ys), max(xs), max(ys)), "centre", (cx, cy))

user32 = ctypes.windll.user32
user32.SetCursorPos(cx, cy)
time.sleep(0.4)
user32.mouse_event(0x0008, 0, 0, 0, 0)
time.sleep(0.1)
user32.mouse_event(0x0010, 0, 0, 0, 0)
time.sleep(1.6)
im2 = ImageGrab.grab(all_screens=True)
im2.save("Shots/menu3_screen.png")
im2.crop((min(xs) - 120, max(0, min(ys) - 160), min(w, max(xs) + 520), min(h, max(ys) + 200))).save(
    "Shots/menu3_crop.png")
print("captured")
