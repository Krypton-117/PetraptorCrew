"""Offline modal body, granular fracture and dual-larynx source/filter sound project."""
from pathlib import Path
import numpy as np, scipy.signal as sig, subprocess, json
base=Path(__file__).resolve().parents[2];out=base/'Assets/Calls';out.mkdir(exist_ok=True)
fs=48000;seed=829014;stats=[]
# duration, relative pitch knots, timing of each syllable
voices={'rally':(.88,[124,188,130,92],[(0,.29),(.36,.45)]), 'alert':(.55,[160,289,198],[(0,.22),(.26,.19)]), 'retreat':(1.04,[172,128,100,65],[(0,.44),(.45,.51)]),'help':(1.24,[109,212,193,148,114],[(0,.75),(.82,.32)]),'roar':(1.38,[65,112,83,62,52],[(0,1.20)])}
def band(x,f,q):return sig.lfilter(*sig.iirpeak(f,q,fs=fs),x)
def norm(x):return x/max(1e-8,np.abs(x).max())
def tract(name,v):
 duration,knots,pulses=voices[name];sound=np.zeros(round(duration*fs));pitch=rng.uniform(.92,1.07)
 for start,d in pulses:
  t=np.arange(round(fs*d))/fs;u=t/d;noise=rng.normal(size=len(t));breath=norm(band(noise,1420,.83));flutter=norm(sig.sosfilt(sig.butter(3,38,fs=fs,output='sos'),noise))
  f=np.interp(u,np.linspace(0,1,len(knots)),knots)*pitch*(1+.08*flutter+.036*np.sin(2*np.pi*26*t))
  phase=np.cumsum(f)/fs
  def glottis(r):
   p=np.mod(phase*r,1);opening=np.where(p<.36,np.sin(p*np.pi/.72)**2,np.exp(-16*(p-.36)))
   return norm(np.gradient(opening))
  src=(glottis(1)+.6*glottis(.493)+.12*breath)*(.78+.21*np.cos(phase*np.pi*.521))
  resonant=sum(a*band(src,form*pitch,q) for form,q,a in [(207,2,1),(474,4,1.1),(870,4,.68),(1520,6,.35),(2760,5,.11)])
  x=np.tanh(4.1*resonant+.15*src+breath*.05)*np.minimum(1,u*14)*np.minimum(1,(1-u)*4)**1.5
  k=round(start*fs);sound[k:k+len(x)]+=x
 return sound
def impact(name):
 x=np.zeros(int(fs*.76));n={'ram':7,'crack':34,'bite':15,'feed':22}[name]
 for i in range(n):
  onset=0 if i==0 else int(fs*rng.exponential(.047))%int(fs*.33)
  if name=='feed' and i>9:onset+=int(.23*fs)
  t=np.arange(len(x)-onset)/fs;hard=name in ('ram','crack');tone=(rng.uniform(.92,1.09) if i==0 else rng.uniform(.74,1.65))
  impulse=np.zeros_like(t);impulse[0]=1
  if i:
   centers=[352,724,1822,3110] if hard else [178,322,638,1730];damp=rng.uniform(.007,.024);amp=rng.uniform(.05,.31)
  else:
   centers=[68,133,261,473,1370] if name=='ram' else [104,200,615,987];damp=.087 if name=='ram' else .049;amp=1
  # Vary each exciter and mode; use a short series of small high-density grains for shell delamination.
  src=sig.sosfilt(sig.butter(2,4100 if hard else 2000,fs=fs,output='sos'),rng.normal(size=len(t)))*np.exp(-t/.003)+impulse*4
  for j,center in enumerate(centers):
   freq=center*tone*rng.uniform(.94,1.06);wave=np.cos(2*np.pi*freq*(t+.004*(1-np.exp(-42*t))))*np.exp(-t*(1+j*.42)/damp)
   wave=wave[:min(len(wave),int(.27*fs))];mode=sig.fftconvolve(src[:1800],wave)[:len(t)]
   x[onset:onset+len(mode)]+=amp*norm(mode)*.76**j
  if name in ('feed','bite'):x[onset:]+=.49*amp*norm(band(src,rng.uniform(460,1650),1.9))*np.exp(-t/.025)
 return x
for i,name in enumerate([*voices,'bite','ram','crack','feed']):
 for v in range(2):
  key=seed+i*2+v;rng=np.random.default_rng(key);x=tract(name,v) if name in voices else impact(name)
  # Short early reflections, close-mic roll-off, soft knee and conservative Vorbis headroom.
  ir=np.zeros(5900);ir[0]=1;ir[[839,1381,2579,4983]]=[.18,-.13,.091,.05];x=sig.fftconvolve(x,ir)
  x=sig.sosfilt(sig.butter(3,[53,5350],btype='bandpass',fs=fs,output='sos'),x);x=np.tanh(2.2*norm(x));x[:96]*=np.linspace(0,1,96);x[-1800:]*=np.linspace(1,0,1800)
  x=x[:np.flatnonzero(abs(x)>.0008)[-1]+240];x*=min(.72/abs(x).max(),.115/np.mean(x**2)**.5)
  path=out/f'{name}{v}.ogg';common=['ffmpeg','-v','error','-nostdin']
  subprocess.run(common+['-y','-f','f32le','-ar',str(fs),'-ac','1','-i','pipe:0','-c:a','libvorbis','-q:a','6',str(path)],input=x.astype('<f4').tobytes(),check=True)
  y=np.frombuffer(subprocess.check_output(common+['-i',str(path),'-f','f32le','pipe:1']),'<f4');assert np.isfinite(y).all() and abs(y).max()<.98
  stats.append(dict(file=path.name,hz=fs,seed=key,seconds=round(len(y)/fs,4),peak=float(abs(y).max()),rms=float(np.mean(y*y)**.5)))
(base/'evidence').mkdir(exist_ok=True)
(base/'evidence/audio.json').write_text(json.dumps(stats,indent=2));print('Vorbis roundtrip',len(stats),'peak',max(q['peak'] for q in stats))
