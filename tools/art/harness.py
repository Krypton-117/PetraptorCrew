"""Blender 4.5 LTS, units are sprite pixels. No external meshes or textures."""
import bpy as b, math, random
from mathutils import Vector
from pathlib import Path
out=Path(__file__).resolve().parent
rng=random.Random(124536)
b.ops.wm.read_factory_settings(use_empty=True)
s=b.context.scene;s.render.engine='CYCLES';s.cycles.samples=24;s.cycles.seed=124536;s.cycles.use_denoising=True
s.render.film_transparent=True;s.render.image_settings.file_format='PNG';s.render.image_settings.color_mode='RGBA';s.render.resolution_percentage=100;s.render.resolution_x=1536;s.render.resolution_y=768
s.view_settings.view_transform='AgX';s.view_settings.look='AgX - Medium High Contrast'
s.world=b.data.worlds.new('Pelagic');s.world.color=(.24,.32,.37)
def surface(label,low,high,metal,rough,scale):
 m=b.data.materials.new(label);m.use_nodes=True;nodes=m.node_tree.nodes;links=m.node_tree.links
 bs=nodes.get('Principled BSDF');bs.inputs['Metallic'].default_value=metal;bs.inputs['Roughness'].default_value=rough
 coords=nodes.new('ShaderNodeTexCoord');coords.location=(-850,0);noise=nodes.new('ShaderNodeTexNoise');noise.location=(-630,0)
 links.new(coords.outputs['Object'],noise.inputs['Vector']);noise.inputs['Scale'].default_value=scale;noise.inputs['Detail'].default_value=6
 ramp=nodes.new('ShaderNodeValToRGB');ramp.location=(-400,90);links.new(noise.outputs['Fac'],ramp.inputs[0]);r=ramp.color_ramp
 r.elements[0].color=(*low,1);r.elements[0].position=.30;r.elements[1].color=(*high,1);r.elements[1].position=.67
 links.new(ramp.outputs[0],bs.inputs['Base Color']);bump=nodes.new('ShaderNodeBump');bump.location=(-370,-180);bump.inputs['Strength'].default_value=.32;bump.inputs['Distance'].default_value=.17
 links.new(noise.outputs['Fac'],bump.inputs['Height']);links.new(bump.outputs[0],bs.inputs['Normal']);return m
steel=surface('Brushed titanium',(.04,.06,.07),(.68,.68,.56),.82,.32,.37)
black=surface('Oxidised undercut',(.004,.009,.01),(.072,.088,.098),.54,.49,.7)
strap=surface('Kelp aramid',(.012,.021,.019),(.21,.20,.103),.12,.82,1.8)
warning=surface('Ochre enamel',(.2,.067,.015),(.9,.46,.054),.53,.42,.41)
light=surface('Worn edges',(.25,.26,.24),(.95,.94,.86),.64,.35,1.3)
x0=0
def pt(x,y,z):return (x+x0,192-y,z)
def bevel(obj,w,m):
 obj.data.materials.append(m);mod=obj.modifiers.new('machined chamfer','BEVEL');mod.width=w;mod.segments=3
 obj.modifiers.new('face weights','WEIGHTED_NORMAL');return obj
def plate(v,z,h,m,edge=1.25):
 mesh=b.data.meshes.new(m.name);n=len(v);verts=[pt(x,y,k) for k in (z,z+h) for x,y in v];faces=[tuple(range(n)),tuple(reversed(range(n,2*n)))]+[(j,i,n+i,n+j) for i in range(n) for j in [(i+1)%n]]
 mesh.from_pydata(verts,[],faces);mesh.update();obj=b.data.objects.new('Shell / '+m.name,mesh);s.collection.objects.link(obj);return bevel(obj,edge,m)
def run(a,d,w,z,m,h=2.4):
 x,y=a;u,v=d;l=math.hypot(u-x,v-y);dx,dy=(v-y)*w/(2*l),(x-u)*w/(2*l)
 return plate([(x+dx,y+dy),(u+dx,v+dy),(u-dx,v-dy),(x-dx,y-dy)],z,h,m,min(h*.42,w*.3))
def cable(points,z,w,m):
 c=b.data.curves.new('Wound fibre','CURVE');c.dimensions='3D';c.bevel_depth=w/2;c.bevel_resolution=3;c.resolution_u=9
 spline=c.splines.new('BEZIER');spline.bezier_points.add(len(points)-1)
 for p,(x,y) in zip(spline.bezier_points,points):p.co=pt(x,y,z);p.handle_left_type=p.handle_right_type='AUTO'
 obj=b.data.objects.new(m.name,c);s.collection.objects.link(obj);c.materials.append(m)
def tape(points,z,w=12):
 cable(points,z,w+3,black);cable(points,z+2,w,strap)
 for j in (-1,1):cable([(x+j*w*.31,y) for x,y in points],z+w/2+1.6,.95,light if j==1 else black)
def pin(x,y,z,r=3.2):
 for dz,rad,m,n in [(0,r+1.2,black,24),(1,r,light,6),(2,r*.47,black,6)]:
  b.ops.mesh.primitive_cylinder_add(vertices=n,radius=rad,depth=1.8,location=pt(x,y,z+dz));bevel(b.context.object,.36,m)
def clasp(x,y,z):
 for w,h,m,k in [(23,18,black,0),(21,16,steel,2),(14,10,black,4),(10,6,warning,5)]:
  run((x-w*.5,y),(x+w*.5,y),h,z+k,m)
 run((x-3,y),(x+3,y),1.5,z+7,black,1)
# Brow: forked yoke over the forehead with a forward striking shoe; open eye and jaw.
tape([(46,8),(53,22),(73,42),(84,50)],0,9)
tape([(83,8),(75,22),(71,37)],1,8)
plate([(29,16),(44,3),(109,4),(152,22),(150,31),(114,26),(85,32),(70,28),(48,14)],7,5,black)
plate([(32,14),(44,3),(110,3),(153,22),(151,28),(109,18),(92,21),(78,17),(49,11)],11,5,steel)
plate([(101,4),(133,12),(161,23),(160,30),(145,31),(131,23),(111,20)],15,7,steel)
run((116,9),(155,23),2,22,light);run((135,16),(129,23),5,22,warning)
run((87,8),(92,20),6,17,warning);clasp(66,16,17)
for a,d in [(46,8),(104,12),(148,24)]:pin(a,d,22,2.4)
# Torso: tension bands and a hinged dorsal arch leave the native plates visible.
x0=192
for points in [[(30,43),(31,72),(47,100),(69,120),(91,125)],[(112,24),(121,55),(113,83),(102,113),(91,125)],[(70,24),(61,60),(66,96),(77,121)]]:tape(points,0)
for points in [[(35,53),(65,62),(97,57),(120,47)],[(48,97),(68,94),(90,98),(110,94)]]:cable(points,8,10,black);cable(points,10,6,strap);cable(points,13,1,warning)
for poly in [[(17,47),(29,29),(59,16),(71,23),(69,35),(41,42),(29,56)],[(65,17),(94,11),(121,17),(131,37),(117,42),(103,30),(74,32)],[(45,100),(70,111),(99,110),(113,100),(108,122),(86,134),(60,127)]]:
 plate(poly,6,6,black);plate([(x,y-2) for x,y in poly],11,5,steel,2)
for a,d in [(29,41),(57,25),(77,21),(111,23),(125,33),(64,117),(99,116)]:pin(a,d,17)
for a,d in [(62,61),(116,58),(67,95),(88,121)]:clasp(a,d,16)
for i in range(4):run((83+i*5,15),(87+i*5,25),2.4,16,black)
run((35,30),(46,25),4,16,warning)
b.ops.object.camera_add(location=(192,96,520));s.camera=b.context.object;s.camera.data.type='ORTHO';s.camera.data.ortho_scale=384;s.camera.data.clip_end=1100
for x,y,z,power,diam,col in [(130,320,370,2400000,260,(.89,.94,1)),(480,80,140,1400000,180,(1,.78,.56)),(-60,65,200,1000000,120,(.57,.80,1))]:
 b.ops.object.light_add(type='AREA',location=(x,y,z));o=b.context.object;o.data.energy=power;o.data.size=diam;o.data.color=col;o.rotation_euler=(Vector((192,110,0))-o.location).to_track_quat('-Z','Y').to_euler()
s.render.filepath='//harness.png';b.context.preferences.filepaths.save_version=0;b.ops.wm.save_as_mainfile(filepath=str(out/'harness.blend'),compress=True);b.ops.render.render(write_still=True)
