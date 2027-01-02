"""Pilota SnapBlood coi messaggi: shot <file> [classe/titolo], click, drag, key, text, list."""
import ctypes as C, sys, time
from ctypes import wintypes as W
u=C.windll.user32; g=C.windll.gdi32
u.SetProcessDpiAwarenessContext(C.c_void_p(-4))
u.SendMessageW.argtypes=[W.HWND,C.c_uint,C.c_size_t,C.c_ssize_t]; u.PostMessageW.argtypes=u.SendMessageW.argtypes
u.GetDC.restype=C.c_void_p; g.CreateCompatibleDC.restype=C.c_void_p; g.CreateCompatibleDC.argtypes=[C.c_void_p]
g.CreateCompatibleBitmap.restype=C.c_void_p; g.CreateCompatibleBitmap.argtypes=[C.c_void_p,C.c_int,C.c_int]; g.SelectObject.argtypes=[C.c_void_p,C.c_void_p]
g.GetDIBits.argtypes=[C.c_void_p,C.c_void_p,C.c_uint,C.c_uint,C.c_void_p,C.c_void_p,C.c_uint]; u.PrintWindow.argtypes=[W.HWND,C.c_void_p,C.c_uint]
def wins(pid=None):
    out=[]
    @C.WINFUNCTYPE(C.c_bool,W.HWND,W.LPARAM)
    def cb(h,_):
        if u.IsWindowVisible(h):
            c=C.create_unicode_buffer(200); u.GetClassNameW(h,c,200); t=C.create_unicode_buffer(300); u.GetWindowTextW(h,t,300)
            p=W.DWORD(); u.GetWindowThreadProcessId(h,C.byref(p)); r=W.RECT(); u.GetWindowRect(h,C.byref(r))
            if c.value.startswith('SnapBlood') or (pid and p.value==pid): out.append((h,c.value,t.value,(r.left,r.top,r.right-r.left,r.bottom-r.top),p.value))
        return True
    u.EnumWindows(cb,0); return out
def child(h,cls=None):
    out=[]
    @C.WINFUNCTYPE(C.c_bool,W.HWND,W.LPARAM)
    def cb(x,_):
        c=C.create_unicode_buffer(200); u.GetClassNameW(x,c,200); out.append((x,c.value)); return True
    u.EnumChildWindows(h,cb,0); return [x for x in out if cls is None or x[1]==cls]
def shot(h,path):
    from PIL import Image
    r=W.RECT(); u.GetWindowRect(h,C.byref(r)); w,ht=r.right-r.left,r.bottom-r.top
    dc=u.GetDC(None); m=g.CreateCompatibleDC(dc); b=g.CreateCompatibleBitmap(dc,w,ht); g.SelectObject(m,b); u.PrintWindow(h,m,2)
    hdr=(C.c_byte*40)(); C.memmove(hdr,(C.c_int*4)(40,w,-ht,0x200001),16); buf=(C.c_byte*(w*ht*4))(); g.GetDIBits(m,b,0,ht,buf,hdr,0)
    Image.frombuffer('RGB',(w,ht),bytes(buf),'raw','BGRX',0,1).save(path)
def lp(x,y): return (y<<16)|(x&0xffff)
def click(h,x,y,right=False):
    u.SendMessageW(h,0x200,0,lp(x,y)); d=(0x204,0x205) if right else (0x201,0x202)
    u.SendMessageW(h,d[0],1,lp(x,y)); u.SendMessageW(h,d[1],0,lp(x,y)); time.sleep(.05)
def drag(h,a,b):
    u.SendMessageW(h,0x200,0,lp(*a)); u.SendMessageW(h,0x201,1,lp(*a))
    for i in range(1,6): u.SendMessageW(h,0x200,1,lp(a[0]+(b[0]-a[0])*i//5,a[1]+(b[1]-a[1])*i//5))
    u.SendMessageW(h,0x202,0,lp(*b)); time.sleep(.05)
def key(h,k): u.SendMessageW(h,0x100,k,0); time.sleep(.05)
u.GetAncestor.restype=W.HWND; u.ChildWindowFromPointEx.restype=W.HWND; u.ChildWindowFromPointEx.argtypes=[W.HWND,W.POINT,C.c_uint]
def press(h,x,y,**kw):
    """Clic alle coordinate dello screenshot, mandato alla finestra figlia che sta lì."""
    r=W.RECT(); u.GetWindowRect(h,C.byref(r)); t=h
    while True:
        p=W.POINT(r.left+x,r.top+y); u.ScreenToClient(t,C.byref(p)); n=u.ChildWindowFromPointEx(t,p,1)
        if not n or n==t: break
        t=n
    click(t,p.x,p.y,**kw)
def log_since(mark,words,limit=25):
    t0=time.time()
    while time.time()-t0<limit:
        s=open('log.txt',encoding='utf8').read()[mark:]
        if any(w in s for w in words): return s
        time.sleep(.2)
    return open('log.txt',encoding='utf8').read()[mark:]
