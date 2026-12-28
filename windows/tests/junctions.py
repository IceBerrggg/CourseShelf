# Single-lesson integration check for the 12,780.166 s reference capture.
from pathlib import Path
import subprocess as sp, numpy as np, sys
from scipy.signal import correlate
from concurrent.futures import ThreadPoolExecutor
root=Path("build/test/capture-01. 绪论&线性表上-12780")
sr=16000
def decode(file,start=None,length=None):
    args=["ffmpeg","-nostdin","-v","error","-xerror"]
    if start!=None:args+=["-ss",str(start)]
    args+=["-i",str(file)]
    if length!=None:args+=["-t",str(length)]
    args+=["-vn","-ac","1","-ar",str(sr),"-f","f32le","-"]
    return np.frombuffer(sp.check_output(args),dtype="<f4")
def envelope(x):
    return np.log(.0004+np.sqrt((x[:len(x)//80*80].reshape(-1,80)**2).mean(axis=1)))
def align(ref,sample,center):
    # Time offset of the independently recorded sample against the long take.
    a=ref[center-800:center+800]
    b=sample[center-1300:center+1300]
    a=a-a.mean()
    c=np.r_[0.,np.cumsum(b,dtype=float)]
    d=np.r_[0.,np.cumsum(b*b,dtype=float)]
    var=d[len(a):]-d[:-len(a)]-(c[len(a):]-c[:-len(a)])**2/len(a)
    score=correlate(b,a,mode='valid')/np.sqrt(np.maximum(var,.001)*max(np.dot(a,a),.001))
    i=int(np.argmax(score))
    return (i-500)*80,float(score[i])
def getjoin(i):
    before=root/('clip%03d.mp4'%i)
    after=root/('clip%03d.mp4'%(i+1))
    extra=root/('join%03d.mp4'%i)
    if not extra.is_file():return
    a=np.r_[decode(before,340,15)[:15*sr],decode(after,0,15)[:15*sr]]
    b=decode(extra)
    if min(len(a),len(b))<29*sr:raise ValueError(i)
    ea,eb=envelope(a),envelope(b)
    left,lc=align(ea,eb,1500)
    right,rc=align(ea,eb,4500)
    print('%02d   %+6.3f / %4.2f    %+6.3f / %4.2f    change %+6.3f'%(i,left/sr,lc,right/sr,rc,(right-left)/sr),flush=True)
    if min(lc,rc)<.46 or abs(right-left)>2*sr:
        print('Review',i,flush=True)
        return
    if 'fix' not in sys.argv:return
    # Quiet transition points close to matching speech.
    def splice(center,shift):
        t=np.arange((center-2)*sr,(center+2)*sr,160)
        z=a*a
        s=b*b
        def power(sig,at):
            cum=np.r_[0.,np.cumsum(sig,dtype=float)]
            return cum[at+560]-cum[at-560]
        return int(t[np.argmin(power(z,t)+power(s,t+shift))])
    p,q=splice(7,left),splice(23,right)
    if p+left<0 or q+right>=len(b):raise ValueError(i)
    z=b[p+left:q+right].copy()
    if len(z)!=q-p:
        # Keep pitch when matching the precisely measured duration.
        r=sp.run(['ffmpeg','-loglevel','error','-f','f32le','-ar',str(sr),'-ac','1','-i','-','-af','atempo=%.9f'%(len(z)/(q-p)),'-f','f32le','-'],input=z.tobytes(),stdout=sp.PIPE,check=True)
        z=np.frombuffer(r.stdout,dtype='<f4')
        if abs(len(z)-(q-p))>.1*sr:raise ValueError(i)
        z=np.interp(np.linspace(0,len(z)-1,q-p),np.arange(len(z)),z).astype('<f4')
    ramp=np.linspace(0,1,480)
    z[:480]=ramp*z[:480]+(1-ramp)*a[p:p+480]
    z[-480:]=ramp*a[q-480:q]+(1-ramp)*z[-480:]
    np.savez(root/('fix%03d.npz'%i),start=p,audio=z)
def assemble():
    with open(root/'patched.raw','wb') as sink:
        tail=None
        for i in range(36):
            samples=decode(root/('clip%03d.mp4'%i))
            need=355*sr if i!=35 else int(355.166*sr)
            if abs(len(samples)-need)>.4*sr:print('Check duration',i,len(samples)/sr)
            x=np.zeros(need,dtype='<f4')
            x[:min(need,len(samples))]=samples[:need]
            if tail is not None:
                data=np.r_[tail,x[:15*sr]]
                with np.load(root/('fix%03d.npz'%(i-1))) as fix:
                    s=int(fix['start'])
                    data[s:s+len(fix['audio'])]=fix['audio']
                data.tofile(sink)
            x[15*sr if i else 0:-15*sr].tofile(sink)
            tail=x[-15*sr:]
        tail.tofile(sink)
if 'assemble' in sys.argv:assemble()
else:
    with ThreadPoolExecutor(max_workers=3) as pool:
        list(pool.map(getjoin,range(35)))
