"""A small code rig: bones with pivots, linear blend skinning, and keyed looping curves.

Bones live in model space (Unity axes, see meshio). A bone's pose is translate / rotate / scale about its rest pivot,
applied after its parent's. Curves are keyframes on a looping 0..1 timeline with Hermite interpolation, so every
channel loops seamlessly by construction.
"""
import math

import numpy as np


# ---------------------------------------------------------------- curves

class Curve:
    """Looping keyed curve. keys = [(t, value), ...] with t in [0, 1). Optional per-key tangent scale ("tension")."""

    def __init__(self, keys, tension=0.0):
        keys = sorted(keys)
        self.t = np.array([k[0] for k in keys], np.float64)
        self.v = np.array([k[1] for k in keys], np.float64)
        self.tension = tension
        n = len(keys)
        self.m = np.zeros(n)
        if n == 1:
            return
        for i in range(n):
            tp, vp = self.t[i - 1], self.v[i - 1]
            tn, vn = self.t[(i + 1) % n], self.v[(i + 1) % n]
            if i == 0:
                tp -= 1.0
            if i == n - 1:
                tn += 1.0
            # Catmull-Rom style tangent for uneven spacing
            self.m[i] = (1 - tension) * (vn - vp) / (tn - tp)

    def __call__(self, x):
        x = np.mod(np.asarray(x, np.float64), 1.0)
        n = len(self.t)
        if n == 1:
            return np.full_like(x, self.v[0])
        i = np.searchsorted(self.t, x, side='right') - 1  # key at or before x (-1 = wrap from last)
        i = np.where(i < 0, n - 1, i)
        j = (i + 1) % n
        t0 = self.t[i]
        t1 = self.t[j] + np.where(j <= i, 1.0, 0.0)
        xx = np.where(x < t0, x + 1.0, x)
        h = t1 - t0
        s = (xx - t0) / h
        s2, s3 = s * s, s * s * s
        h00 = 2 * s3 - 3 * s2 + 1
        h10 = s3 - 2 * s2 + s
        h01 = -2 * s3 + 3 * s2
        h11 = s3 - s2
        return h00 * self.v[i] + h10 * h * self.m[i] + h01 * self.v[j] + h11 * h * self.m[j]


def wave(phase, x):
    """Plain looping sine on the 0..1 timeline (for small secondary noise only)."""
    return np.sin(2 * math.pi * (np.asarray(x) - phase))


def lagged(curve, lag):
    """The same motion, `lag` of a loop later (follow-through / overlapping action)."""
    return lambda x: curve(np.asarray(x) - lag)


def spring_follow(driver, frames, stiffness=60.0, damping=7.0, loop_seconds=1.0, warm_loops=6):
    """Run a damped spring that chases driver(t) over several loops and return its last loop, sampled at `frames`
    points. The result is periodic (the spring has settled into the loop) and gives natural lag + overshoot."""
    steps_per_frame = 8
    dt = loop_seconds / (frames * steps_per_frame)
    x = float(driver(0.0))
    v = 0.0
    out = np.zeros(frames)
    total = warm_loops * frames * steps_per_frame
    for k in range(total + frames * steps_per_frame):
        t = (k * dt / loop_seconds) % 1.0
        target = float(driver(t))
        a = stiffness * (target - x) - damping * v
        v += a * dt
        x += v * dt
        if k >= total and (k - total) % steps_per_frame == 0:
            out[(k - total) // steps_per_frame] = x
    return out


# ---------------------------------------------------------------- transforms

def rot_matrix(rx, ry, rz):
    """Degrees, applied X then Y then Z (extrinsic)."""
    rx, ry, rz = map(math.radians, (rx, ry, rz))
    cx, sx, cy, sy, cz, sz = math.cos(rx), math.sin(rx), math.cos(ry), math.sin(ry), math.cos(rz), math.sin(rz)
    Rx = np.array([[1, 0, 0], [0, cx, -sx], [0, sx, cx]])
    Ry = np.array([[cy, 0, sy], [0, 1, 0], [-sy, 0, cy]])
    Rz = np.array([[cz, -sz, 0], [sz, cz, 0], [0, 0, 1]])
    return Rz @ Ry @ Rx


def affine(pivot, t=(0, 0, 0), r=(0, 0, 0), s=(1, 1, 1)):
    """4x4: move to pivot, scale, rotate, translate, move back."""
    M = np.eye(4)
    RS = rot_matrix(*r) @ np.diag(s)
    M[:3, :3] = RS
    p = np.asarray(pivot, np.float64)
    M[:3, 3] = p + np.asarray(t, np.float64) - RS @ p
    return M


class Rig:
    def __init__(self):
        self.bones = []  # (name, parent, pivot)
        self.index = {}

    def bone(self, name, pivot, parent=None):
        self.index[name] = len(self.bones)
        self.bones.append((name, parent, np.asarray(pivot, np.float64)))
        return name

    def world(self, pose):
        """pose: name -> dict(t=, r=, s=). Returns list of 4x4 world matrices (bone order)."""
        mats = []
        for name, parent, pivot in self.bones:
            p = pose.get(name, {})
            local = affine(pivot, p.get('t', (0, 0, 0)), p.get('r', (0, 0, 0)), p.get('s', (1, 1, 1)))
            M = local if parent is None else mats[self.index[parent]] @ local
            mats.append(M)
        return mats

    def skin(self, rest, weights, pose):
        """rest (V,3), weights (V,B) rows summing to 1 -> posed (V,3)."""
        mats = np.stack(self.world(pose))  # B,4,4
        h = np.concatenate([rest, np.ones((len(rest), 1))], 1)  # V,4
        per_bone = np.einsum('bij,vj->bvi', mats, h)[..., :3]  # B,V,3
        return np.einsum('vb,bvi->vi', weights, per_bone)


# ---------------------------------------------------------------- weight helpers

def smoothstep(e0, e1, x):
    t = np.clip((np.asarray(x, np.float64) - e0) / (e1 - e0), 0, 1)
    return t * t * (3 - 2 * t)


def normalise_weights(cols, root_index=0):
    """cols: (V,B) raw influences in [0,1], applied as a hierarchy: later columns take their share from what is left.
    Column root_index gets the remainder. Returns rows summing to 1."""
    V, B = cols.shape
    w = np.zeros_like(cols)
    left = np.ones(V)
    for b in range(B - 1, -1, -1):
        if b == root_index:
            continue
        take = np.clip(cols[:, b], 0, 1) * left
        w[:, b] = take
        left -= take
    w[:, root_index] += left
    return w
