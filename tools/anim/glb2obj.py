"""Convert a Meshy GLB (one textured mesh) into the OBJ + MTL + PNG layout the creature scripts read.

    python tools/anim/glb2obj.py <model.glb> <out_dir> <Name>
"""
import json
import os
import struct
import sys

import numpy as np


def main(path, out, name):
    b = open(path, 'rb').read()
    n = struct.unpack_from('<I', b, 12)[0]
    j = json.loads(b[20:20 + n])
    bin0 = 20 + n + 8

    def view(i):
        bv = j['bufferViews'][i]
        return b[bin0 + bv.get('byteOffset', 0): bin0 + bv.get('byteOffset', 0) + bv['byteLength']]

    def acc(i):
        a = j['accessors'][i]
        bv = j['bufferViews'][a['bufferView']]
        comp = {5126: '<f4', 5123: '<u2', 5121: 'u1', 5125: '<u4'}[a['componentType']]
        k = {'SCALAR': 1, 'VEC2': 2, 'VEC3': 3, 'VEC4': 4, 'MAT4': 16}[a['type']]
        assert not bv.get('byteStride') or bv['byteStride'] == np.dtype(comp).itemsize * k
        return np.frombuffer(b, comp, a['count'] * k, bin0 + bv.get('byteOffset', 0) + a.get('byteOffset', 0)).reshape(a['count'], k)

    print('meshes', len(j['meshes']), 'primitives', [len(m['primitives']) for m in j['meshes']], 'skins', len(j.get('skins', [])),
          'animations', len(j.get('animations', [])), 'images', len(j.get('images', [])))
    nodes = j['nodes']
    par = {c: i for i, nd in enumerate(nodes) for c in nd.get('children', [])}

    def local(nd):
        if 'matrix' in nd:
            return np.array(nd['matrix']).reshape(4, 4).T
        x, y, z, w = nd.get('rotation', [0, 0, 0, 1])
        R = np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
                      [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
                      [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])
        M = np.eye(4)
        M[:3, :3] = R * np.array(nd.get('scale', [1, 1, 1]))
        M[:3, 3] = nd.get('translation', [0, 0, 0])
        return M

    def world(i):
        M = local(nodes[i])
        while i in par:
            i = par[i]
            M = local(nodes[i]) @ M
        return M

    mesh_node = next(i for i, nd in enumerate(nodes) if 'mesh' in nd)
    prim = j['meshes'][nodes[mesh_node]['mesh']]['primitives'][0]
    P = acc(prim['attributes']['POSITION']).astype(np.float64)
    P = (world(mesh_node) @ np.c_[P, np.ones(len(P))].T).T[:, :3]
    UV = acc(prim['attributes']['TEXCOORD_0']).astype(np.float64)
    I = acc(prim['indices']).reshape(-1, 3)
    print(f'{len(P)} vertices, {len(I)} triangles, bounds {P.min(0).round(3)} .. {P.max(0).round(3)}')
    os.makedirs(out, exist_ok=True)
    mat = j['materials'][prim.get('material', 0)]
    tex = mat.get('pbrMetallicRoughness', {}).get('baseColorTexture', {}).get('index')
    img = j['images'][j['textures'][tex]['source']]
    data = view(img['bufferView'])
    ext = '.png' if img.get('mimeType', 'image/png') == 'image/png' else '.jpg'
    from PIL import Image
    import io
    Image.open(io.BytesIO(data)).convert('RGB').save(os.path.join(out, name + '.png'))
    with open(os.path.join(out, name + '.mtl'), 'w') as f:
        f.write(f'newmtl {name}\nmap_Kd {name}.png\n')
    # glTF splits a point at every UV seam; weld those copies (same position) into one OBJ "v" so the animation
    # scripts see the real surface (bending a seam then opens no gap)
    key = np.round(P, 5)
    uniq, vi = np.unique(key, axis=0, return_inverse=True)
    vi = vi.reshape(-1)
    Pw = np.zeros((len(uniq), 3))
    Pw[vi] = P
    print(f'welded {len(P)} glTF vertices into {len(uniq)} points')
    with open(os.path.join(out, name + '.obj'), 'w') as f:
        f.write(f'mtllib {name}.mtl\nusemtl {name}\n')
        for p in Pw:
            f.write(f'v {p[0]:.6f} {p[1]:.6f} {p[2]:.6f}\n')
        for t in UV:
            f.write(f'vt {t[0]:.6f} {1 - t[1]:.6f}\n')  # glTF UV origin is top-left
        for a, c, d in I:
            f.write(f'f {vi[a] + 1}/{a + 1} {vi[c] + 1}/{c + 1} {vi[d] + 1}/{d + 1}\n')


if __name__ == '__main__':
    main(*sys.argv[1:4])
