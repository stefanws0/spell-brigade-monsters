"""Mesh loading for the VAT pipeline.

The mod builds each mesh at runtime from our own file, so the vertex order written here IS the order the game uses:
VAT column i belongs to vertex i. A vertex is one (position, uv) pair of the OBJ (Unity splits at UV seams the same way).

Axes: everything after load_obj() is in Unity space: Y up, +Z = the creature's front, X = its right.
OBJ files are right-handed (Meshy: Y up, front +Z); Unity flips X on import, which also flips triangle winding.
"""
import numpy as np


def load_obj(path):
    vs, vts, faces = [], [], []
    for line in open(path, encoding='utf-8'):
        if line.startswith('v '):
            vs.append([float(x) for x in line.split()[1:4]])
        elif line.startswith('vt '):
            vts.append([float(x) for x in line.split()[1:3]])
        elif line.startswith('f '):
            corners = []
            for c in line.split()[1:]:
                parts = c.split('/')
                corners.append((int(parts[0]) - 1, int(parts[1]) - 1))
            for k in range(1, len(corners) - 1):  # fan (Meshy exports triangles anyway)
                faces.append((corners[0], corners[k], corners[k + 1]))
    vs = np.array(vs, np.float64)
    vts = np.array(vts, np.float64)
    key_to_index = {}
    pos_index, uv_index, tris = [], [], []
    for f in faces:
        tri = []
        for (vi, ti) in f:
            key = (vi, ti)
            if key not in key_to_index:
                key_to_index[key] = len(pos_index)
                pos_index.append(vi)
                uv_index.append(ti)
            tri.append(key_to_index[key])
        tris.append(tri)
    pos = vs[pos_index].copy()
    pos[:, 0] *= -1  # right-handed -> Unity
    uv = vts[uv_index].copy()
    tris = np.array(tris, np.int32)[:, ::-1].copy()  # winding flips with the X mirror
    src = np.array(pos_index, np.int32)  # original OBJ vertex of each split vertex (welded identity)
    return Mesh(pos, uv, tris, src)


class Mesh:
    def __init__(self, pos, uv, tris, src):
        self.pos = pos
        self.uv = uv
        self.tris = tris
        self.src = src  # vertices with the same src are the same point (UV seam copies)

    @property
    def n(self):
        return len(self.pos)

    def normals(self, pos=None):
        """Smooth, area-weighted normals shared across UV seams (the game's mobs are smooth-shaded)."""
        p = self.pos if pos is None else pos
        a, b, c = p[self.tris[:, 0]], p[self.tris[:, 1]], p[self.tris[:, 2]]
        # Unity is left-handed with clockwise front faces: normal = cross(b - a, c - a) after the winding flip
        fn = np.cross(b - a, c - a)
        acc = np.zeros((self.src.max() + 1, 3))
        for k in range(3):
            np.add.at(acc, self.src[self.tris[:, k]], fn)
        n = acc[self.src]
        n /= np.linalg.norm(n, axis=1, keepdims=True) + 1e-12
        return n

    def adjacency(self):
        """Neighbour lists over welded points (for smoothing weight fields)."""
        m = self.src.max() + 1
        nb = [set() for _ in range(m)]
        for t in self.tris:
            s = self.src[t]
            for i in range(3):
                for j in range(3):
                    if i != j:
                        nb[s[i]].add(s[j])
        return [list(x) for x in nb]

    def smooth_field(self, w, iterations=4, amount=0.5):
        """Laplacian smoothing of a per-vertex field over the welded mesh (softens weight borders)."""
        m = self.src.max() + 1
        nb = self.adjacency()
        w = np.asarray(w, np.float64)
        squeeze = w.ndim == 1
        if squeeze:
            w = w[:, None]
        pw = np.zeros((m, w.shape[1]))
        cnt = np.zeros(m)
        np.add.at(pw, self.src, w)
        np.add.at(cnt, self.src, 1)
        pw /= cnt[:, None]
        for _ in range(iterations):
            avg = np.array([pw[x].mean(0) if x else pw[i] for i, x in enumerate(nb)])
            pw = pw * (1 - amount) + avg * amount
        out = pw[self.src]
        return out[:, 0] if squeeze else out

    def normalise(self, height):
        """Scale to `height`, centre on X/Z, lowest point on y = 0. Returns the scale factor."""
        mn, mx = self.pos.min(0), self.pos.max(0)
        s = height / (mx[1] - mn[1])
        c = (mn + mx) / 2
        self.pos = (self.pos - [c[0], mn[1], c[2]]) * s
        return s
