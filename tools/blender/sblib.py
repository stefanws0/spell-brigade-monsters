"""Shared Blender helpers for the Spell Brigade Monsters pipeline (import, normalise, render)."""
import math
import os

import bpy
from mathutils import Vector


def reset():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def import_obj(path, name):
    bpy.ops.wm.obj_import(filepath=os.path.abspath(path))
    ob = [o for o in bpy.context.selected_objects if o.type == 'MESH'][0]
    ob.name = name
    ob.data.name = name
    # the OBJ importer puts its Y-up -> Z-up turn on the object; bake it into the mesh
    bpy.context.view_layer.objects.active = ob
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
    for p in ob.data.polygons:
        p.use_smooth = True
    mat = ob.data.materials[0]
    for n in mat.node_tree.nodes:
        if n.type == 'TEX_IMAGE':
            mat.node_tree.nodes.active = n
            n.interpolation = 'Linear'
    bsdf = next(n for n in mat.node_tree.nodes if n.type == 'BSDF_PRINCIPLED')
    bsdf.inputs['Roughness'].default_value = 0.9
    if 'Specular IOR Level' in bsdf.inputs:
        bsdf.inputs['Specular IOR Level'].default_value = 0.2
    return ob


def bounds(ob, world=True):
    m = ob.matrix_world if world else None
    vs = [(m @ v.co) if m else v.co.copy() for v in ob.data.vertices]
    mn = Vector((min(v.x for v in vs), min(v.y for v in vs), min(v.z for v in vs)))
    mx = Vector((max(v.x for v in vs), max(v.y for v in vs), max(v.z for v in vs)))
    return mn, mx


def normalise(ob, height):
    """Scale so the mesh is `height` tall, centre it on X/Y, put its lowest point on z=0. Applied to the mesh data."""
    mn, mx = bounds(ob, world=False)
    s = height / (mx.z - mn.z)
    cx, cy = (mn.x + mx.x) / 2, (mn.y + mx.y) / 2
    for v in ob.data.vertices:
        v.co = Vector(((v.co.x - cx) * s, (v.co.y - cy) * s, (v.co.z - mn.z) * s))
    ob.data.update()
    return s


def setup_render(res=512, engine='BLENDER_EEVEE', transparent=True):
    sc = bpy.context.scene
    try:
        sc.render.engine = engine
    except TypeError:
        sc.render.engine = 'BLENDER_EEVEE_NEXT'
    sc.render.resolution_x = sc.render.resolution_y = res
    sc.render.film_transparent = transparent
    sc.view_settings.view_transform = 'Standard'
    if sc.world is None:
        sc.world = bpy.data.worlds.new('World')
    sc.world.use_nodes = True
    bg = sc.world.node_tree.nodes.get('Background')
    bg.inputs[0].default_value = (0.55, 0.58, 0.62, 1)
    bg.inputs[1].default_value = 0.9
    if 'Key' not in bpy.data.objects:
        sun = bpy.data.lights.new('Key', 'SUN')
        sun.energy = 3.2
        sun.angle = math.radians(20)
        so = bpy.data.objects.new('Key', sun)
        so.rotation_euler = (math.radians(50), 0, math.radians(30))
        sc.collection.objects.link(so)
    if 'cam' not in bpy.data.objects:
        cd = bpy.data.cameras.new('cam')
        cd.type = 'ORTHO'
        cam = bpy.data.objects.new('cam', cd)
        sc.collection.objects.link(cam)
        sc.camera = cam
    return sc


def aim_camera(center, direction, ortho, dist=10.0):
    cam = bpy.data.objects['cam']
    d = Vector(direction).normalized()
    cam.data.ortho_scale = ortho
    cam.location = Vector(center) + d * dist
    up = 'Y' if abs(d.z) < 0.99 else 'Y'
    q = (-d).to_track_quat('-Z', up)
    if abs(d.z) > 0.99:
        # straight down: screen up = -Y? keep creature's front (-Y) at the bottom of the frame
        from mathutils import Euler
        q = Euler((0, 0, 0)).to_quaternion()
    cam.rotation_euler = q.to_euler()
    cam.data.clip_end = dist * 3


# Views used by every review sheet. The creature faces Blender -Y (= Unity +Z).
VIEWS = {
    'side': (1, 0, 0),           # from the creature's left, head on the left of the frame
    'q34': (0.75, -0.75, 0.55),  # front three-quarter
    'game': (0, -0.55, 1.0),     # the game camera: high, looking down at about 60 degrees, from the south
    'top': (0, 0, 1),
    'front': (0, -1, 0),
}
