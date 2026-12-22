"""Paint the SECONDARY monitor white, launch pet, capture, report where non-white pixels are."""
import ctypes, ctypes.wintypes as wt, subprocess, time, os
from PIL import ImageGrab
ctypes.windll.shcore.SetProcessDpiAwareness(2)
u=ctypes.windll.user32; g=ctypes.windll.gdi32

# secondary monitor rect
mon=[]
@ctypes.WINFUNCTYPE(ctypes.c_bool,wt.HMONITOR,wt.HDC,ctypes.POINTER(wt.RECT),wt.LPARAM)
def cb(hm,dc,rc,d):
    r=rc.contents; mon.append((r.left,r.top,r.right,r.bottom)); return True
u.EnumDisplayMonitors(None,None,cb,0)
sec=[m for m in mon if m[0]>=2000] or mon
l,t,r,b=sec[0]; print('secondary',sec[0])
hinst=ctypes.windll.kernel32.GetModuleHandleW(None)
WNDPROC=ctypes.WINFUNCTYPE(ctypes.c_ssize_t,wt.HWND,wt.UINT,wt.WPARAM,wt.LPARAM)
def _wndproc(h,m,w,l):
    u.DefWindowProcW(h,m,wt.WPARAM(w),wt.LPARAM(l))
    return 0
proc=WNDPROC(_wndproc)
class W(ctypes.Structure):
    _fields_=[("cbSize",wt.UINT),("style",wt.UINT),("lpfnWndProc",WNDPROC),("cbClsExtra",ctypes.c_int),
              ("cbWndExtra",ctypes.c_int),("hInstance",wt.HINSTANCE),("hIcon",wt.HICON),
              ("hCursor",wt.HANDLE),("hbrBackground",wt.HBRUSH),("lpszMenuName",wt.LPCWSTR),
              ("lpszClassName",wt.LPCWSTR),("hIconSm",wt.HICON)]
cls=W(); cls.cbSize=ctypes.sizeof(W); cls.lpfnWndProc=proc; cls.hInstance=hinst
cls.lpszClassName="Wbg2"; cls.hbrBackground=g.CreateSolidBrush(0xFFFFFF)
u.RegisterClassExW(ctypes.byref(cls))
hwnd=u.CreateWindowExW(0,"Wbg2","w",0x80000000|0x10000000|0x8,l,t,r-l,b-t,None,None,hinst,None)
u.ShowWindow(hwnd,5); u.UpdateWindow(hwnd)
hdc=u.GetDC(hwnd); rect=wt.RECT(0,0,r-l,b-t); u.FillRect(hdc,ctypes.byref(rect),g.CreateSolidBrush(0xFFFFFF)); u.ReleaseDC(hwnd,hdc)
time.sleep(0.5)

base=os.path.dirname(os.path.abspath(__file__))
p=subprocess.Popen(['./StarryDeskPet.exe','-logFile',os.path.join(base,'wbg2.log')],cwd=base)
time.sleep(10)
im=ImageGrab.grab(all_screens=True).convert('RGB')
im.crop((l,t,r,b)).save(os.path.join(base,'Shots','whitebg2_sec.png'))
px=im.load()
nonwhite=[]
for y in range(t,b,4):
    for x in range(l,r,4):
        if sum(px[x,y])<720: nonwhite.append((x,y))
print('nonwhite count',len(nonwhite))
if nonwhite:
    xs=[p[0] for p in nonwhite]; ys=[p[1] for p in nonwhite]
    print('bbox',min(xs),min(ys),max(xs),max(ys))
u.DestroyWindow(hwnd); p.terminate()
