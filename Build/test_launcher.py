import subprocess, time, ctypes
ctypes.windll.shcore.SetProcessDpiAwareness(2)
from PIL import ImageGrab
p = subprocess.Popen(["./SplashLauncher.exe"])
for tag,delay in [("a",1.0),("b",2.5),("c",5.0),("d",8.0)]:
    time.sleep(delay if tag=="a" else delay-prev)
    prev=delay
    ImageGrab.grab(all_screens=True).resize((1280,360)).save("Shots/launch_%s.png"%tag)
    print(tag,delay)
