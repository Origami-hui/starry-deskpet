"""Capture what the screen looks like during Player startup."""
import subprocess, time, ctypes
ctypes.windll.shcore.SetProcessDpiAwareness(2)
from PIL import ImageGrab

p = subprocess.Popen(["./StarryDeskPet.exe", "-logFile",
    "E:/projects/Starry Desk Pet/Build/run_splash.log"])
t0 = time.time()
for tag, delay in [("t0", 0.0), ("t1", 1.0), ("t2", 2.0), ("t4", 4.0), ("t7", 7.0)]:
    dt = delay - (time.time() - t0)
    if dt > 0: time.sleep(dt)
    im = ImageGrab.grab(all_screens=True)
    im.resize((1280, 360)).save("Shots/splash_%s.png" % tag)
    print(tag, round(time.time()-t0, 2), "size", im.size)
