# gira dentro la window station isolata: appunti separati da quelli dell'utente
import sys,os,time,subprocess,traceback; sys.path.insert(0,os.path.dirname(__file__))
base=sys.argv[1]; sys.stdout=sys.stderr=open(base+'/clip.txt','w',encoding='utf8')
try:
    from drive import *; from PIL import Image
    u.IsWindowVisible=lambda h: u.GetWindowLongW(h,-16)&0x10000000
    k=C.windll.kernel32; k.GlobalLock.restype=C.c_void_p; k.GlobalLock.argtypes=[C.c_void_p]; k.GlobalSize.argtypes=[C.c_void_p]; k.GlobalSize.restype=C.c_size_t; k.GlobalAlloc.restype=C.c_void_p; k.GlobalUnlock.argtypes=[C.c_void_p]
    u.GetClipboardData.restype=C.c_void_p; u.SetClipboardData.argtypes=[C.c_uint,C.c_void_p]
    d=base+'/runB'; env=dict(os.environ,SNAPBLOOD_DATA=d)
    go=lambda *a: subprocess.Popen([d+'/SnapBlood.exe',*a],env=env,cwd=d)
    def formats():
        u.OpenClipboard(None); f=0; o={}
        while (f:=u.EnumClipboardFormats(f)):
            b=C.create_unicode_buffer(99); n=b.value if u.GetClipboardFormatNameW(f,b,99) else f; n=b.value or f
            h=u.GetClipboardData(f); 
            if f in(2,14,9): o[n]=b'';continue
            s=k.GlobalSize(h); p=k.GlobalLock(h); o[n]=C.string_at(p,s) if p else b''; k.GlobalUnlock(h)
        u.CloseClipboard(); return o
    print('appunti iniziali (isolati):',list(formats()))
    p=go('--autostart'); time.sleep(1); go('--file',base+'/foto.png'); time.sleep(1.2)
    print('schermo',u.GetSystemMetrics(0),u.GetSystemMetrics(1),'finestre',wins(p.pid)); w=[x for x in wins(p.pid) if 'foto' in x[2]]; u.SetWindowPos(w[0][0],0,0,0,1100,890,4); time.sleep(.4); w=[x for x in wins(p.pid) if 'foto' in x[2]]
    h=w[0][0]; x=w[0][3][2]; press(h,x-353,67); time.sleep(.8)
    o=formats(); print('dopo Copia:',{a:len(b) for a,b in o.items()})
    if 'PNG' in o:
        import io,numpy as np; a=np.asarray(Image.open(io.BytesIO(o['PNG'])).convert('RGBA')); r=np.asarray(Image.open(base+'/in/Mix.png').convert('RGBA')); print('PNG negli appunti = immagine:',a.shape==r.shape and (a==r).all())
    shot(h,base+'/clip.png')
    for y in wins(p.pid): u.PostMessageW(y[0],0x10,0,0) if ' – ' in y[2] else None
    time.sleep(.6); go('--clipboard'); time.sleep(1.2); print('--clipboard apre:',[y[1:4] for y in wins(p.pid)])
    for y in wins(p.pid): u.PostMessageW(y[0],0x10,0,0) if ' – ' in y[2] else None
    # testo negli appunti: niente editor
    time.sleep(.5); go('--exit'); p.wait(5); print('chiuso',p.returncode)
except Exception: traceback.print_exc()
sys.stdout.flush()
