"""Inspect the pet window's extended styles / layered attributes (diagnostic only)."""
import ctypes
import ctypes.wintypes as wt

user32 = ctypes.windll.user32
dwm = ctypes.windll.dwmapi

pid_target = None
for line in open("run_ck.log", "rb").read().decode("utf8", "replace").splitlines():
    pass


def find_by_title(sub):
    found = []

    @ctypes.WINFUNCTYPE(ctypes.c_bool, wt.HWND, wt.LPARAM)
    def cb(hwnd, l):
        n = user32.GetClassNameW(hwnd, ctypes.create_unicode_buffer(256), 256)
        title = ctypes.create_unicode_buffer(512)
        user32.GetWindowTextW(hwnd, title, 512)
        cls = ctypes.create_unicode_buffer(256)
        user32.GetClassNameW(hwnd, cls, 256)
        pid = wt.DWORD()
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
        found.append((hwnd, cls.value, title.value, pid.value))
        return True

    user32.EnumWindows(cb, 0)
    return found


for hwnd, cls, title, pid in find_by_title(""):
    if "Starry" in title or "Unity" in cls:
        ex = user32.GetWindowLongW(hwnd, -20)
        flags = []
        if ex & 0x00080000: flags.append("WS_EX_LAYERED")
        if ex & 0x00000008: flags.append("WS_EX_TOPMOST")
        if ex & 0x00000020: flags.append("WS_EX_TRANSPARENT")
        if ex & 0x00000080: flags.append("WS_EX_TOOLWINDOW")
        if ex & 0x00000100: flags.append("WS_EX_WINDOWEDGE")
        colref = wt.DWORD()
        alpha = wt.BYTE()
        lflags = wt.DWORD()
        ok = user32.GetLayeredWindowAttributes(hwnd, ctypes.byref(colref), ctypes.byref(alpha), ctypes.byref(lflags))
        r = wt.RECT()
        user32.GetWindowRect(hwnd, ctypes.byref(r))
        print(f"hwnd={hwnd:#x} pid={pid} class={cls!r} title={title!r}")
        print(f"  exstyle={ex:#x} {'|'.join(flags) or '(none)'}")
        print(f"  layeredAttrs ok={ok} key=0x{colref.value:06x} alpha={alpha.value} flags={lflags.value:#x}"
              f" (LWA_ALPHA={bool(lflags.value & 2)} LWA_COLORKEY={bool(lflags.value & 1)})")
        print(f"  rect=({r.left},{r.top})-({r.right},{r.bottom}) size={r.right-r.left}x{r.bottom-r.top}")
