"""Numeric drag verification: no screenshots.

The plugin reports the cursor with Y UP from the main monitor's bottom-left, while the
layout's pet rectangle is virtual-desktop pixels with Y DOWN. A vertical drag used to be
mirrored (and the first frame jumped). This script drags the real character vertically with
synthetic mouse input, then reads the persisted pet rectangle from pet-config.json (written
by PetWindowGeometryKeeper) and checks the sign and magnitude of the displacement.
"""
import ctypes, json, os, subprocess, sys, time

ctypes.windll.shcore.SetProcessDpiAwareness(2)
u = ctypes.windll.user32

BASE = os.path.dirname(os.path.abspath(__file__))
CFG = os.path.join(os.environ.get("LOCALAPPDATA", ""), "Low", "DefaultCompany",
                   "Starry Desk Pet", "pet-config.json")
LOG = os.path.join(BASE, "drag_axis.log")
KEYS = ("windowWidth", "windowHeight", "windowX", "windowY")


def read_cfg():
    return json.load(open(CFG, encoding="utf-8-sig"))


def geom():
    d = read_cfg()
    return {k: d[k] for k in KEYS}


def write_cfg(vals):
    d = read_cfg()
    d.update(vals)
    json.dump(d, open(CFG, "w", encoding="utf-8"), indent=2, ensure_ascii=False)


def saved_lines():
    if not os.path.exists(LOG):
        return []
    with open(LOG, encoding="utf-8", errors="ignore") as f:
        return [l.strip() for l in f if "[PetWindowGeometry] saved" in l]


def drag(cx, cy, dx, dy, steps=8):
    u.SetCursorPos(cx, cy)
    time.sleep(0.25)
    u.mouse_event(0x0002, 0, 0, 0, 0)      # left down
    time.sleep(0.25)
    for i in range(1, steps + 1):
        u.SetCursorPos(cx + dx * i // steps, cy + dy * i // steps)
        time.sleep(0.05)
    time.sleep(0.35)
    u.mouse_event(0x0004, 0, 0, 0, 0)      # left up
    time.sleep(1.5)                         # let PetWindowGeometryKeeper flush (0.8s debounce)


def main():
    write_cfg(dict(windowWidth=407, windowHeight=579, windowX=3813, windowY=362))
    os.system("taskkill /IM StarryDeskPet.exe /F >nul 2>&1")
    time.sleep(0.8)
    if os.path.exists(LOG):
        os.remove(LOG)
    proc = subprocess.Popen(
        [os.path.join(BASE, "StarryDeskPet.exe"), "-logFile", LOG, "-popupwindow"], cwd=BASE)

    try:
        time.sleep(9)
        g0 = geom()
        print("initial:", g0)

        # Character occupies (3813,362)-(4220,941); probe the torso at several heights.
        grabbed = None
        for frac in (0.45, 0.55, 0.62, 0.38, 0.70):
            for xf in (0.5, 0.45, 0.55):
                cx = 3813 + int(407 * xf)
                cy = 362 + int(579 * frac)
                before = geom()
                drag(cx, cy, 0, 40)        # small downward nudge
                after = geom()
                dy = after["windowY"] - before["windowY"]
                print("  probe frac=%.2f xf=%.2f -> dY=%s" % (frac, xf, dy))
                if 15 < dy < 90:
                    grabbed = (cx, cy + 40)
                    break
                # restore so each probe starts from the same known geometry
                write_cfg(dict(windowWidth=407, windowHeight=579, windowX=3813, windowY=362))
                time.sleep(0.3)
            if grabbed:
                break

        if grabbed is None:
            print("RESULT: could not grab the character (no numeric conclusion)")
            return 2
        print("grabbed; cursor now at", grabbed)

        # Hold the button down for the whole two-way test: the press point is already proven to
        # be on the character, so re-pressing elsewhere cannot introduce hit-test randomness.
        hx, hy = grabbed
        u.SetCursorPos(hx, hy)
        time.sleep(0.3)
        u.mouse_event(0x0002, 0, 0, 0, 0)
        time.sleep(1.3)                     # let the geometry keeper flush its baseline

        def slide(dy, steps=8):
            for i in range(1, steps + 1):
                u.SetCursorPos(hx, hy + dy * i // steps)
                time.sleep(0.05)
            time.sleep(1.4)                 # debounce (0.8s) + save

        before = geom()
        slide(100)
        down = geom()
        d_down = (down["windowY"] - before["windowY"], down["windowX"] - before["windowX"])
        print("drag DOWN 100 -> delta (dY,dX) =", d_down)

        before = geom()
        slide(0)                            # back to the original cursor Y => -100 on the pet
        up = geom()
        d_up = (up["windowY"] - before["windowY"], up["windowX"] - before["windowX"])
        print("drag UP 100   -> delta (dY,dX) =", d_up)

        u.mouse_event(0x0004, 0, 0, 0, 0)

        print("saved log:", saved_lines()[-4:])
        ok = (60 < d_down[0] < 150 and abs(d_down[1]) < 20 and
              -150 < d_up[0] < -60 and abs(d_up[1]) < 20)
        print("RESULT:", "PASS - vertical drag follows the cursor" if ok else "FAIL")
        return 0 if ok else 1
    finally:
        proc.terminate()
        time.sleep(0.5)
        write_cfg(dict(windowWidth=407, windowHeight=579, windowX=3813, windowY=362))
        print("config restored:", geom())


if __name__ == "__main__":
    sys.exit(main())
