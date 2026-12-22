"""Read the real Unity window rect/style and sample pixels at its expected location."""
import ctypes, ctypes.wintypes as wt, subprocess, time, os
from PIL import ImageGrab
ctypes.windll.shcore.SetProcessDpiAwareness(2)
u = ctypes.windll.user32

GWL_STYLE = -16
GWL_EXSTYLE = -20

def info(pid):
    out=[]
    @ctypes.WINFUNCTYPE(ctypes.c_bool, wt.HWND, wt.LPARAM)
    def cb(h,l):
        p=wt.DWORD(); u.GetWindowThreadProcessId(h,ctypes.byref(p))
        if p.value!=pid: return True
        c=ctypes.create_unicode_buffer(128); u.GetClassNameW(h,c,128)
        if c.value!='UnityWndClass' or not u.IsWindowVisible(h): return True
        r=wt.RECT(); u.GetWindowRect(h,ctypes.byref(r))
        style=u.GetWindowLongW(h,GWL_STYLE); ex=u.GetWindowLongW(h,GWL_EXSTYLE)
        out.append(dict(hwnd=h,rect=(r.left,r.top,r.right,r.bottom),style=hex(style&0xffffffff),ex=hex(ex&0xffffffff)))
        return True
    u.EnumWindows(cb,0)
    return out

base=os.path.dirname(os.path.abspath(__file__))
p=subprocess.Popen(['./StarryDeskPet.exe','-logFile',os.path.join(base,'compact_probe.log')],cwd=base)
for t in [3,6,9,12]:
    time.sleep(t - (time.time()-t0) if False else 0)
    time.sleep(3)
    print('t~',t, info(p.pid))
    im=ImageGrab.grab(all_screens=True).convert('RGB')
    # sample where pet should be per config
    for (x,y) in [(3910+200,590+300),(3927+200,590+300),(200,300)]:
        if x<im.width and y<im.height:
            print('  px',x,y,im.getpixel((x,y)))
p.terminate()
