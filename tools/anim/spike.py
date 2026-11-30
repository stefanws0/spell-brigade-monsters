"""Stefan's Meshy urchin spike (assets/source/urchin_spike) -> assets/UrchinSpike.obj + .png for the Urchin's
cluster spike and its shards. Writes it in Unity space: X mirrored (and winding flipped) the way Unity imports OBJ,
centred on its middle, tip on +Z (the flight direction), 1 m from base to tip, triangles only, one vertex per
(position, uv) pair. The runtime loader (MonsterAssets.Obj) reads it as is."""
import sys, os
import numpy as np
from PIL import Image

src = os.path.join(os.path.dirname(__file__), '..', '..', 'assets', 'source', 'urchin_spike', 'UrchinSpike_meshy')
out = os.path.join(os.path.dirname(__file__), '..', '..', 'assets', 'UrchinSpike')
V, VT, F = [], [], []
for l in open(src + '.obj'):
    p = l.split()
    if not p: continue
    if p[0] == 'v': V.append([float(x) for x in p[1:4]])
    elif p[0] == 'vt': VT.append([float(x) for x in p[1:3]])
    elif p[0] == 'f':
        q = [tuple(int(x) for x in s.split('/')[:2]) for s in p[1:]]
        for i in range(1, len(q) - 1): F.append((q[0], q[i], q[i + 1]))
V = np.array(V); VT = np.array(VT)
V[:, 0] *= -1  # Unity's handedness
# tip = the point farthest from the centroid along the main axis; base = the opposite end's centroid
c = V.mean(0); w, e = np.linalg.eigh((V - c).T @ (V - c)); ax = e[:, 2]
t = (V - c) @ ax
if t.max() < -t.min(): ax = -ax; t = -t
tip = V[np.argmax(t)]; base = V[t < np.percentile(t, 20)].mean(0)
d = tip - base; L = np.linalg.norm(d); d /= L
# rotate d onto +Z
z = np.array([0, 0, 1.0]); v = np.cross(d, z); s = np.linalg.norm(v); cth = d @ z
if s < 1e-8: R = np.eye(3) if cth > 0 else np.diag([1, -1, -1])
else:
    k = v / s; K = np.array([[0, -k[2], k[1]], [k[2], 0, -k[0]], [-k[1], k[0], 0]])
    R = np.eye(3) + K * s + K @ K * (1 - cth)
P = (V - (base + tip) / 2) @ R.T / L
# unique (v, vt) pairs
keys = {}; verts = []; uvs = []; tris = []
for f in F:
    idx = []
    for vi, ti in f:
        k = (vi, ti)
        if k not in keys:
            keys[k] = len(verts); verts.append(P[vi - 1]); uvs.append(VT[ti - 1])
        idx.append(keys[k])
    tris.append((idx[0], idx[2], idx[1]))  # winding flipped with the mirror
with open(out + '.obj', 'w') as fo:
    fo.write('# UrchinSpike, Unity space, tip +Z, 1 m long (tools/anim/spike.py)\n')
    for p in verts: fo.write('v %.5f %.5f %.5f\n' % tuple(p))
    for u in uvs: fo.write('vt %.5f %.5f\n' % tuple(u))
    for a, b, c2 in tris: fo.write('f %d %d %d\n' % (a + 1, b + 1, c2 + 1))
Image.open(src + '.png').convert('RGB').resize((256, 256), Image.LANCZOS).save(out + '.png')
P2 = np.array(verts)
print(f'UrchinSpike: {len(verts)} vertices, {len(tris)} triangles, extent {np.ptp(P2, 0).round(3)}')
