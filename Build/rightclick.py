"""Diagnostic only: right-click the pet to open its menu, then capture the screen."""
import ctypes
import time
from PIL import ImageGrab

user32 = ctypes.windll.user32
x, y = 1725, 800
user32.SetCursorPos(x, y)
time.sleep(0.3)
MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP = 0x0008, 0x0010
user32.mouse_event(MOUSEEVENTF_RIGHTDOWN, 0, 0, 0, 0)
time.sleep(0.08)
user32.mouse_event(MOUSEEVENTF_RIGHTUP, 0, 0, 0, 0)
time.sleep(1.5)
user32.mouse_event(MOUSEEVENTF_RIGHTUP, 0, 0, 0, 0)
time.sleep(0.5)
im = ImageGrab.grab(all_screens=True)
im.save("Shots/menu_screen.png")
im.resize((1280, 360)).save("Shots/menu_thumb.png")
print("saved", im.size)
