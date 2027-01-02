# Stesse azioni sulle due app, alternate; tempi misurati da fuori (dal lancio del comando alla finestra visibile)
import sys,time,os,subprocess,ctypes as C,statistics as S
from ctypes import wintypes as W
sys.path.insert(0,os.path.dirname(__file__)); from drive import *
base=os.path.expanduser('~/blood-setup/cmp').replace('\\','/'); k=C.windll.kernel32; ps=C.windll.psapi
k.OpenProcess.restype=C.c_void_p; ps.GetProcessMemoryInfo.argtypes=[C.c_void_p,C.c_void_p,W.DWORD]; k.CloseHandle.argtypes=[C.c_void_p]
class M(C.Structure): _fields_=[('cb',W.DWORD),('pf',W.DWORD)]+[(n,C.c_size_t) for n in('pw','ws','a','b','c','d','e','pk','priv')]
def mem(pid):
    h=k.OpenProcess(0x410,0,pid); m=M(C.sizeof(M)); ps.GetProcessMemoryInfo(h,C.byref(m),m.cb); k.CloseHandle(h); return m.ws/2**20,m.priv/2**20
L8=os.path.join(os.environ['LOCALAPPDATA'],'SnapEightCmp','log.txt')
A={'SnapEight':(base+'/run8','SnapEight.exe',L8),'SnapBlood':(base+'/runB','SnapBlood.exe',base+'/runB/log.txt')}
def text(p): return open(p,encoding='utf8',errors='replace').read() if os.path.exists(p) else ''
def until(f,limit=8):
    t=time.perf_counter()
    while time.perf_counter()-t<limit:
        r=f()
        if r: return r,(time.perf_counter()-t)*1000
        time.sleep(.002)
    return None,float('nan')
def big(pid,w=300): return [x for x in wins(pid) if x[4]==pid and x[3][2]>=w]
R={a:{} for a in A}
def put(a,n,v): R[a].setdefault(n,[]).append(v)
for rnd in range(int(sys.argv[1]) if len(sys.argv)>1 else 3):
    for a,(d,exe,log) in A.items():
        env=dict(os.environ,SNAPBLOOD_DATA=d)
        def go(*x): return subprocess.Popen([d+'/'+exe,*x],env=env,cwd=d)
        m=len(text(log)); t=time.perf_counter(); p=go('--autostart')
        until(lambda:'Avviato in' in text(log)[m:]); put(a,'avvio ms',(time.perf_counter()-t)*1000)
        time.sleep(3.5); ws,pr=mem(p.pid); put(a,'riposo ws MB',ws); put(a,'riposo privata MB',pr)
        for i in range(3):
            t=time.perf_counter(); go('--region'); w,_=until(lambda:big(p.pid,1500)); put(a,'overlay (comando->visibile) ms',(time.perf_counter()-t)*1000)
            if not w: print(a,'overlay mancante'); break
            time.sleep(.15); u.PostMessageW(w[0][0],0x100,27,0); until(lambda:not big(p.pid,1500)); time.sleep(.15)
        t=time.perf_counter(); n=len(os.listdir(d+'/captures')); go('--fullscreen'); until(lambda:len(os.listdir(d+'/captures'))>n); put(a,'schermo intero->file ms',(time.perf_counter()-t)*1000)
        w,_=until(lambda:big(p.pid),3); time.sleep(.7)
        ws,pr=mem(p.pid); put(a,'storico privata MB',pr)
        for x in big(p.pid): u.PostMessageW(x[0],0x10,0,0)
        time.sleep(.3)
        t=time.perf_counter(); go('--file',base+'/foto.png'); w,_=until(lambda:big(p.pid,400)); put(a,'editor ms',(time.perf_counter()-t)*1000)
        time.sleep(1); ws,pr=mem(p.pid); put(a,'editor ws MB',ws); put(a,'editor privata MB',pr)
        if w and rnd==0: shot(w[0][0],base+f'/ed-{a}.png')
        for x in big(p.pid): u.PostMessageW(x[0],0x10,0,0)
        time.sleep(.3); go('--exit')
        try: p.wait(4)
        except Exception: print(a,'non si chiude'); p.kill()
for n in R['SnapEight']: print(f"{n:34} SnapEight {S.median(R['SnapEight'][n]):8.1f}   SnapBlood {S.median(R['SnapBlood'].get(n,[float('nan')])):8.1f}")
for a,(d,e,log) in A.items():
    import re
    print(a,'overlay interno',re.findall(r'Overlay visibile in (\d+) ms',text(log)),'avvio interno',re.findall(r'Avviato in (\d+) ms',text(log)))
