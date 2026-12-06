# Original procedural audio previews for TX/RX. 48 kHz mono 16-bit. Loops are periodic by construction.
import numpy as np, wave, os
SR=48000; LOOP=15.0; N=int(SR*LOOP); rng=np.random.default_rng(7)
def q(f): return round(f*LOOP)/LOOP          # snap to whole cycles per loop => seamless

def pnoise(lo,hi,seed,slope=0.0):             # periodic band-limited noise, unit rms
    r=np.random.default_rng(seed); n=N; X=np.fft.rfft(r.standard_normal(n)); f=np.fft.rfftfreq(n,1/SR)
    m=np.clip((f-lo)/max(lo*.3,1),0,1)*np.clip((hi-f)/max(hi*.3,1),0,1)
    m=m*(np.maximum(f,1)/1000.0)**slope
    x=np.fft.irfft(X*m,n); return x/np.sqrt(np.mean(x**2))

# variant: partials (freq, amp, phase-seed), noise layers, slow modulation cycles
def partials(v,role):
    rx=role=='RX'
    if v==1:   # deep industrial hum
        f0=50 if not rx else 55
        return [(f0*k,a) for k,a in [(1,1),(2,.8),(3,.5),(4,.3),(6,.18),(8,.08),(.5,.35)]]
    if v==2:   # high-energy laser resonance (beating pairs, bright but smooth)
        b=110 if not rx else 98
        return [(b,.6),(b*2,.5),(b*3.01,.35),(b*5,.28),(b*5.02,.28),(b*8,.2),(b*12.01,.12),(b*12.04,.12),(b*20,.05)]
    # 3 layered electromagnetic hum
    f0=100 if not rx else 90
    return [(f0,.8),(f0*1.5,.45),(f0*2,.5),(f0*3,.3),(f0*5,.12),(f0*.5,.4)]

def noise_layer(v,role):
    rx=role=='RX'; s=(1 if role=='TX' else 2)*10+v
    if v==1: return .35*pnoise(20,160,s)+.08*pnoise(300,1200,s+50)
    if v==2: return .05*pnoise(2500,7000,s,-0.5)+.12*pnoise(150,900,s+50)
    return .10*pnoise(800,4500,s,-0.3)+.22*pnoise(40,300,s+50)

def tonal(v,role,t,fm,seedoff=0):
    """t seconds array, fm frequency multiplier array (phase integrated)."""
    ph=2*np.pi*np.cumsum(fm)/SR; out=0
    for i,(f,a) in enumerate(partials(v,role)):
        f=q(f) if fm is None else f
        out=out+a*np.sin(f*ph+i*1.7+seedoff)
    return out

def mod(t,cyc,depth,ph=0): return 1+depth*np.sin(2*np.pi*cyc*t/LOOP+ph)

def loop(v,role):
    if v==4:
        a,b=loop(3,role),loop(2,role); return a/np.sqrt(np.mean(a**2))+.3*b/np.sqrt(np.mean(b**2))
    t=np.arange(N)/SR; ph=2*np.pi*t; x=0
    for i,(f,a) in enumerate(partials(v,role)):
        f=q(f); g=a
        # slow independent amplitude drift per partial (whole cycles => seamless), no pulses
        g=g*mod(t,2+i%4,.12,i)
        sub=0
        if v==2:  # slow gentle FM shimmer
            sub=.6*np.sin(2*np.pi*3*t/LOOP+i)
        x=x+g*np.sin(f*ph+i*1.7+sub*(f/400))
    x=x/np.sqrt(np.mean(x**2))
    x=x*.8+noise_layer(v,role)
    x=x*mod(t,5 if v!=2 else 7,.08)
    return x

def finish(x,peak_db):
    x=x-np.mean(x); x=np.tanh(x/ (np.max(np.abs(x))*1.0)*1.2)  # soft clip curve, no hard clip
    return x/np.max(np.abs(x))*10**(peak_db/20)
def write(path,x):
    with wave.open(path,'wb') as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(SR)
        w.writeframes((np.clip(x,-1,1)*32767).astype('<i2').tobytes())

def ramp(v,role,up):
    if v==4:
        a,b=ramp(3,role,up),ramp(2,role,up); return a/np.sqrt(np.mean(a**2))+.3*b/np.sqrt(np.mean(b**2))
    dur=3.0 if up else 3.8; n=int(SR*dur); t=np.arange(n)/SR; u=t/dur
    s=u**2*(3-2*u) if up else 1-(u**2*(3-2*u))
    fm=0.25+0.75*s**.8                           # pitch rises/falls
    env=s**1.3 if up else s**1.1
    x=tonal(v,role,t,fm)
    x=x/np.sqrt(np.mean(x**2))*.8
    nz=np.tile(noise_layer(v,role),1+n//N)[:n]
    x=(x+nz*(.5+.5*s))*env
    if up:  # ease in start, hold into steady state
        x*=np.minimum(1,t/.15)
    else:
        x*=np.minimum(1,(dur-t)/.3)
    return x

names={1:'DeepIndustrialHum',2:'LaserResonance',3:'LayeredEMHum',4:'EMHumWithLaserHint'}
for role,pk in (('TX',-3.0),('RX',-6.5)):
    for v in (1,2,3,4):
        base=f'{role}_V{v}_{names[v]}'
        L=loop(v,role)
        if role=='RX': # slightly softer/darker
            X=np.fft.rfft(L); f=np.fft.rfftfreq(N,1/SR); L=np.fft.irfft(X/(1+(f/1800)**2),N)
        write(f'{base}_Loop15s.wav',finish(L,pk))
        for up in (True,False):
            r=ramp(v,role,up)
            if role=='RX':
                X=np.fft.rfft(r); f=np.fft.rfftfreq(len(r),1/SR); r=np.fft.irfft(X/(1+(f/1800)**2),len(r))
            write(f'{base}_Power{"Up" if up else "Down"}.wav',finish(r,pk))

# ---- collision cues (V4 timbre, one-shots) ----
def v4(t,fm,role='TX'):
    a=tonal(3,role,t,fm); b=tonal(2,role,t,fm)
    return a/np.sqrt(np.mean(a**2))+.3*b/np.sqrt(np.mean(b**2))
def lp(x,fc):
    X=np.fft.rfft(x); f=np.fft.rfftfreq(len(x),1/SR); return np.fft.irfft(X/(1+(f/fc)**2),len(x))
def fade(x,ms=8):
    n=int(SR*ms/1000); x=x.copy(); x[:n]*=np.linspace(0,1,n); x[-n:]*=np.linspace(1,0,n); return x
def crackle(n,dens,seed):
    r=np.random.default_rng(seed); x=np.zeros(n); k=r.random(n)<dens
    x[k]=r.standard_normal(k.sum()); X=np.fft.rfft(x); f=np.fft.rfftfreq(n,1/SR)
    m=np.clip((f-1200)/500,0,1)/(1+(f/6000)**2); return np.fft.irfft(X*m,n)
def col1():   # BlockedCutoff: hum sags in pitch, low thump
    n=int(SR*1.3); t=np.arange(n)/SR
    fm=.3+.7*np.exp(-t/.18); x=v4(t,fm)*np.exp(-t/.35)
    thump=np.sin(2*np.pi*np.cumsum(35+45*np.exp(-t/.06))/SR)*np.exp(-t/.12)*2.5
    return lp(x,2500)*.7+thump
def col2():   # ArcZap: hum ducks, soft electrical crackle + short ring
    n=int(SR*1.1); t=np.arange(n)/SR
    hum=v4(t,np.ones(n))*.5*(.35+.65*np.exp(-t/.25))*np.exp(-t/.7)
    ck=crackle(n,.02,3)*np.exp(-t/.12); ck=ck/np.max(np.abs(ck))*1.8
    ring=sum(np.sin(2*np.pi*f*t)*np.exp(-t/d) for f,d in ((660,.25),(990,.18),(1485,.1)))*.5
    return lp(hum,3000)+ck+ring*np.minimum(1,t/.004)
def col3():   # SoftDeflect: pitch chirps up then collapses, smooth ping tail
    n=int(SR*1.4); t=np.arange(n)/SR
    fm=np.where(t<.12,1+4*t/.12*.5,2.0*np.exp(-(t-.12)/.2)+.3); x=v4(t,fm)*np.exp(-t/.3)
    ping=np.sin(2*np.pi*1320*t)*np.exp(-t/.35)*.6*np.minimum(1,t/.003)
    return lp(x,3500)*.8+ping
for nm,fn in (('BlockedCutoff',col1),):
    x=fn(); x=x-np.mean(x); x=np.tanh(x/np.max(np.abs(x))*1.2); x=fade(x/np.max(np.abs(x))*10**(-4/20))
    write(f'Collision_{nm}.wav',x)
# verification
import glob
for p in sorted(glob.glob('*.wav')):
    with wave.open(p) as w: d=np.frombuffer(w.readframes(w.getnframes()),'<i2')/32768
    pk=np.abs(d).max(); line=f'{p:48s} {len(d)/SR:5.2f}s peak {20*np.log10(pk):5.1f}dB rms {20*np.log10(np.sqrt((d**2).mean())):5.1f}dB'
    if 'Loop' in p: line+=f' seam jump {abs(d[0]-d[-1]):.4f} (typ step {np.abs(np.diff(d)).mean():.4f})'
    print(line)
