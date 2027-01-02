import ctypes as C,sys,os
from ctypes import wintypes as W
u=C.WinDLL('user32',use_last_error=True);k=C.WinDLL('kernel32',use_last_error=True);P=C.c_void_p
u.GetProcessWindowStation.restype=P;u.CreateWindowStationW.restype=P;u.SetProcessWindowStation.argtypes=[P];u.CreateDesktopW.restype=P;u.CreateDesktopW.argtypes=[W.LPCWSTR,P,P,W.DWORD,W.DWORD,P]
old=u.GetProcessWindowStation();s=u.CreateWindowStationW(None,0,0x37F,None);assert s,C.get_last_error()
assert u.SetProcessWindowStation(s);d=u.CreateDesktopW('Default',None,None,0,0x1FF,None);e=C.get_last_error();u.SetProcessWindowStation(old);assert d,e
n=C.create_unicode_buffer(200);u.GetUserObjectInformationW.argtypes=[P,C.c_int,P,W.DWORD,P];u.GetUserObjectInformationW(s,2,n,400,None);print('stazione',n.value)
class SI(C.Structure):_fields_=[('cb',W.DWORD),('r',W.LPWSTR),('desk',W.LPWSTR),('t',W.LPWSTR)]+[(f'x{i}',W.DWORD) for i in range(8)]+[('sw',W.WORD),('c2',W.WORD),('r2',P),('a',P),('b',P),('c',P)]
class PI(C.Structure):_fields_=[('p',P),('t',P),('pid',W.DWORD),('tid',W.DWORD)]
si=SI();si.cb=C.sizeof(SI);si.desk=n.value+'\\Default';pi=PI()
b=os.path.expanduser('~/blood-setup').replace('\\','/');cmd=C.create_unicode_buffer(f'"{sys.executable}" "{b}/ui/clip_in.py" "{b}/cmp"')
assert k.CreateProcessW(None,cmd,None,None,False,0x08000000,None,None,C.byref(si),C.byref(pi)),C.get_last_error()
k.WaitForSingleObject.argtypes=[P,W.DWORD];print('esito',k.WaitForSingleObject(pi.p,40000));print(open(b+'/cmp/clip.txt',encoding='utf8').read())
