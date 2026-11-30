"""Render a baked .sbm back from its VAT texels (the same decode the game shader does) for review.

blender -b -P tools/blender/vat_review.py -- <out_dir> <res> "<name>=<sbm>|<albedo>" ...
  per creature: <out_dir>/<name>/<view>_<frame>.png for views side, q34, game
special name "lineup": every given model, frame 0, side by side at the same scale -> <out_dir>/lineup_<view>.png
"""
import math
import os
import struct
import sys

import bpy
import numpy as np
from mathutils import Vector

argv = sys.argv[sys.argv.index('--') + 1:]
out_dir, res = argv[0], int(argv[1])
specs = []
lineup = False
for a in argv[2:]:
    if a == 'lineup':
        lineup = True
        continue
    name, rest = a.split('=', 1)
    sbm, albedo = rest.split('|')
    specs.append((name, sbm, albedo))


def read_sbm(path):
    b = open(path, 'rb').read()
    assert b[:4] == b'SBM1'
    ver, V, I, F, fr = struct.unpack_from('<iiiif', b, 4)
    o = 24
    c = np.frombuffer(b, '<f4', 3, o); o += 12
    s = np.frombuffer(b, '<f4', 3, o); o += 12
    o += 12 * V  # positions (frame 0) are ignored on purpose: the review shows what the VAT holds
    o += 12 * V  # normals
    uv = np.frombuffer(b, '<f4', 2 * V, o).reshape(V, 2); o += 8 * V
    idx = np.frombuffer(b, '<i4', I, o).reshape(-1, 3); o += 4 * I
    tex = np.frombuffer(b, np.uint8, 3 * V * F, o).reshape(F, V, 3)
    frames = c + (tex.astype(np.float32) / 255.0 * 2.0 - 1.0) * s  # the shader's decode
    return frames, uv, idx, fr


def to_blender(p):
    """Unity (x right, y up, z front) -> Blender (z up, front = -Y)."""
    return np.stack([-p[..., 0], -p[..., 2], p[..., 1]], -1)


def make_object(name, frames, uv, idx, albedo):
    V = frames.shape[1]
    me = bpy.data.meshes.new(name)
    verts = to_blender(frames[0]).tolist()
    faces = idx[:, ::-1].tolist()  # Unity winding -> Blender
    me.from_pydata(verts, [], faces)
    uvl = me.uv_layers.new(name='UV')
    loops_v = np.zeros(len(me.loops), np.int32)
    me.loops.foreach_get('vertex_index', loops_v)
    uvl.data.foreach_set('uv', uv[loops_v].astype(np.float32).ravel())
    for p in me.polygons:
        p.use_smooth = True
    mat = bpy.data.materials.new(name + '_mat')
    mat.use_nodes = True
    nt = mat.node_tree
    bsdf = nt.nodes['Principled BSDF']
    tex = nt.nodes.new('ShaderNodeTexImage')
    tex.image = bpy.data.images.load(os.path.abspath(albedo))
    nt.links.new(tex.outputs['Color'], bsdf.inputs['Base Color'])
    bsdf.inputs['Roughness'].default_value = 0.85
    if 'Specular IOR Level' in bsdf.inputs:
        bsdf.inputs['Specular IOR Level'].default_value = 0.15
    me.materials.append(mat)
    ob = bpy.data.objects.new(name, me)
    bpy.context.scene.collection.objects.link(ob)
    return ob


def set_frame(ob, frame_pos):
    ob.data.vertices.foreach_set('co', to_blender(frame_pos).astype(np.float32).ravel())
    ob.data.update()


bpy.ops.wm.read_factory_settings(use_empty=True)
sc = bpy.context.scene
try:
    sc.render.engine = 'BLENDER_EEVEE'
except TypeError:
    sc.render.engine = 'BLENDER_EEVEE_NEXT'
sc.render.resolution_x = sc.render.resolution_y = res
sc.render.film_transparent = True
sc.view_settings.view_transform = 'Standard'
sc.world = bpy.data.worlds.new('W')
sc.world.use_nodes = True
sc.world.node_tree.nodes['Background'].inputs[0].default_value = (0.6, 0.62, 0.66, 1)
sc.world.node_tree.nodes['Background'].inputs[1].default_value = 0.85
sun = bpy.data.objects.new('sun', bpy.data.lights.new('sun', 'SUN'))
sun.data.energy = 3.0
sun.rotation_euler = (math.radians(45), 0, math.radians(35))
sc.collection.objects.link(sun)
cam = bpy.data.objects.new('cam', bpy.data.cameras.new('cam'))
sc.collection.objects.link(cam)
sc.camera = cam
# ground shadow catcher-ish: a flat dark disc helps read contact and height
bpy.ops.mesh.primitive_plane_add(size=40)
ground = bpy.context.active_object
gm = bpy.data.materials.new('ground')
gm.use_nodes = True
gm.node_tree.nodes['Principled BSDF'].inputs['Base Color'].default_value = (0.24, 0.32, 0.22, 1)
ground.data.materials.append(gm)

VIEWS = {
    'side': (Vector((1, 0, 0)), 'ORTHO'),
    'q34': (Vector((0.8, -0.8, 0.55)), 'ORTHO'),
    # game camera: high and in front, about 55 degrees down, perspective like the game
    'game': (Vector((0.35, -0.6, 1.0)), 'PERSP'),
}


def aim(center, d, kind, size):
    d = d.normalized()
    cam.data.type = kind
    if kind == 'ORTHO':
        cam.data.ortho_scale = size
        dist = 30
    else:
        cam.data.lens = 50
        dist = size * 1.9
    cam.location = Vector(center) + d * dist
    cam.rotation_euler = (-d).to_track_quat('-Z', 'Y').to_euler()
    cam.data.clip_end = 200


loaded = []
for name, sbm, albedo in specs:
    frames, uv, idx, fr = read_sbm(sbm)
    ob = make_object(name, frames, uv, idx, albedo)
    loaded.append((name, ob, frames, fr))

if lineup:
    gap = 0.4
    x = 0.0
    tops = []
    for name, ob, frames, fr in loaded:
        b = to_blender(frames.reshape(-1, 3))
        w = b[:, 0].max() - b[:, 0].min()
        set_frame(ob, frames[0])
        ob.location.x = x - b[:, 0].min()
        x += w + gap
        tops.append(b[:, 2].max())
    total = x - gap
    center = (total / 2, 0, max(tops) / 2)
    for view in ('side_lineup', 'game_lineup'):
        if view == 'side_lineup':
            # look along -Y so everything stands in a row, heads to the camera's right? (front view of the row)
            aim(center, Vector((0, -1, 0.12)), 'ORTHO', total * 1.08)
        else:
            aim(center, Vector((0.0, -0.6, 1.0)), 'ORTHO', total * 1.08)
        sc.render.resolution_x = res * 2
        sc.render.resolution_y = res
        sc.render.filepath = os.path.join(out_dir, f'{view}.png')
        bpy.ops.render.render(write_still=True)
    sys.exit(0)

for name, ob, frames, fr in loaded:
    b = to_blender(frames.reshape(-1, 3))
    mn, mx = b.min(0), b.max(0)
    center = (mn + mx) / 2
    size = float(max(mx - mn)) * 1.15
    d = os.path.join(out_dir, name)
    os.makedirs(d, exist_ok=True)
    for view, (vec, kind) in VIEWS.items():
        aim(center, vec, kind, size)
        for f in range(len(frames)):
            set_frame(ob, frames[f])
            sc.render.filepath = os.path.join(d, f'{view}_{f:03d}.png')
            bpy.ops.render.render(write_still=True)
    open(os.path.join(d, 'framerate.txt'), 'w').write(str(fr))
    ob.hide_render = True
