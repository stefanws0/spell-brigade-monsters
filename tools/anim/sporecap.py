"""Sporecap move loop: a quick, bouncy waddle (0.375 s).

Read it as an animator's sheet. The Meshy model (assets/source/sporecap) is a walking mushroom: a big floppy cap on
a short stalk with one eye, two stubby arms and two stubby feet. One loop = one stride (left step, right step):
  * the feet alternate: a planted foot slides back under the body at the ground speed, the other lifts, swings
    forward and plants a little ahead;
  * the stalk waddles: it rolls over the planted foot (side to side once a loop) and bobs up twice a loop, at each
    passing pose, down at each plant;
  * the arms swing against the legs (left arm forward with the right foot) and flap out a little at the top;
  * the cap is a heavy, soft load: it follows the stalk on a spring (late, overshoots), so it wobbles and its rim
    flops a little after every step.
Everything is in Unity space: Y up, +Z = front, X = right.
"""
import math

import numpy as np

from rig import Curve, affine, smoothstep, spring_follow
from urchin import components, rotation_between

NAME = 'Sporecap'
HEIGHT = 1.15
FRAMES = 15
FRAMERATE = 40.0       # 15 / 40 = 0.375 s
LOOP_SECONDS = FRAMES / FRAMERATE
GROUND_SPEED = 1.25    # m/s it walks at in game: Stinkbug 2.5 x SpeedMultiplier 0.5 (ModConfig)


def classify(mesh):
    """Parts from Meshy's UV patches (the remesh keeps each body part in patches of its own)."""
    p = mesh.pos
    h = p[:, 1].max()
    vc, n = components(mesh)
    parts = {k: np.zeros(mesh.n, bool) for k in ('footL', 'footR', 'armL', 'armR', 'cap')}
    for k in range(n):
        sel = vc == k
        q = p[sel]
        c = q.mean(0)
        if q[:, 1].min() < 0.02 * h and q[:, 1].max() < 0.2 * h:
            parts['footR' if c[0] > 0 else 'footL'] |= sel
        elif q[:, 1].min() > 0.18 * h and q[:, 1].max() < 0.45 * h and abs(c[0]) > 0.24 * h:
            parts['armR' if c[0] > 0 else 'armL'] |= sel
        elif q[:, 1].min() > 0.40 * h:
            parts['cap'] |= sel  # the cap and the little fangs under its rim
    return parts


def build(mesh, albedo):
    p = mesh.pos.copy()
    h = p[:, 1].max()
    parts = classify(mesh)
    for k, v in parts.items():
        assert v.sum() > 10, f'part {k} not found'
    nF = FRAMES
    u = np.arange(nF) / nF

    def as_curve(arr):
        return lambda x: np.interp(np.mod(np.asarray(x), 1.0) * nF, np.arange(nF + 1), np.append(arr, arr[0]))

    def follow(driver, peak, stiffness, damping, lag=0.0):
        d = np.asarray(driver, np.float64)
        d = d / (np.abs(d).max() + 1e-12)
        out = spring_follow(lambda x: as_curve(d)(x - lag), frames=nF, loop_seconds=LOOP_SECONDS,
                            stiffness=stiffness, damping=damping)
        return out / (np.abs(out).max() + 1e-12) * peak

    # ---------------------------------------------------------------- weights (per welded point: no seams open)
    def soft(mask, it=1):
        return mesh.smooth_field(mask.astype(float), iterations=it, amount=0.35)

    feet = {}
    for side, key in ((-1, 'footL'), (1, 'footR')):
        sel = parts[key]
        q = p[sel]
        hip = np.array([q[:, 0].mean(), q[:, 1].max() + 0.02 * h, q[:, 2].mean()])
        sole = np.array([q[:, 0].mean(), 0.0, q[:, 2].mean() + 0.03 * h])
        feet[key] = dict(hip=hip, sole=sole, w=soft(sel) * smoothstep(hip[1] + 0.03 * h, hip[1] - 0.05 * h, p[:, 1]))
    arms = {}
    for side, key in ((-1, 'armL'), (1, 'armR')):
        sel = parts[key]
        q = p[sel]
        shoulder = q[np.argmin(np.abs(q[:, 0]))].copy()  # innermost point = where the arm meets the stalk
        arms[key] = dict(pivot=shoulder, w=soft(sel))
    cap_w = soft(parts['cap'], 2) * smoothstep(0.40 * h, 0.48 * h, p[:, 1])

    W_feet = sum(f['w'] for f in feet.values())
    W_arms = sum(a['w'] for a in arms.values()) * (1 - W_feet)
    W_cap = cap_w * (1 - W_feet - W_arms)
    W_body = 1 - W_feet - W_arms - W_cap

    # ---------------------------------------------------------------- the step
    STRIDE = GROUND_SPEED * LOOP_SECONDS * 0.5
    LIFT = 0.07 * h
    phase0 = {'footL': 0.0, 'footR': 0.5}

    def foot_offset(ph):
        ph = np.mod(ph, 1.0)
        if ph < 0.5:
            return STRIDE * (0.5 - ph / 0.5), 0.0
        s = (ph - 0.5) / 0.5
        e = s * s * (3 - 2 * s)
        return STRIDE * (-0.5 + e), LIFT * math.sin(math.pi * s) ** 0.7

    # ---------------------------------------------------------------- the stalk and the cap
    # the left foot is planted for u in 0..0.5: roll over it (towards -X = negative roll about Z... in Unity, a
    # positive Z rotation tips the top towards -X)
    over_left = np.cos(2 * math.pi * (u - 0.25))      # +1 at mid-stance of the left foot
    body_roll = follow(over_left, 7.0, 140, 9)         # degrees, top towards the planted foot
    body_y = follow(-np.cos(4 * math.pi * u), 0.035 * h, 220, 12)  # up at the passing poses, down at the plants
    body_yaw = follow(-over_left, 5.0, 120, 9, lag=0.05)  # hips turn with the swinging leg
    body_pitch = follow(np.cos(4 * math.pi * u), 2.0, 160, 10)

    cap_roll = follow(body_roll, 6.0, 55, 4.0, lag=0.06)  # the heavy cap lags the stalk and overshoots
    cap_y = follow(body_y, 0.025 * h, 60, 4.0, lag=0.04)
    cap_pitch = follow(np.sin(4 * math.pi * u), 3.0, 60, 4.0)
    cap_squash = 1 - 0.04 * np.cos(4 * math.pi * (u - 0.08))  # flattens a little after each plant

    arm_swing = {'armL': follow(-np.cos(2 * math.pi * u), 28.0, 120, 7, lag=0.04),
                 'armR': follow(np.cos(2 * math.pi * u), 28.0, 120, 7, lag=0.04)}
    arm_flap = follow(np.cos(4 * math.pi * u), 8.0, 100, 6, lag=0.06)

    body_pivot = np.array([0.0, 0.12 * h, 0.0])
    cap_pivot = np.array([0.0, 0.50 * h, 0.0])
    hp = np.concatenate([p, np.ones((mesh.n, 1))], 1)
    frames = np.zeros((nF, mesh.n, 3))
    for f in range(nF):
        B = affine(body_pivot, t=(0, body_y[f], 0), r=(body_pitch[f], body_yaw[f], body_roll[f]))
        out = W_body[:, None] * (hp @ B.T)[:, :3]
        C = B @ affine(cap_pivot, t=(0, cap_y[f], 0), r=(cap_pitch[f], 0, cap_roll[f]), s=(1 / math.sqrt(cap_squash[f]), cap_squash[f], 1 / math.sqrt(cap_squash[f])))
        out += W_cap[:, None] * (hp @ C.T)[:, :3]
        for key, a in arms.items():
            side = -1 if key == 'armL' else 1
            A = B @ affine(a['pivot'], r=(arm_swing[key][f], 0, -side * arm_flap[f]))
            out += a['w'][:, None] * (hp @ A.T)[:, :3]
        for key, ft in feet.items():
            dz, dy = foot_offset(u[f] - phase0[key])
            hip_now = (B @ np.append(ft['hip'], 1))[:3]
            want = ft['sole'] + np.array([0.0, dy, dz])
            a_ = ft['sole'] - ft['hip']
            b_ = want - hip_now
            R = rotation_between(a_, b_)
            # the stubby foot stretches or squashes a little to reach (cartoon legs, no knee)
            k = np.clip(np.linalg.norm(b_) / np.linalg.norm(a_), 0.8, 1.25)
            M = np.eye(4)
            M[:3, :3] = R @ np.diag([1.0, 1.0, 1.0])
            rel = hp[:, :3] - ft['hip']
            along = a_ / np.linalg.norm(a_)
            stretched = rel + np.outer(rel @ along, along) * (k - 1)
            moved = stretched @ R.T + hip_now
            out += ft['w'][:, None] * moved
        out[:, 1] = np.where(out[:, 1] > 0.01, out[:, 1], 0.01 * np.exp((out[:, 1] - 0.01) / 0.01))
        frames[f] = out
    info = dict(weights=np.stack([W_body, W_cap] + [arms[k]['w'] for k in sorted(arms)] + [feet[k]['w'] for k in sorted(feet)], 1),
                bones=['body', 'cap'] + sorted(arms) + sorted(feet), stride=STRIDE)
    return frames, info
