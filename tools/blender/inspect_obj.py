"""blender -b -P tools/blender/inspect_obj.py -- <obj> <out_prefix>
Imports a Meshy OBJ, prints bounds and Unity-style vertex count, renders front/side/top/3-4 previews (Workbench, texture)."""
import math
import sys

import bpy
from mathutils import Vector

argv = sys.argv[sys.argv.index('--') + 1:]
obj_path, out = argv[0], argv[1]

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.wm.obj_import(filepath=obj_path)
ob = [o for o in bpy.context.scene.objects if o.type == 'MESH'][0]
me = ob.data
ws = [ob.matrix_world @ v.co for v in me.vertices]
mn = Vector((min(v.x for v in ws), min(v.y for v in ws), min(v.z for v in ws)))
mx = Vector((max(v.x for v in ws), max(v.y for v in ws), max(v.z for v in ws)))
print('OBJ', ob.name, 'verts', len(me.vertices), 'tris', len(me.polygons), 'min', tuple(mn), 'max', tuple(mx))
uv = me.uv_layers.active.data
pairs = set()
for li, l in enumerate(me.loops):
    pairs.add((l.vertex_index, round(uv[li].uv.x, 6), round(uv[li].uv.y, 6)))
print('UNITY_VERTS (pos+uv unique)', len(pairs))

scene = bpy.context.scene
scene.render.engine = 'BLENDER_WORKBENCH'
scene.display.shading.light = 'STUDIO'
scene.display.shading.color_type = 'TEXTURE'
scene.render.resolution_x = scene.render.resolution_y = 512
scene.render.film_transparent = False
scene.world = bpy.data.worlds.new('w')
scene.display.shading.background_type = 'VIEWPORT'
center = (mn + mx) / 2
size = max(mx - mn)
cam_data = bpy.data.cameras.new('cam')
cam_data.type = 'ORTHO'
cam_data.ortho_scale = size * 1.3
cam = bpy.data.objects.new('cam', cam_data)
scene.collection.objects.link(cam)
scene.camera = cam
views = {'front': (0, -1, 0), 'side': (1, 0, 0), 'top': (0, 0, 1), 'q34': (0.7, -0.7, 0.6), 'back': (0, 1, 0)}
for name, d in views.items():
    dv = Vector(d).normalized()
    cam.location = center + dv * size * 3
    cam.rotation_euler = (-dv).to_track_quat('-Z', 'Y' if name != 'top' else 'Y').to_euler()
    if name == 'top':
        cam.rotation_euler = (0, 0, 0)
    scene.render.filepath = f'{out}_{name}.png'
    bpy.ops.render.render(write_still=True)
