import ctypes, ctypes.wintypes as wt, subprocess, time, os
from PIL import ImageGrab
ctypes.windll.shcore.SetProcessDpiAwareness(2)
u=ctypes.windll.user32
FW=u.FindWindowW; FW.restype=ctypes.c_void_p; FW.argtypes=[ctypes.c_wchar_p,ctypes.c_wchar_p]

base=os.path.dirname(os.path.abspath(__file__))
p=subprocess.Popen(['./StarryDeskPet.exe','-logFile',os.path.join(base,'gl.log')],cwd=base)
time.sleep(10)
hwnd=FW('UnityWndClass',None)
print('hwnd',hex(hwnd or 0))
r=wt.RECT(); u.GetWindowRect(hwnd,ctypes.byref(r))
print('phys rect',(r.left,r.top,r.right,r.bottom))
im=ImageGrab.grab(all_screens=True).convert('RGB')
crop=im.crop((r.left,r.top,r.right,r.bottom))
crop.resize((crop.width*2,crop.height*2)).save(os.path.join(base,'Shots','gl_exact.png'))
# sample center
print('center px',im.getpixel(((r.left+r.right)//2,(r.top+r.bottom)//2)))
p.terminate()
