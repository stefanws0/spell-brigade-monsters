"""Spine Urchin move loop: a quick four-legged scuttle (0.4 s).

Read it as an animator's sheet. The Meshy model (assets/source/urchin) is a spiky ball on four short crab legs,
with a pair of cream fangs under its single eye. One loop = one full stride of a trot:
  * diagonal pairs move together (front-left + back-right, then front-right + back-left), like a crab-ish trot;
  * a leg in stance has its foot on the floor, sliding back under the body at the ground speed; in swing it lifts,
    swings forward and reaches a little past its rest spot before it plants;
  * the body dips each time a pair plants (twice a loop), rolls a little towards the planted front foot and pitches
    with the step; the spiky ball is heavy, so it rides those on a spring (slightly late, a small overshoot);
  * the fangs clack once a loop, late, as if the urchin chews the air.
Everything is in Unity space: Y up, +Z = front, X = right.
"""
import math

import numpy as np

from rig import Curve, affine, smoothstep, spring_follow

NAME = 'Urchin'
HEIGHT = 1.05          # a little taller than a Crabling pack, about a Spitter
FRAMES = 16
FRAMERATE = 40.0       # 16 / 40 = 0.4 s
LOOP_SECONDS = FRAMES / FRAMERATE
GROUND_SPEED = 1.6     # m/s the game moves it at (Spitter speed x the default multiplier; see ModConfig)


def components(mesh):
    """Meshy's remesh is made of UV patches; the legs are patches of their own. Connected pieces over the UNwelded
    vertices (each (position, uv) pair) find those patches."""
    n = mesh.n
    nb = [set() for _ in range(n)]
    for t in mesh.tris:
        for i in range(3):
            for j in range(3):
                if i != j:
                    nb[t[i]].add(t[j])
    comp = -np.ones(n, int)
    c = 0
    for s in range(n):
        if comp[s] >= 0:
            continue
        stack = [s]
        comp[s] = c
        while stack:
            x = stack.pop()
            for y in nb[x]:
                if comp[y] < 0:
                    comp[y] = c
                    stack.append(y)
        c += 1
    return comp, c


def classify(mesh, albedo):
    p = mesh.pos
    H = p[:, 1].max()
    H, W, _ = albedo.shape[0], albedo.shape[1], None
    col = albedo[np.clip(((1 - mesh.uv[:, 1]) * H).astype(int), 0, H - 1), np.clip((mesh.uv[:, 0] * W).astype(int), 0, W - 1)]
    vc, n = components(mesh)
    h = p[:, 1].max()
    legs = {}
    for k in range(n):
        sel = vc == k
        q = p[sel]
        if q[:, 1].min() > 0.06 * h or abs(q[:, 0].mean()) < 0.12 * h:
            continue  # only pieces that reach the floor away from the middle are legs
        key = ('R' if q[:, 0].mean() > 0 else 'L') + ('F' if q[:, 2].mean() > 0.02 * h else 'B')
        legs.setdefault(key, np.zeros(mesh.n, bool))
        legs[key] |= sel
    # fangs: cream pieces low at the front
    sat = col.max(1) - col.min(1)
    cream = (col.mean(1) > 0.5) & (sat < 0.35)
    fang = cream & (p[:, 2] > 0.30 * h) & (p[:, 1] < 0.42 * h) & (np.abs(p[:, 0]) < 0.22 * h)
    return legs, fang, col


def build(mesh, albedo):
    p = mesh.pos.copy()
    h = p[:, 1].max()
    legs, fang, _ = classify(mesh, albedo)
    assert sorted(legs) == ['LB', 'LF', 'RB', 'RF'], f'expected four legs, found {sorted(legs)}'
    nF = FRAMES
    u = np.arange(nF) / nF

    # ---------------------------------------------------------------- per leg: hip, foot, weights
    hip_y = 0.30 * h
    leg = {}
    for key, sel in legs.items():
        q = p[sel]
        foot = q[np.argmin(q[:, 1])]
        top = q[q[:, 1] > np.percentile(q[:, 1], 80)].mean(0)
        hip = np.array([top[0] * 0.8, max(top[1], hip_y), top[2] * 0.85])
        # the leg piece follows the leg fully below the hip and blends into the body above it
        w = np.where(sel, smoothstep(hip[1] + 0.06 * h, hip[1] - 0.05 * h, p[:, 1]), 0.0)
        # per welded point (smooth_field averages the copies along a patch border), so a seam never opens
        w = mesh.smooth_field(w, iterations=1, amount=0.3)
        leg[key] = dict(hip=hip, foot=foot, w=w, length=np.linalg.norm(foot - hip))

    # ---------------------------------------------------------------- the gait
    STRIDE = GROUND_SPEED * LOOP_SECONDS * 0.5      # a foot slides back this far during its half-loop stance
    LIFT = 0.10 * h
    REACH = 0.15                                    # swing reaches this share of the stride past the rest spot
    phase0 = {'LF': 0.0, 'RB': 0.0, 'RF': 0.5, 'LB': 0.5}

    def foot_offset(ph):
        """(dz, dy) of a foot relative to its rest spot. ph 0..0.5 stance (front -> back), 0.5..1 swing."""
        ph = np.mod(ph, 1.0)
        if ph < 0.5:
            s = ph / 0.5
            return STRIDE * (0.5 - s), 0.0
        s = (ph - 0.5) / 0.5
        e = s * s * (3 - 2 * s)                     # ease out of the floor and into the plant
        dz = STRIDE * (-0.5 + e * (1 + REACH)) - STRIDE * REACH * smoothstep(0.8, 1.0, s)
        dy = LIFT * math.sin(math.pi * s) ** 0.8
        return dz, dy

    # ---------------------------------------------------------------- the body
    def as_curve(arr):
        return lambda x: np.interp(np.mod(np.asarray(x), 1.0) * nF, np.arange(nF + 1), np.append(arr, arr[0]))

    def follow(driver, peak, stiffness, damping):
        d = np.asarray(driver, np.float64)
        d = d / (np.abs(d).max() + 1e-12)
        out = spring_follow(as_curve(d), frames=nF, loop_seconds=LOOP_SECONDS, stiffness=stiffness, damping=damping)
        return out / (np.abs(out).max() + 1e-12) * peak

    plant = np.cos(4 * math.pi * u)                 # +1 when a pair plants (u = 0, 0.5)
    side = np.cos(2 * math.pi * u)                  # +1 while LF/RB carry the weight
    body_y = follow(-plant, 0.022 * h, 260, 14)     # dips after each plant
    body_roll = follow(side, 2.5, 160, 9)           # leans onto the planted front foot
    body_pitch = follow(np.sin(4 * math.pi * u), 1.5, 160, 9)
    body_yaw = follow(np.sin(2 * math.pi * u - 0.6), 1.5, 120, 8)
    FANG = Curve([(0.0, 0.0), (0.55, 0.0), (0.68, 1.0), (0.8, -0.2), (0.9, 0.0)])
    fang_pitch = 9.0 * FANG(u)

    body_pivot = np.array([0.0, 0.5 * h, 0.0])
    fang_pivot = np.array([0.0, 0.42 * h, 0.40 * h])
    W_leg = sum(l['w'] for l in leg.values())
    W_fang = mesh.smooth_field(fang.astype(float), 1, 0.3) * (1 - W_leg)
    W_body = 1 - W_leg - W_fang

    frames = np.zeros((nF, mesh.n, 3))
    hp = np.concatenate([p, np.ones((mesh.n, 1))], 1)
    for f in range(nF):
        B = affine(body_pivot, t=(0, body_y[f], 0), r=(body_pitch[f], body_yaw[f], body_roll[f]))
        out = W_body[:, None] * (hp @ B.T)[:, :3]
        Fm = B @ affine(fang_pivot, r=(fang_pitch[f], 0, 0))
        out += W_fang[:, None] * (hp @ Fm.T)[:, :3]
        for key, l in leg.items():
            dz, dy = foot_offset(u[f] - phase0[key])
            hip_now = (B @ np.append(l['hip'], 1))[:3]
            # aim the rigid leg from its (moving) hip at the wanted foot spot: rest foot + step offset
            want = l['foot'] + np.array([0.0, dy, dz])
            a = l['foot'] - l['hip']
            b = want - hip_now
            b = b / np.linalg.norm(b) * np.linalg.norm(a)  # a rigid leg keeps its length
            R = rotation_between(a, b)
            M = np.eye(4)
            M[:3, :3] = R
            M[:3, 3] = hip_now - R @ l['hip']
            out += l['w'][:, None] * (hp @ M.T)[:, :3]
        # feet press on the floor, never through it
        out[:, 1] = np.where(out[:, 1] > 0.01, out[:, 1], 0.01 * np.exp((out[:, 1] - 0.01) / 0.01))
        frames[f] = out
    info = dict(weights=np.stack([W_body, W_fang] + [leg[k]['w'] for k in sorted(leg)], 1),
                bones=['body', 'fang'] + sorted(leg),
                stride=STRIDE, legs={k: (leg[k]['hip'].round(3).tolist(), leg[k]['foot'].round(3).tolist()) for k in leg})
    return frames, info


def border_falloff(mesh, sel, rings=2):
    """0 on the open border of the selected piece, rising to 1 `rings` edge-steps inside it."""
    from collections import Counter
    edges = Counter()
    for t in mesh.tris:
        s = mesh.src[t]
        for i in range(3):
            a, b = sorted((s[i], s[(i + 1) % 3]))
            edges[(a, b)] += 1
    n = mesh.src.max() + 1
    dist = np.full(n, rings, float)
    border = {v for (a, b), c in edges.items() if c == 1 for v in (a, b)}
    picked = set(mesh.src[sel])
    frontier = [v for v in border if v in picked]
    for v in frontier:
        dist[v] = 0
    nb = mesh.adjacency()
    for r in range(1, rings):
        nxt = []
        for v in frontier:
            for x in nb[v]:
                if dist[x] > r:
                    dist[x] = r
                    nxt.append(x)
        frontier = nxt
    return (dist / rings)[mesh.src]


def rotation_between(a, b):
    """Smallest rotation taking direction a to direction b."""
    a = a / np.linalg.norm(a)
    b = b / np.linalg.norm(b)
    v = np.cross(a, b)
    c = float(np.dot(a, b))
    if np.linalg.norm(v) < 1e-9:
        return np.eye(3)
    vx = np.array([[0, -v[2], v[1]], [v[2], 0, -v[0]], [-v[1], v[0], 0]])
    return np.eye(3) + vx + vx @ vx * (1 / (1 + c))
