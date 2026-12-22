"""Zoomed-panel corner probe: opens the settings card, zooms the pet in with the mouse wheel,
then saves the window region at 1:1 so the rounded-rect edges can be compared between builds.

Usage:  PETDIR=<build dir> python probe_zoom.py [tag]
"""
import ctypes
import os
import subprocess
import sys
import time
from ctypes import wintypes as wt

from PIL import ImageGrab

BASE = os.environ.get("PETDIR", r"E:/projects/Starry Desk Pet/Build")
SHOTS = r"E:/projects/Starry Desk Pet/Build/Shots"
EXE = os.path.join(BASE, "StarryDeskPet.exe")
TAG = sys.argv[1] if len(sys.argv) > 1 else "zoom"
LOG = os.path.join(BASE, TAG + ".log")

ctypes.windll.shcore.SetProcessDpiAwareness(2)
u = ctypes.windll.user32
g = ctypes.windll.gdi32

MOUSEEVENTF_WHEEL = 0x0800


def region():
    h = u.FindWindowW("UnityWndClass", None)
    if not h:
        return None
    rgn = g.CreateRectRgn(0, 0, 0, 0)
    if not u.GetWindowRgn(h, rgn):
        g.DeleteObject(rgn)
        return None
    box = wt.RECT()
    g.GetRgnBox(rgn, ctypes.byref(box))
    g.DeleteObject(rgn)
    wr = wt.RECT()
    u.GetWindowRect(h, ctypes.byref(wr))
    if box.right - box.left < 40:
        return None
    return (wr.left + box.left, wr.top + box.top, wr.left + box.right, wr.top + box.bottom)


def shot(name, box):
    im = ImageGrab.grab(all_screens=True).convert("RGB")
    crop = im.crop(box)
    crop.save(os.path.join(SHOTS, name))
    print("saved", name, crop.size)
    return crop


def main():
    if os.path.exists(LOG):
        os.remove(LOG)
    flag = "-zoompanel" if "zoom" in TAG else "-showpanel"
    proc = subprocess.Popen([EXE, "-logFile", LOG, flag, "-showpanel"], cwd=BASE)
    box = None
    for _ in range(120):
        time.sleep(0.25)
        box = region()
        if box:
            break
    if not box:
        print("no region")
        proc.terminate()
        return
    time.sleep(4.0)                      # panel opens ~2.5s in
    box = region()
    print("region", box)
    shot(TAG + "_1x.png", box)

    if flag == "-zoompanel":
        time.sleep(1.2)
        box = region()
        shot(TAG + "_1x.png", box)
        proc.terminate()
        return

    # Wheel-zoom over the character (left part of the region, lower half).
    px = box[0] + int((box[2] - box[0]) * 0.28)
    py = box[1] + int((box[3] - box[1]) * 0.72)
    u.SetCursorPos(px, py)
    time.sleep(0.3)
    h = u.FindWindowW("UnityWndClass", None)
    u.SetForegroundWindow(h)
    time.sleep(0.3)
    for i in range(9):
        # Post the wheel straight to Unity: the pet window is normally not the focused one,
        # so a synthetic mouse_event wheel would be delivered to whatever *is* focused.
        u.PostMessageW(h, 0x020A, (120 << 16) & 0xFFFFFFFF, ((py & 0xFFFF) << 16) | (px & 0xFFFF))
        time.sleep(0.1)
    time.sleep(2.0)

    box2 = region()
    print("region zoomed", box2, "size", (box2[2] - box2[0], box2[3] - box2[1]))
    shot(TAG + "_zoom.png", box2)

    time.sleep(0.3)
    proc.terminate()


if __name__ == "__main__":
    main()
