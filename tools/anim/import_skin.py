"""Import the Meshy auto-rig of the Leapling (same 854 vertices, same order as Leapling.obj after meshio's seam split)
into a small file the code rig reads: joint positions in our model space and per-vertex weights per bone group.

    python tools/anim/import_skin.py <Leapling_rigged.glb>   -> assets/source/leapling/Leapling_skin.npz

Our space = GLB with X mirrored (Unity axes, see meshio) and scaled to HEIGHT. GLB +X bones are our -X side.
"""
import json
import os
import struct
import sys

import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import leapling  # noqa: E402

GROUPS = {
    'body': ['Bone_000', 'Bone_001', 'Bone_011', 'Bone_010'],
    'head': ['Bone_005', 'Bone_004', 'Bone_003', 'Bone_002'],
    # side -1 (our -X) = GLB +X
    'thigh-1': ['Bone_029'], 'shin-1': ['Bone_028'], 'foot-1': ['Bone_027', 'Bone_026', 'Bone_025'],
    'thigh+1': ['Bone_024'], 'shin+1': ['Bone_023'], 'foot+1': ['Bone_022', 'Bone_021', 'Bone_020'],
    'upper-1': ['Bone_009'], 'fore-1': ['Bone_008'], 'hand-1': ['Bone_007', 'Bone_006', 'Bone_017', 'Bone_016', 'Bone_019', 'Bone_018'],
    'upper+1': ['Bone_015'], 'fore+1': ['Bone_014'], 'hand+1': ['Bone_013', 'Bone_012', 'Bone_031', 'Bone_030', 'Bone_033', 'Bone_032'],
}
# joints the rig pivots on: hip/knee/ankle/toe, shoulder/elbow/wrist/finger tip
JOINTS = {
    'hip-1': 'Bone_029', 'knee-1': 'Bone_028', 'ankle-1': 'Bone_027', 'ball-1': 'Bone_026', 'toe-1': 'Bone_025',
    'hip+1': 'Bone_024', 'knee+1': 'Bone_023', 'ankle+1': 'Bone_022', 'ball+1': 'Bone_021', 'toe+1': 'Bone_020',
    'shoulder-1': 'Bone_009', 'elbow-1': 'Bone_008', 'wrist-1': 'Bone_007', 'finger-1': 'Bone_016',
    'shoulder+1': 'Bone_015', 'elbow+1': 'Bone_014', 'wrist+1': 'Bone_013', 'finger+1': 'Bone_030',
    'neck': 'Bone_005',
}


def main(path):
    b = open(path, 'rb').read()
    n = struct.unpack_from('<I', b, 12)[0]
    j = json.loads(b[20:20 + n])
    bin0 = 20 + n + 8

    def acc(i):
        a = j['accessors'][i]
        bv = j['bufferViews'][a['bufferView']]
        comp = {5126: '<f4', 5123: '<u2', 5121: 'u1', 5125: '<u4'}[a['componentType']]
        k = {'SCALAR': 1, 'VEC2': 2, 'VEC3': 3, 'VEC4': 4, 'MAT4': 16}[a['type']]
        assert not bv.get('byteStride')
        return np.frombuffer(b, comp, a['count'] * k, bin0 + bv.get('byteOffset', 0) + a.get('byteOffset', 0)).reshape(a['count'], k)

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

    attr = j['meshes'][0]['primitives'][0]['attributes']
    mesh_node = next(i for i, nd in enumerate(nodes) if 'mesh' in nd)
    P = acc(attr['POSITION']).astype(np.float64)
    P = (world(mesh_node) @ np.c_[P, np.ones(len(P))].T).T[:, :3]
    J = acc(attr['JOINTS_0']).astype(int)
    W = acc(attr['WEIGHTS_0']).astype(np.float64)
    if W.max() > 1.5:
        W /= 255.0
    s = leapling.HEIGHT / (P[:, 1].max() - P[:, 1].min())
    to_ours = np.array([-s, s, s])
    joints = j['skins'][0]['joints']
    name_of = {k: nodes[ji]['name'] for k, ji in enumerate(joints)}
    pos_of = {nodes[ji]['name']: world(ji)[:3, 3] * to_ours for ji in joints}
    groups = list(GROUPS)
    G = np.zeros((len(P), len(groups)))
    for gi, g in enumerate(groups):
        for k, nm in name_of.items():
            if nm in GROUPS[g]:
                G[:, gi] += (W * (J == k)).sum(1)
    assert np.allclose(G.sum(1), 1, atol=0.02), 'some bones are not in a group'
    G /= G.sum(1, keepdims=True)
    out = os.path.join(HERE, '..', '..', 'assets', 'source', 'leapling', 'Leapling_skin.npz')
    np.savez_compressed(out, groups=np.array(groups), weights=G.astype(np.float32), positions=(P * to_ours).astype(np.float32),
                        joint_names=np.array(list(JOINTS)), joint_pos=np.array([pos_of[JOINTS[k]] for k in JOINTS], np.float32))
    print('wrote', os.path.normpath(out), G.shape)


if __name__ == '__main__':
    main(sys.argv[1])
