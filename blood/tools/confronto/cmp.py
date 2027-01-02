import os,sys
from PIL import Image
import numpy as np
d=os.path.expanduser('~/blood-setup/cmp/')
def load(p):return np.asarray(Image.open(p).convert('RGBA')).astype(int)
def cmp(a,b,n):
    if not os.path.exists(b): print(f'{n:22} MANCA');return
    x,y=load(a),load(b)
    if x.shape!=y.shape: print(f'{n:22} DIMENSIONI {x.shape} {y.shape}');return
    e=np.abs(x-y).max(2);k=(e>0).sum()
    print(f'{n:22} {"IDENTICA" if k==0 else f"diversi {k} px ({100*k/e.size:.3f}%), max {e.max()}"}')
for f in sorted(os.listdir(d+'in')):
    if f.endswith('.pdf'): print(f, open(d+'in/'+f,'rb').read()==open(d+'out/'+f,'rb').read(), os.path.getsize(d+'in/'+f),os.path.getsize(d+'out/'+f));continue
    cmp(d+'in/'+f,d+'out/'+f,f)
    if f.startswith('fmt'): print('   byte uguali:',open(d+'in/'+f,'rb').read()==open(d+'out/'+f,'rb').read())
