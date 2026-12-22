import ctypes, ctypes.wintypes as wt, subprocess, time, os
from PIL import Image
u=ctypes.windll.user32; g=ctypes.windll.gdi32
FW=u.FindWindowW; FW.restype=ctypes.c_void_p; FW.argtypes=[ctypes.c_wchar_p,ctypes.c_wchar_p]

def grab(hwnd,path):
    r=wt.RECT(); u.GetWindowRect(hwnd,ctypes.byref(r))
    w=r.right-r.left; h=r.bottom-r.top
    hdc=u.GetWindowDC(hwnd); mdc=g.CreateCompatibleDC(hdc)
    bmp=g.CreateCompatibleBitmap(hdc,w,h); g.SelectObject(mdc,bmp)
    ok=u.PrintWindow(hwnd,mdc,2)
    class BIH(ctypes.Structure):
        _fields_=[("biSize",wt.DWORD),("biWidth",wt.LONG),("biHeight",wt.LONG),("biPlanes",wt.WORD),
                  ("biBitCount",wt.WORD),("biCompression",wt.DWORD),("biSizeImage",wt.DWORD),
                  ("biXPelsPerMeter",wt.LONG),("biYPelsPerMeter",wt.LONG),("biClrUsed",wt.DWORD),("biClrImportant",wt.DWORD)]
    bi=BIH(); bi.biSize=ctypes.sizeof(BIH); bi.biWidth=w; bi.biHeight=-h; bi.biPlanes=1; bi.biBitCount=32
    buf=ctypes.create_string_buffer(w*h*4); g.GetDIBits(mdc,bmp,0,h,buf,ctypes.byref(bi),0)
    img=Image.frombuffer("RGBA",(w,h),buf,"raw","BGRA",0,1)
    img.convert("RGB").save(path)
    print("PrintWindow",ok,"rect",(w,h),"->",path)
    g.DeleteObject(bmp); g.DeleteDC(mdc); u.ReleaseDC(hwnd,hdc)

base=os.path.dirname(os.path.abspath(__file__))
p=subprocess.Popen(['./StarryDeskPet.exe','-logFile',os.path.join(base,'pwl.log')],cwd=base)
time.sleep(9)
hwnd=FW('UnityWndClass',None)
print('hwnd',hex(hwnd or 0))
if hwnd: grab(hwnd,os.path.join(base,'Shots','pw_live.png'))
p.terminate()
