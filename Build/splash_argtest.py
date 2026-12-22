import subprocess, time, ctypes, sys
ctypes.windll.shcore.SetProcessDpiAwareness(2)
from PIL import ImageGrab
args = sys.argv[1:]
tag = args[0]
p = subprocess.Popen(["./StarryDeskPet.exe", "-logFile",
    "E:/projects/Starry Desk Pet/Build/run_splash_%s.log" % tag] + args[1:])
time.sleep(1.2)
ImageGrab.grab(all_screens=True).resize((1280,360)).save("Shots/splash_arg_%s.png" % tag)
print(tag, "done")
p.terminate()
