"""Launch the desktop pet with Unity's Personal splash confined to the model's monitor.

Unity Personal forces a "Made with Unity" splash. It is drawn full-window by the engine,
so it covers whatever monitor(s) the player window occupies at startup. We cannot hide it,
but we can make it occupy exactly ONE screen: the screen where the pet lives.

How: the player is started with -screen-fullscreen 0 -screen-width/-screen-height set to a
single monitor and -monitor N pointing at that monitor. The splash then renders inside that
one screen. A few seconds later the game's own PetWindowLayout.ConfigureHost() expands the
window to span the whole virtual desktop, so the pet and its panels keep working across
monitors exactly as before. No overlay, no mask, nothing covers the desktop.

The target monitor is derived from the saved pet position in pet-config.json, so it follows
the model if the user moves it to a different screen.
"""
import ctypes
import ctypes.wintypes as wt
import json
import os
import subprocess
import sys

ctypes.windll.shcore.SetProcessDpiAwareness(2)
u = ctypes.windll.user32

# --- enumerate monitors in virtual-desktop coordinates ------------------------------
def monitors():
    out = []
    @ctypes.WINFUNCTYPE(ctypes.c_bool, wt.HMONITOR, wt.HDC,
                        ctypes.POINTER(wt.RECT), wt.LPARAM)
    def cb(hmon, hdc, lprc, data):
        r = lprc.contents
        out.append((r.left, r.top, r.right, r.bottom))
        return True
    u.EnumDisplayMonitors(None, None, cb, 0)
    return out


# --- read the saved pet rectangle ----------------------------------------------------
def saved_pet_center():
    # Unity's Application.persistentDataPath on Windows is %LOCALAPPDATA%Low, NOT
    # %LOCALAPPDATA% — this is AppData/LocalLow/DefaultCompany/Starry Desk Pet.
    path = os.path.join(os.environ.get("LOCALAPPDATA", "") + "Low", "DefaultCompany",
                        "Starry Desk Pet", "pet-config.json")
    try:
        with open(path, "r", encoding="utf-8") as f:
            cfg = json.load(f)
        x = float(cfg.get("windowX") or 0.0) + float(cfg.get("windowWidth") or 380) * 0.5
        y = float(cfg.get("windowY") or 0.0) + float(cfg.get("windowHeight") or 540) * 0.5
        return x, y
    except (OSError, ValueError, TypeError):
        return None


# --- pick the monitor that contains the pet (or the nearest one) ---------------------
def choose_monitor():
    rects = monitors()
    if not rects:
        return 1, 0, 0, int(u.GetSystemMetrics(0)), int(u.GetSystemMetrics(1))

    # Unity's -monitor N is NOT the EnumDisplayMonitors order. It follows display
    # position: the topmost-leftmost screen is 1, then left-to-right. Measured here:
    # screen at x=0 is -monitor 1, screen at x=2560 is -monitor 2.
    ordered = sorted(rects, key=lambda rc: (rc[1], rc[0]))

    center = saved_pet_center()
    if center is None:
        # No saved position: Unity's default screen is the primary monitor, which is
        # the one whose top-left is the virtual-desktop origin.
        target = min(range(len(ordered)), key=lambda i: (ordered[i][0] ** 2 + ordered[i][1] ** 2))
    else:
        px, py = center
        target, best_d = 0, float("inf")
        for i, (l, t, r, b) in enumerate(ordered):
            dx = max(l - px, 0.0, px - r)
            dy = max(t - py, 0.0, py - b)
            d = dx * dx + dy * dy
            if d < best_d:
                best_d, target = d, i
            if d == 0.0:
                break

    l, t, r, b = ordered[target]
    return target + 1, l, t, r - l, b - t


def main():
    monitor, left, top, width, height = choose_monitor()
    base = os.path.dirname(os.path.abspath(sys.argv[0]))
    exe = os.path.join(base, "StarryDeskPet.exe")
    # Keep Unity's log out of the export folder. Unity's persistentDataPath on Windows is
    # %LOCALAPPDATA%Low\DefaultCompany\Starry Desk Pet — write pet.log there instead so the
    # launcher never drops files next to the exe.
    log_dir = os.path.join(os.environ.get("LOCALAPPDATA", "") + "Low", "DefaultCompany",
                           "Starry Desk Pet")
    try:
        os.makedirs(log_dir, exist_ok=True)
    except OSError:
        log_dir = base  # last resort: still launch even if the log dir cannot be created
    log = os.path.join(log_dir, "pet.log")
    # -popupwindow: Unity creates the standalone window without a caption or sizing border.
    # The pet is a single full-desktop transparent surface, so any frame would be visible at the
    # edge of the screen while the character is dragged there. Letting the player create the
    # borderless window keeps its swap-chain sized correctly (stripping the style afterwards is
    # only a fallback in PetWindowLayout).
    args = [exe, "-logFile", log,
            "-popupwindow",
            "-screen-fullscreen", "0",
            "-screen-width", str(width),
            "-screen-height", str(height),
            "-monitor", str(monitor)]
    # Forward the sign-in auto-start switch: the player hides itself in the tray instead of
    # showing the splash/window until the user asks for the pet from the tray icon.
    if any(a.lower() in ("-silent", "-tray", "-minimized") for a in sys.argv[1:]):
        args.append("-silent")
    try:
        subprocess.Popen(args, cwd=base)
    except OSError:
        # Fallback: start with no flags rather than failing to launch entirely.
        subprocess.Popen([exe, "-logFile", log], cwd=base)


if __name__ == "__main__":
    main()
