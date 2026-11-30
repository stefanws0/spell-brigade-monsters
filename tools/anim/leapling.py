"""Leapling move loop: one hop, 0.6 s.

Timeline (u = 0..1 of the loop), read it like an animator's key sheet:
  0.00-0.22  anticipation: sinks into a deep crouch, squashes wide, nose dips, back legs fold up
  0.22-0.32  launch: snaps up and stretches tall, nose up, back legs shoot out long behind, front feet leave first
  0.32-0.70  airborne: arc to the apex (16 cm), back legs tuck up under the body, nose comes down, front feet reach
  0.70-0.80  landing: front feet touch, then the back feet; big squash, the belly jiggles (damped)
  0.80-1.00  recovery, flowing straight into the next crouch
The hop stays in place (the game moves the root); the body only leans a few cm forward and back.
Feet are placed by a small IK: while planted they stay put on the ground; in the air they follow keyed targets.
Unity space: Y up, +Z = front, X = right.
"""
import math

import numpy as np

from rig import Curve, affine, normalise_weights, smoothstep, spring_follow

NAME = 'Leapling'
HEIGHT = 0.67          # Crabling's height
FRAMES = 24
FRAMERATE = 40.0       # 24 / 40 = 0.6 s
LOOP_SECONDS = FRAMES / FRAMERATE

# ---------------------------------------------------------------- body keys
BODY_Y = Curve([(0.0, -0.045), (0.14, -0.08), (0.22, -0.065), (0.30, 0.05), (0.40, 0.17), (0.50, 0.21),
                (0.60, 0.17), (0.70, 0.03), (0.75, -0.04), (0.80, -0.08), (0.90, -0.045)])
BODY_Z = Curve([(0.0, -0.01), (0.14, -0.035), (0.30, 0.035), (0.50, 0.03), (0.70, 0.0), (0.80, -0.015)])
BODY_PITCH = Curve([(0.0, 2.0), (0.14, 6.0), (0.24, 2.0), (0.32, -18.0), (0.42, -9.0), (0.52, -2.0),
                    (0.66, 11.0), (0.74, 7.0), (0.82, 2.0), (0.92, 1.0)])  # + = nose down
BODY_SY = Curve([(0.0, 0.93), (0.14, 0.85), (0.23, 0.9), (0.31, 1.15), (0.40, 1.07), (0.52, 1.0),
                 (0.66, 1.05), (0.74, 0.95), (0.80, 0.83), (0.90, 0.94)])
BODY_ROLL = Curve([(0.0, 0.0), (0.3, 1.5), (0.55, 0.0), (0.8, -1.0)])  # a little asymmetry so it isn't a machine

# ---------------------------------------------------------------- feet: planted weight and in-air targets (body space)
BACK_PLANT = Curve([(0.0, 1.0), (0.30, 1.0), (0.36, 0.0), (0.70, 0.0), (0.76, 1.0)], tension=0.4)
FRONT_PLANT = Curve([(0.0, 1.0), (0.23, 1.0), (0.28, 0.0), (0.66, 0.0), (0.71, 1.0)], tension=0.4)
# offsets from the rest foot, in body space (y, z)
BACK_AIR_Y = Curve([(0.0, 0.0), (0.33, -0.17), (0.40, -0.12), (0.52, 0.05), (0.62, 0.04), (0.72, -0.03)])
BACK_AIR_Z = Curve([(0.0, 0.0), (0.33, -0.20), (0.40, -0.26), (0.52, -0.05), (0.62, 0.02), (0.72, 0.0)])
FRONT_AIR_Y = Curve([(0.0, 0.0), (0.28, 0.03), (0.40, 0.07), (0.55, 0.03), (0.66, -0.05), (0.72, -0.02)])
FRONT_AIR_Z = Curve([(0.0, 0.0), (0.28, -0.03), (0.40, -0.06), (0.55, 0.03), (0.66, 0.09), (0.72, 0.03)])


def classify(mesh, albedo):
    p = mesh.pos
    H, W, _ = albedo.shape
    col = albedo[np.clip(((1 - mesh.uv[:, 1]) * H).astype(int), 0, H - 1), np.clip((mesh.uv[:, 0] * W).astype(int), 0, W - 1)]
    ax = np.abs(p[:, 0])
    back = (ax > 0.22) & (p[:, 2] < 0.08) & (p[:, 1] < 0.45)
    front = (ax > 0.1) & (p[:, 2] > 0.08) & (p[:, 1] < 0.25) & ~back
    pink = (col[:, 0] > col[:, 2] + 0.08) & (col[:, 0] > 0.55)
    belly = pink & (p[:, 2] > -0.05) & (p[:, 1] < 0.42) & (ax < 0.3) & ~front
    return dict(back=back, front=front, belly=belly)


def axis_scale(d, k):
    d = d / np.linalg.norm(d)
    return np.eye(3) + (k - 1) * np.outer(d, d)


def rot_between(a, b):
    a = a / np.linalg.norm(a)
    b = b / np.linalg.norm(b)
    v = np.cross(a, b)
    c = float(np.dot(a, b))
    if np.linalg.norm(v) < 1e-9:
        return np.eye(3)
    vx = np.array([[0, -v[2], v[1]], [v[2], 0, -v[0]], [-v[1], v[0], 0]])
    return np.eye(3) + vx + vx @ vx * (1 / (1 + c))


def leg_local(hip, foot_rest, foot_target):
    """Body-space 4x4 that turns and stretches the leg so its foot lands on foot_target."""
    r = foot_rest - hip
    t = foot_target - hip
    k = np.linalg.norm(t) / np.linalg.norm(r)
    k = float(np.clip(k, 0.6, 1.6))
    M3 = rot_between(r, t) @ axis_scale(r, k)
    M = np.eye(4)
    M[:3, :3] = M3
    M[:3, 3] = hip - M3 @ hip
    return M


def soft_ground(y, band=0.02):
    """Anything pushed below the floor is squashed flat against it (soft, so it doesn't crease)."""
    return np.where(y > band, y, band * np.exp((y - band) / band))


def build(mesh, albedo):
    p = mesh.pos.copy()
    m = classify(mesh, albedo)
    nF = FRAMES
    u = np.arange(nF) / nF
    ax = np.abs(p[:, 0])

    # ------------------------------------------------------------ landmarks
    side = {s: (p[:, 0] * s > 0) for s in (-1, 1)}
    legs = {}
    for kind, mask, hip_yz in (('back', m['back'], (0.30, -0.16)), ('front', m['front'], (0.24, 0.16))):
        for s in (-1, 1):
            sel = mask & side[s]
            low = sel & (p[:, 1] < 0.04)
            foot = p[low].mean(0) if low.any() else p[sel].mean(0)
            foot[1] = 0.0
            hip = np.array([0.22 * s if kind == 'back' else 0.17 * s, hip_yz[0], hip_yz[1]])
            legs[(kind, s)] = (sel, hip, foot)

    # ------------------------------------------------------------ weights: body, head, 4 legs
    names = ['body', 'head'] + [f'{k}{s:+d}' for k in ('back', 'front') for s in (-1, 1)]
    raw = np.zeros((mesh.n, len(names)))
    raw[:, 1] = smoothstep(0.02, 0.2, p[:, 2]) * smoothstep(0.3, 0.42, p[:, 1])
    for i, (key, (sel, hip, foot)) in enumerate(legs.items()):
        top = 0.42 if key[0] == 'back' else 0.26
        w = sel * smoothstep(top, top * 0.35, p[:, 1])
        raw[:, 2 + i] = np.clip(mesh.smooth_field(w, 3, 0.5) * 1.15, 0, 1)
    W = normalise_weights(raw, root_index=0)

    belly_w = mesh.smooth_field(m['belly'].astype(float), 3, 0.5) * smoothstep(0.45, 0.2, p[:, 1])

    # ------------------------------------------------------------ secondary motion
    def follow(arr, peak, stiffness, damping):
        a = np.asarray(arr, np.float64)
        a = a / (np.abs(a).max() + 1e-12)
        out = spring_follow(lambda x: np.interp(np.mod(x, 1.0) * nF, np.arange(nF + 1), np.append(a, a[0])),
                            frames=nF, loop_seconds=LOOP_SECONDS, stiffness=stiffness, damping=damping)
        return out / (np.abs(out).max() + 1e-12) * peak

    by = BODY_Y(u)
    vy = (np.roll(by, -1) - np.roll(by, 1)) / 2
    acc = (np.roll(vy, -1) - np.roll(vy, 1)) / 2
    head_pitch = follow(acc, 6.0, 70, 6.0)  # the heavy head lags the body: nods down on landing, up on launch
    # belly jiggle: a damped wobble kicked by each impact (landing hard, take-off soft)
    jig = np.zeros(nF)
    for t0, amp in ((0.76, 1.0), (0.29, -0.45)):
        dt = np.mod(u - t0, 1.0) * LOOP_SECONDS
        jig += amp * np.exp(-dt / 0.09) * np.sin(2 * math.pi * 9.0 * dt)
    jig *= 0.035

    frames = np.zeros((nF, mesh.n, 3))
    center = np.array([0.0, 0.25, 0.0])
    for f in range(nF):
        x = u[f]
        sy = float(BODY_SY(x))
        sxz = 1 / math.sqrt(sy)
        B = affine(center, t=(0, BODY_Y(x), BODY_Z(x)), r=(BODY_PITCH(x), 0, BODY_ROLL(x)), s=(sxz, sy, sxz))
        # squash/stretch scales about the body centre; keep the planted contact on the floor in body space
        Binv = np.linalg.inv(B)
        H = affine((0, 0.4, 0.1), r=(head_pitch[f], 0, 0))
        mats = [B, B @ H]
        for (kind, s), (sel, hip, foot) in legs.items():
            plant = float((BACK_PLANT if kind == 'back' else FRONT_PLANT)(x))
            plant = min(max(plant, 0.0), 1.0)
            ay, az = ((BACK_AIR_Y, BACK_AIR_Z) if kind == 'back' else (FRONT_AIR_Y, FRONT_AIR_Z))
            air_target = foot + np.array([0.04 * s * (kind == 'back') * float(ay(x) < 0), ay(x), az(x)])
            ground_world = np.append(foot, 1.0)
            ground_body = (Binv @ ground_world)[:3]
            target = plant * ground_body + (1 - plant) * air_target
            mats.append(B @ leg_local(hip, foot, target))
        mats = np.stack(mats)
        rest = p.copy()
        rest[:, 1] += jig[f] * belly_w * -1.0
        rest[:, 2] += jig[f] * belly_w * 0.5
        rest[:, 0] += jig[f] * belly_w * np.sign(p[:, 0]) * 0.4
        h = np.concatenate([rest, np.ones((mesh.n, 1))], 1)
        per_bone = np.einsum('bij,vj->bvi', mats, h)[..., :3]
        out = np.einsum('vb,bvi->vi', W, per_bone)
        out[:, 1] = soft_ground(out[:, 1])
        frames[f] = out
    return frames, dict(weights=W, bones=names, masks=m)
