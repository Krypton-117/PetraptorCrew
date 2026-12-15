"""Original sprites: hand-drawn relief layers, cloth grain, chipped edges, monochrome talent engravings.
No game file is read by this generator. Coordinates are in sprite pixels before anti-aliasing.
"""
from pathlib import Path
import math,random
from PIL import Image,ImageDraw,ImageFilter,ImageOps,ImageColor
import numpy as np
out=Path(__file__).resolve().parents[1]/'Assets';out.mkdir(exist_ok=True)
S=3; ink='#101113'; edge='#dedfdb'; steel='#878686'; panel='#495357'; rubber='#302e30'; gold='#c69448';canvas='#837451';sea='#659f92';glow='#b5ffdc'
def init(w=128,h=128):
 global im,d
 im=Image.new('RGBA',(w*S,h*S));d=ImageDraw.Draw(im)
def finish():return im.resize((im.width//S,im.height//S),Image.Resampling.LANCZOS)
def xy(a):return tuple(round(n*S) for n in a)
def pts(a):return list(map(xy,a))
def line(p,c=edge,w=1):d.line(pts(p),fill=c,width=max(1,round(S*w)),joint='curve')
def poly(p,c,b=None,w=1):
 d.polygon(pts(p),fill=c)
 if b:line(p+[p[0]],b,w)
def ellipse(a,c,b=None,w=1):d.ellipse(xy(a),fill=c,outline=b,width=max(1,round(w*S)))
def rect(a,c,r=2,b=None,w=1):d.rounded_rectangle(xy(a),radius=round(r*S),fill=c,outline=b,width=max(1,round(S*w)))
def arc(a,st,en,c,w=1):d.arc(xy(a),st,en,fill=c,width=max(1,round(w*S)))
def stud(x,y,r=2):
 ellipse((x-r,y-r,x+r,y+r),rubber,ink,.6);arc((x-r,y-r,x+r,y+r),170,320,edge,.85);line([(x-.5*r,y+.3*r),(x+.6*r,y-.3*r)],'#b0aca6',.55)
def plate(p,c=steel,w=1.5):
 poly(p,c,ink,w);line(p[:3],'#c2c1bb',1.2);line(p[3:],'#373638',.8)
def strap(x,y,x2,y2,w=9):
 line([(x,y),(x2,y2)],ink,w+3);line([(x,y),(x2,y2)],'#4c4840',w);line([(x-w*.32,y),(x2-w*.32,y2)],'#97917e',.8)
 for i in range(2,int(math.hypot(x2-x,y2-y)),4):
  f=i/max(1,math.hypot(x2-x,y2-y));xx=x+(x2-x)*f;yy=y+(y2-y)*f;line([(xx-2,yy),(xx+2,yy-.5)],'#252324',.65)
def buckle(x,y):
 rect((x-8,y-7,x+8,y+7),'#393638',2,ink,1.4);rect((x-6,y-5,x+6,y+5),None,1,'#a69c86',2);line([(x-2,y),(x+6,y)],gold,2)
def grille(x,y,n,w):
 for i in range(n):line([(x,y+3*i+1),(x+w,y+3*i+1)],'#b1ac9e',1);line([(x,y+3*i),(x+w,y+3*i)],ink,1.7)
def weather(seed,cloth=False):
 # Height from painted material boundaries. The directional edge light is shared across all fittings.
 rng=np.random.default_rng(seed);h,w=im.height,im.width;yy,xx=np.indices((h,w));x=xx/w;y=yy/h
 image=np.array(im);a=image[:,:,3];rgb=image[:,:,:3].astype(float)
 def texture(size):
  z=rng.integers(0,255,(max(2,h//size),max(2,w//size)),dtype=np.uint8)
  return (np.asarray(Image.fromarray(z).resize((w,h),Image.Resampling.BICUBIC),float)-127)/90
 relief=np.asarray(im.convert('L').filter(ImageFilter.GaussianBlur(1.8)),float)
 dy,dx=np.gradient(relief);bounds=np.asarray(im.getchannel('A').filter(ImageFilter.GaussianBlur(7)),float)/255
 broad=texture(36);fine=texture(5);wear=texture(11);scuff=texture(2)
 light=.72+.29*np.cos((x-.32)*4)+.12*np.cos((y-.3)*8)-.19*y+.12*broad+.057*wear+.06*fine+.07*scuff
 light+=.16*np.sin(13*x+2.5*y+.23*broad)+.12*np.cos(y*22+x*4)
 if cloth:light+=.055*np.sin(.97*xx+yy*.55)+.065*np.sin(1.33*yy-xx*.8)
 else:light+=.19*np.maximum(0,np.cos(28*x+6*y+fine*.15))**7
 rgb=rgb*light[:,:,None]*(.52+.48*bounds[:,:,None])+np.clip((dy+dx)*1.9,-48,85)[:,:,None]
 rgb+=np.maximum(0,(fine+scuff*.7+wear*.32-1.34)*66)[:,:,None]
 rgb+=np.maximum(0,(broad-wear-fine*.4-1.6)*24)[:,:,None]*np.array([1,.47,.18])
 image[:,:,:3]=np.clip(rgb,0,255);paint=Image.fromarray(image);scratches=Image.new('RGBA',im.size);pen=ImageDraw.Draw(scratches);rand=random.Random(seed)
 for i in range(int(w*h/1500)):
  x0=rand.randrange(w);y0=rand.randrange(h);pen.line((x0,y0,x0+rand.randint(1,14),y0-rand.randint(-4,7)),fill=(245,236,212,rand.randint(22,112)),width=rand.randrange(1,3))
 result=Image.alpha_composite(paint,scratches);result.putalpha(im.getchannel('A'))
 return result.resize((w//S,h//S),Image.Resampling.LANCZOS)
def shell(x,y,w,h,col):
 def at(a):return [(x+u*w,y+v*h)for u,v in a]
 p=at([(0,.27),(.21,.04),(.66,0),(.97,.17),(1,.55),(.76,.97),(.27,.87),(.08,.66)])
 plate(p,col);poly(at([(.23,.09),(.69,.04),(.9,.18),(.44,.19),(.06,.32)]),'#c4c2b7');poly(at([(.45,.21),(.93,.2),(.95,.55),(.74,.9),(.51,.76)]),'#616469');line(at([(.17,.61),(.31,.74),(.74,.84),(.89,.62)]),ink,1.4);line(at([(.2,.66),(.34,.79),(.73,.89)]),'#bfbcb1',.7)
 for u,v in [(.2,.32),(.79,.29),(.37,.68)]:stud(x+w*u,y+h*v,1.55)
def bag(x,y,w,h):
 rect((x,y,x+w,y+h),'#4b4635',8,ink,2);rect((x+2,y+2,x+w-3,y+h-4),canvas,7,'#29271f',1.5)
 for i in [5,11,17]:line([(x+2,y+i+7),(x+w*.21,y+i+6),(x+w*.37,y+i),(x+w*.5,y+i+1)],'#544c37',1.5)
 for k in range(2):
  l=x+4+(w/2-2)*k;r=l+w/2-6;t=y+h*.5
  rect((l,t,r,y+h-5),'#675a40',4,ink,1.7);rect((l,t-1,r,t+10),'#90815c',2,'#40352a',1);line([(l+2,t+1),(r-2,t+1)],'#c0b083',.8);stud((l+r)*.5,t+6)
 poly([(x+3,y+5),(x+9,y+1),(x+w-9,y+1),(x+w-3,y+6),(x+w-5,y+h*.32),(x+w*.46,y+h*.44),(x+4,y+h*.35)],'#958961','#292418',1.6)
 line([(x+6,y+h*.32),(x+w*.46,y+h*.41),(x+w-6,y+h*.29)],'#bdae82',.9)
 for m in [.21,.79]:
  t=x+w*m;strap(t-1,y,t+2,y+h-1,8);buckle(t,y+h*.36)
 rect((x+w*.4,y+6,x+w*.6,y+12),'#aba58c',1,ink,.7);grille(x+w*.43,y+8,1,w*.11)
def spool(x,y,r):
 for level,c in [(1,ink),(.95,'#9b9b94'),(.89,'#414041'),(.8,ink)]:
  a=r*level;ellipse((x-a,y-a,x+a,y+a),c)
 for i in range(5):
  a=r*(.74-.087*i);ellipse((x-a,y-a,x+a,y+a),None,'#bf8b45',r*.067);arc((x-a,y-a,x+a,y+a),170,290,'#edd4a1',.8)
 a=r*.34;ellipse((x-a,y-a,x+a,y+a),steel,ink,1.8);stud(x,y,a*.55)
 for angle in [10,130,250]:
  t=math.radians(angle);u,v=math.cos(t),math.sin(t);line([(x+a*u,y+a*v),(x+r*.87*u,y+r*.87*v)],ink,r*.19);line([(x+a*u,y+a*v),(x+r*.87*u,y+r*.87*v)],'#777878',r*.115);stud(x+r*.86*u,y+r*.86*v,max(1,r*.06))
def item(n):
 init()
 if n==0:
  poly([(5,57),(18,35),(53,22),(96,28),(118,49),(122,79),(89,89),(66,107),(37,101),(27,81),(10,74)],'#393837',ink,2)
  for x in (24,49,87):strap(x,40,x+8,87);buckle(x+8,82)
  for i,(x,y) in enumerate([(76,32),(43,21),(8,33)]):shell(x,y,43 if i==0 else 51,50+i*3,['#8b8b89','#a2a19d','#828a89'][i])
  shell(36,65,44,39,'#777b7b');grille(20,52,4,13);line([(92,45),(110,51)],gold,3)
 elif n==1:
  rect((39,11,88,42),None,7,ink,7);rect((39,11,88,42),None,7,'#74674f',4)
  for x in [9,95]:rect((x,42,x+24,99),'#706246',6,ink,2);rect((x,52,x+24,62),'#423d32',1,ink,1);rect((x,81,x+24,92),'#474135',1,ink,1)
  bag(19,22,90,92)
 elif n==2:
  for b,c in [((6,26,121,100),ink),((8,28,119,97),panel),((11,31,116,83),'#272524'),((18,37,109,76),(0,0,0,0))]:ellipse(b,c)
  for k in [0,4,8,13]:arc((7,15+k,121,84+k),2,178,'#827d67' if k!=4 else gold,1.8)
  for x,y in [(9,48),(47,72),(90,49)]:
   rect((x,y,x+30,y+24),steel,3,ink,2);rect((x+4,y+3,x+26,y+20),'#232627',2,ink);grille(x+7,y+7,3,15);stud(x+3,y+4);stud(x+26,y+19)
  ellipse((54,89,72,109),None,ink,5);ellipse((54,89,72,109),None,'#c7b58f',3);rect((48,75,77,82),sea,1,ink);line([(51,78),(63,78)],glow,2)
 elif n==3:
  rect((12,28,108,102),panel,8,ink,3);rect((32,17,84,115),'#85847c',6,ink,2);grille(38,21,2,36);grille(38,105,2,36)
  for x in (13,88):rect((x,33,x+17,96),'#787475',3,ink,2);stud(x+8,41);stud(x+8,88)
  line([(65,96),(106,96),(119,80),(119,60)],ink,7);line([(65,96),(106,96),(119,80),(119,60)],gold,4);rect((112,46,125,68),steel,2,ink,2);grille(114,52,4,9);spool(58,65,41)
 else:
  ellipse((39,6,74,45),None,ink,8);ellipse((39,6,74,45),None,'#b6b1a4',4);rect((30,25,94,121),rubber,9,ink,2)
  for x in [24,87]:rect((x,35,x+14,96),steel,3,ink,2);grille(x+3,56,10,8)
  rect((34,28,90,113),'#6f7d78',5,ink,2);rect((40,34,84,68),'#171d1c',3,steel,2);arc((45,39,79,75),196,343,'#b5deba',3);line([(62,60),(71,44)],'#ffac66',1.6);stud(62,60)
  for x in [43,64]:rect((x,74,x+16,96),ink,2,'#a6a49b',1);rect((x+3,77,x+13,92),gold if x==43 else sea,1);grille(x+4,81,3,8)
  grille(47,101,3,29);stud(40,106);stud(84,106)
 return weather(30+n,n==1)
gear=Image.new('RGBA',(640,128))
for i in range(5):gear.paste(item(i),(i*128,0))
gear.save(out/'Gear.png')
# Local rig space. 184x96 head pivot (82,45), 156x155 torso pivot (78,86).
wear=Image.new('RGBA',(960,192))
for i in range(5):
 init(192,192)
 if i==0:
  poly([(38,30),(51,5),(96,4),(125,11),(147,23),(149,28),(123,21),(110,23),(91,46),(68,54),(56,43)],rubber,ink,2)
  plate([(33,17),(44,2),(86,3),(104,13),(95,26),(85,47),(65,41),(49,29)],'#818482');plate([(83,2),(107,3),(130,12),(152,24),(145,27),(121,20),(106,21),(91,34)],'#9fa2a3')
  poly([(45,8),(64,8),(84,36),(62,27)],'#45484c');line([(58,7),(77,28)],gold,2);grille(72,11,3,12);stud(48,15);stud(84,30);stud(99,11);stud(118,14)
 elif i==1:
  poly([(10,66),(36,31),(91,11),(136,23),(150,76),(133,105),(94,135),(45,130),(15,106)],'#383739',ink,2)
  for j in range(6):line([(22+j*3,63),(34+j*3,104),(50+j*3,126)],'#6d6b64',2)
  for x,y,w,h in [(88,17,55,79),(51,19,61,90),(16,37,60,73),(64,86,62,48)]:shell(x,y,w,h,'#83888a')
  grille(36,62,5,16);line([(107,32),(123,37),(128,49)],gold,3);strap(55,30,66,115,6);buckle(61,81)
 elif i==2:
  for x in [43,111]:strap(x,12,x-14,123,12);buckle(x-13,109)
  for x in [13,117]:rect((x,20,x+24,86),panel,5,ink,2);grille(x+5,33,9,14)
  bag(29,3,98,90)
 elif i==3:
  for off,col,w in [(0,ink,27),(0,'#484442',22),(-7,steel,2),(6,gold,2)]:line([(42+off,8),(33+off,30),(39+off,57),(55+off,83)],col,w)
  rect((19,24,53,55),steel,4,ink,2);rect((22,27,50,50),rubber,2,ink);grille(27,31,3,18);rect((26,42,42,46),sea,1);line([(28,44),(33,44)],glow,2);buckle(49,72);stud(22,29);stud(49,50)
 elif i==4:
  strap(98,20,116,83,7);rect((90,18,140,64),panel,7,ink,2);spool(114,40,22);line([(116,57),(138,63),(144,54)],gold,3);buckle(141,53)
 wear.paste(weather(71+i,i==2),(i*192,0))
wear.save(out/'Wear.png')
# Monochrome printed icons. Fill and outline occupy separate values to preserve native tinting.
black='#070707';bright='#eeeeee';mid='#a6a6a6';dark='#555555'
def glyph(p,c=bright,w=3):poly(p,c,black,w)
def ring(x,y,r,w=4):ellipse((x-r,y-r,x+r,y+r),None,bright,w)
def cross(x,y,t=1,c=black):
 line([(x-14*t,y),(x+14*t,y)],c,9*t);line([(x,y-14*t),(x,y+14*t)],c,9*t)
def heart(x,y,k):
 def path(q):return [(x+a*k,y+b*k)for a,b in q]
 glyph(path([(-41,-7),(-40,-21),(-31,-31),(-17,-34),(0,-23),(17,-34),(32,-31),(41,-20),(42,-7),(36,6),(0,39),(-35,7)]));line(path([(-33,-9),(-29,-19),(-19,-24)]),dark,3)
def snout(x=0,y=0,s=1,mirror=1):
 def path(q):return [(x+(a if mirror==1 else 128-a)*s,y+b*s) for a,b in q]
 glyph(path([(12,101),(25,65),(22,43),(43,25),(36,14),(60,22),(76,20),(111,40),(119,56),(107,66),(72,56),(58,60),(83,81),(108,79),(96,94),(72,97),(50,78),(37,110)]),bright,3)
 poly(path([(26,46),(51,27),(41,46),(55,42),(29,73),(36,50)]),black);poly(path([(51,31),(95,45),(70,48)]),black);poly(path([(70,38),(81,42),(74,44)]),bright);poly(path([(101,48),(109,50),(105,54)]),black)
 for j in (0,1,2):poly(path([(73+j*11,56+j*3),(81+j*11,58+j*3),(77+j*11,67+j*3)]),bright)
 line(path([(57,70),(75,88),(94,86)]),black,2)
def crate(x,y,k):
 def path(q):return [(x+a*k,y+b*k)for a,b in q]
 glyph(path([(0,12),(36,0),(70,12),(70,52),(35,68),(0,52)]));line(path([(0,12),(35,26),(70,12)]),black,3);line(path([(35,25),(35,66)]),black,3);line(path([(18,7),(52,19),(52,39)]),dark,5);line(path([(8,44),(27,52)]),black,3)
def crest():
 init();snout(-4,-5,1.06);finish().save(out/'Crest.png')
crest()
def icon(i):
 init();rect((8,8,120,120),'#0a0a0a',13)
 # Thin spokes, tracking lines, sonar circles and sea currents behind the main glyph.
 cx,cy=[(58,64),(90,64),(64,75),(64,55)][i%4]
 if i%4 in (0,2):
  for j in range(22):
   a=(j+.23)*math.pi/11
   def v(r,f=0):return (cx+r*math.cos(a+f),cy+r*math.sin(a+f))
   poly([v(14),v(116,-.061),v(116,.061)],'#454545')
 elif i%4==1:
  for j in range(9):line([(5,23+j*11),(52,29+j*10),(88,36+j*9),(124,18+j*10)],'#444444',3)
 else:
  for r in range(13,90,12):ellipse((cx-r,cy-r,cx+r,cy+r),None,'#484848',3)
 if i==0:heart(64,64,1.08);cross(64,62,1.26)
 elif i==1:
  glyph([(17,85),(43,68),(62,32),(85,23),(102,30),(84,42),(68,60),(92,55),(111,62),(96,80),(56,94),(25,97)]);poly([(44,77),(76,65),(65,75)],black)
  for j in range(3):line([(14+j*6,40+j*11),(45+j*3,40+j*11)],bright,4)
 elif i==2:
  glyph([(17,38),(46,38),(64,48),(78,38),(111,38),(111,94),(80,94),(64,105),(42,94),(17,94)]);line([(64,50),(64,101)],black,4)
  for j in range(4):line([(26,49+j*10),(42,49+j*10),(54,54+j*10)],dark,3);line([(75,54+j*10),(88,49+j*10),(102,49+j*10)],dark,3)
  poly([(64,13),(70,25),(85,28),(70,32),(64,43),(59,32),(45,28),(59,25)],bright)
 elif i==3:
  glyph([(19,76),(76,19),(92,17),(108,32),(108,47),(50,108),(34,110),(18,94)]);glyph([(18,46),(18,32),(34,17),(49,18),(109,79),(109,93),(94,108),(78,108)]);cross(64,64,.92)
  for x,y in [(34,34),(92,90),(93,34),(34,92)]:ellipse((x-3,y-3,x+3,y+3),black)
 elif i==4:
  glyph([(26,108),(37,77),(22,59),(25,39),(39,23),(63,18),(87,30),(103,53),(92,56),(93,76),(74,78),(73,108)]);poly([(41,26),(65,32),(51,51),(74,45),(43,78),(49,58),(33,61)],black);line([(77,44),(85,48)],black,3)
 elif i==5:
  ellipse((25,20,54,50),bright,black,3);glyph([(20,99),(18,64),(30,49),(48,49),(58,67),(56,101)]);snout(41,27,.67,-1);line([(35,63),(55,76),(74,61)],black,12);line([(35,63),(55,76),(74,61)],bright,6)
 elif i==6:
  glyph([(17,26),(59,18),(109,29),(105,53),(96,85),(80,104),(84,55),(65,61),(55,52),(44,57),(39,104),(24,79),(20,50)]);line([(23,42),(52,34),(97,43)],black,5);line([(32,55),(35,83)],dark,3);line([(94,56),(88,83)],dark,3)
 elif i==7:
  ring(65,64,42,4);glyph([(16,63),(31,47),(62,38),(90,46),(113,64),(90,83),(61,90),(36,82)]);ellipse((45,40,83,87),black);poly([(65,44),(72,65),(63,82),(59,62)],bright);ellipse((50,51,59,60),bright)
  for a,b in [(0,1),(0,-1),(1,0),(-1,0)]:line([(64+34*a,64+34*b),(64+53*a,64+53*b)],bright,4)
 elif i==8:
  glyph([(64,14),(81,42),(99,66),(100,82),(88,101),(67,110),(45,104),(29,90),(28,69),(42,48)]);cross(65,77,1.36);arc((34,49,90,100),128,185,dark,3)
 elif i==9:
  for j in range(3):
   x=14+j*23;glyph([(x,103),(x+11,57),(x+22,36),(x+44,20),(x+27,47),(x+19,82)],bright,2)
 elif i==10:
  snout(7,23,.91);glyph([(39,40),(28,15),(53,27),(65,10),(76,28),(101,16),(88,39)])
 elif i==11:
  snout(1,20,.8)
  for k in range(3):arc((37-10*k,40-12*k,96+9*k,85+12*k),-48,48,bright,4)
 elif i==12:
  for k in range(3):
   y=16+24*k;glyph([(22,y+12),(62,y),(106,y+11),(100,y+29),(64,y+45),(26,y+30)]);line([(30,y+15),(64,y+24),(96,y+14)],dark,4)
 elif i==13:
  glyph([(32,109),(39,76),(22,58),(23,37),(34,27),(45,28),(51,19),(65,21),(77,18),(86,25),(99,27),(103,45),(94,72),(77,86),(80,106)]);
  for x in [44,60,76]:line([(x,27),(x,46)],black,3)
  line([(29,46),(55,45),(79,50),(76,60),(53,62),(45,73)],black,4);line([(41,85),(78,85)],black,5)
 elif i==14:
  glyph([(23,27),(63,15),(105,27),(101,66),(89,90),(64,110),(38,90),(25,65)]);poly([(31,33),(64,24),(96,34),(90,70),(64,99),(38,71)],black);snout(32,31,.49)
 elif i==15:
  snout(7,9,.61);snout(48,46,.61,-1);line([(18,104),(104,19)],bright,3)
 elif i==16:
  glyph([(29,87),(44,62),(65,57),(80,44),(96,51),(87,64),(68,81),(49,98),(23,102)]);heart(62,42,.67)
  for j in range(2):arc((12-6*j,56-7*j,56,89+7*j),95,255,bright,3)
 elif i==17:
  glyph([(18,99),(28,76),(28,31),(42,31),(42,44),(55,44),(55,29),(73,29),(73,44),(87,44),(87,31),(101,31),(101,76),(112,99)]);rect((51,69,77,104),black,10);rect((51,82,77,105),black,0);line([(27,57),(100,57)],black,4)
 elif i==18:
  for y in (36,76):
   for j in range(2):line([(14,y+9*j),(36,y-7+9*j),(66,y+1+9*j),(93,y-6+9*j),(113,y+9*j)],mid,3)
  snout(25,26,.73);line([(16,54),(47,54)],bright,4);line([(15,63),(39,63)],bright,3)
 elif i==19:
  ring(64,64,44,3);ring(64,64,39,2)
  for j in range(8):
   a=j*math.pi/4;line([(64+r*math.cos(a),64+r*math.sin(a)) for r in (37,51)],bright,4)
  glyph([(17,52),(36,62),(48,56),(50,44),(71,44),(76,54),(99,59),(111,68),(103,78),(76,84),(46,82),(34,75),(17,84),(23,68)])
  line([(59,48),(59,36),(70,36)],bright,4);line([(43,73),(90,73)],black,4)
  for j in range(3):ellipse((59+j*10,59,64+j*10,64),black)
 elif i==20:
  for j in range(3):
   arc((21-5*j,32-9*j,107+5*j,98+9*j),217,323,bright,3)
   arc((21-5*j,32-9*j,107+5*j,98+9*j),37,143,bright,3)
  glyph([(13,63),(37,47),(63,42),(88,47),(115,63),(89,79),(62,85),(37,80)])
  ellipse((43,42,85,85),black);poly([(65,43),(71,60),(65,83),(57,64)],bright);ellipse((48,50,56,58),bright)
 elif i==21:
  rect((18,34,103,94),bright,6,black,3);rect((102,49,113,80),bright,2,black,3);rect((26,42,96,86),black,2);glyph([(64,17),(91,17),(68,51),(89,51),(43,112),(53,72),(35,72)])
 elif i==22:
  ring(64,65,46,17);ring(64,65,27,3)
  for a,b in [(-1,-1),(1,-1),(1,1),(-1,1)]:line([(64+18*a,65+18*b),(64+34*a,65+34*b)],black,12)
  cross(64,65,1,bright)
 elif i==23:
  snout(9,33,.5);snout(55,33,.5,-1);arc((31,14,97,87),221,319,bright,4);arc((42,22,86,82),229,311,bright,4);arc((29,41,99,111),45,135,bright,4)
 mask=Image.new('L',im.size);ImageDraw.Draw(mask).rounded_rectangle(xy((8,8,120,120)),radius=13*S,fill=255);im.putalpha(mask);rect((8,8,120,120),None,13,'#d2d2d2',3);rect((12,12,116,116),None,9,black,1.8)
 a=np.asarray(im).copy();j,k=np.indices((128*S,128*S));fac=(1.04-.29*j/(128*S)+.039*np.cos(k*.064+j*.03)+.025*np.sin(k*.35))
 a[:,:,:3]=np.clip(a[:,:,:3]*fac[:,:,None],0,255);return Image.fromarray(a).resize((128,128),Image.Resampling.LANCZOS)
icons=Image.new('RGBA',(768,512))
for i in range(24):icons.paste(icon(i),(128*(i%6),128*(i//6)))
icons.save(out/'Skills.png')
# Restore the new shell harness after regenerating the underlying atlas.
import runpy
runpy.run_path(str(Path(__file__).resolve().parent/'art/atlas.py'),run_name='__main__')
