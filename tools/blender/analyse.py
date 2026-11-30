"""blender -b -P tools/blender/analyse.py -- <obj> <name> <height> <outdir>
Normalised textured renders (side/front/top) + a JSON with the ortho mapping, for picking rig landmarks."""
import json
import os
import sys

import bpy

sys.path.insert(0, os.path.dirname(__file__))
import sblib  # noqa: E402

argv = sys.argv[sys.argv.index('--') + 1:]
obj, name, height, out = argv[0], argv[1], float(argv[2]), argv[3]
sblib.reset()
ob = sblib.import_obj(obj, name)
sblib.normalise(ob, height)
mn, mx = sblib.bounds(ob)
center = (mn + mx) / 2
ortho = max(mx - mn) * 1.15
sc = sblib.setup_render(1024)
meta = {'center': list(center), 'ortho': ortho, 'min': list(mn), 'max': list(mx), 'res': 1024}
for v in ('side', 'front', 'top'):
    sblib.aim_camera(center, sblib.VIEWS[v], ortho)
    sc.render.filepath = os.path.join(out, f'{name}_{v}.png')
    bpy.ops.render.render(write_still=True)
json.dump(meta, open(os.path.join(out, f'{name}_meta.json'), 'w'))
print('META', meta)
