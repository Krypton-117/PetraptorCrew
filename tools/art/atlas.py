from pathlib import Path
from PIL import Image,ImageFilter,ImageEnhance
out=Path(__file__).resolve().parent; assets=out.parents[1]/'Assets'
r=Image.open(out/'harness.png').convert('RGBA').resize((384,192),Image.Resampling.LANCZOS)
r=ImageEnhance.Contrast(r).enhance(1.16);r=ImageEnhance.Sharpness(r).enhance(1.5)
r=ImageEnhance.Brightness(r).enhance(.75);a=r.getchannel('A');shadow=Image.new('RGBA',r.size,(11,15,17,0));shadow.putalpha(a.filter(ImageFilter.MaxFilter(3)).point(lambda v:int(v*.73)));r=Image.alpha_composite(shadow,r)
wear=Image.open(assets/'Wear.png').convert('RGBA');wear.paste(r,(0,0));wear.save(assets/'Wear.png')
icon=Image.new('RGBA',(128,128));
for j,dim,xy in [(1,101,(7,19)),(0,94,(27,5))]:
 p=r.crop((192*j,0,192*(j+1),192));p=p.crop(p.getbbox());p.thumbnail((dim,dim),Image.Resampling.LANCZOS);icon.alpha_composite(p,xy)
gear=Image.open(assets/'Gear.png').convert('RGBA');gear.paste(icon,(0,0));gear.save(assets/'Gear.png')

