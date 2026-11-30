"""Leapling move loop: one hop, 0.7 s, modelled on how real frogs jump.

Real frog jump (Rana-style, see docs/leapling-hop.md): crouch with the nose a little up and the hind legs folded
under the body; take-off is a fast (~80 ms) extension of the hind legs straight BACK along the body line while the
body pitches nose-up ~30 deg and the front feet leave the ground first and fold back along the chest; in the air the
hind legs trail fully extended, the body follows a ballistic arc and rotates nose-down; just before landing the hind
legs fold forward under the body and the front feet reach forward; landing goes hands, then belly, then feet, and the
body tips back up into the next crouch.

Timeline (u = 0..1 of the loop):
  0.00-0.20  crouch: sitting low, nose slightly up, body drifting back over the hind feet
  0.20-0.30  take-off: front feet lift first, body pitches nose-up and drives forward and up, hind legs extend backwards
  0.30-0.76  airborne: ballistic arc (apex ~19 cm), legs trail long, then fold forward; nose rotates down; hands reach
  0.76-0.82  landing: hands touch, belly sinks, hind feet slap down under the body
  0.82-1.00  recovery: body tips back up into the crouch
The hop stays near the root (the game moves the root); the body surges forward in the air and lags on the ground so
the planted feet slip less.
Unity space: Y up, +Z = front, X = right.
"""
import math
import os

import numpy as np

from rig import Curve, affine, normalise_weights, smoothstep, spring_follow

NAME = 'Leapling'
HEIGHT = 0.67          # Crabling's height
FRAMES = 28
FRAMERATE = 40.0       # 28 / 40 = 0.7 s
LOOP_SECONDS = FRAMES / FRAMERATE

T_LIFT = 0.20          # front feet leave
T_OFF = 0.30           # hind feet leave (end of take-off)
T_LAND = 0.76          # hands touch
APEX = 0.19
CROUCH_Y = -0.06


def body_y(u):
    """Body height: crouch, accelerating take-off, ballistic flight, damped landing."""
    u = np.mod(np.asarray(u, np.float64), 1.0)
    out = np.empty_like(u)
    # take-off: constant acceleration from the crouch
    tk = (u >= T_LIFT) & (u < T_OFF)
    s = (u[tk] - T_LIFT) / (T_OFF - T_LIFT)
    y_off = CROUCH_Y + 0.10
    out[tk] = CROUCH_Y + (y_off - CROUCH_Y) * s * s
    # flight: parabola from take-off height to the ground
    fl = (u >= T_OFF) & (u < T_LAND)
    s = (u[fl] - T_OFF) / (T_LAND - T_OFF)
    out[fl] = y_off * (1 - s) + 4 * APEX * s * (1 - s)
    # landing and crouch: the impact is absorbed quickly, a small settle, then the crouch
    gr = ~(tk | fl)
    t = np.mod(u[gr] - T_LAND, 1.0)
    span = 1.0 - (T_LAND - T_LIFT)
    out[gr] = (CROUCH_Y * (1 - np.exp(-t / 0.035)) + 0.014 * np.sin(math.pi * np.clip(t / 0.22, 0, 1))
               - 0.01 * smoothstep(span - 0.12, span, t))
    return out


BODY_Z = Curve([(0.0, -0.07), (0.20, -0.09), (0.30, 0.03), (0.52, 0.09), (0.76, 0.10), (0.86, 0.03)])
BODY_PITCH = Curve([(0.0, -8.0), (0.18, -9.0), (0.25, -16.0), (0.31, -25.0), (0.40, -21.0), (0.52, -6.0),
                    (0.66, 11.0), (0.76, 17.0), (0.81, 15.0), (0.90, 1.0), (0.96, -6.0)])  # + = nose down
BODY_SY = Curve([(0.0, 0.95), (0.18, 0.93), (0.27, 1.04), (0.36, 1.02), (0.60, 1.0), (0.76, 1.0),
                 (0.80, 0.89), (0.88, 0.97)])
BODY_ROLL = Curve([(0.0, 0.0), (0.3, 1.5), (0.55, 0.0), (0.8, -1.0)])  # a little asymmetry so it isn't a machine

# ---------------------------------------------------------------- feet
FRONT_PLANT = Curve([(0.0, 1.0), (0.205, 1.0), (0.245, 0.0), (0.715, 0.0), (0.755, 1.0)], tension=0.4)
BACK_PLANT = Curve([(0.0, 1.0), (0.28, 1.0), (0.33, 0.0), (0.78, 0.0), (0.815, 1.0)], tension=0.4)
BACK_EXT = Curve([(0.0, 1.0), (0.31, 1.0), (0.46, 1.0), (0.72, 0.0), (0.80, 0.0), (0.90, 0.0)], tension=0.3)
FRONT_FOLD = Curve([(0.0, 0.0), (0.20, 0.0), (0.29, 1.0), (0.48, 1.0), (0.60, 0.0), (0.90, 0.0)], tension=0.3)
FRONT_REACH = Curve([(0.0, 0.0), (0.52, 0.0), (0.68, 1.0), (0.76, 1.0), (0.84, 0.0)], tension=0.3)
BACK_EXT_DIR = np.array([0.0, 0.10, -1.0])    # body space: straight back along the body line
BACK_EXT_K = 1.12                              # extended leg reach (legs stay solid: no big stretch)
SLIDE = 0.07                                   # planted feet slip back this far (each way) while on the ground


def back_slide(u):
    """Hind feet: slip back slowly while sitting, then fast during take-off as the body drives forward over them
    (that is what straightens the legs while the feet still push)."""
    u = np.mod(u, 1.0)
    t_on = 0.80
    sit = np.mod(u - t_on, 1.0) / np.mod(T_LIFT - t_on, 1.0)
    s = np.clip((u - T_LIFT) / (T_OFF - T_LIFT), 0, 1)
    return np.where((u >= T_LIFT) & (u < T_OFF + 0.05), -0.02 - 0.38 * s ** 1.5, SLIDE - (SLIDE + 0.02) * np.clip(sit, 0, 1))


def slide(u, t_on, t_off):
    """Planted-foot slip in root space: +SLIDE at touch-down, -SLIDE at lift-off (linear in time)."""
    span = np.mod(t_off - t_on, 1.0)
    t = np.mod(u - t_on, 1.0)
    return SLIDE - 2 * SLIDE * np.clip(t / span, 0, 1)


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


def leg_local(hip, foot_rest, foot_target, kmax=1.6):
    """Body-space 4x4 that turns and stretches the leg so its foot lands on foot_target."""
    r = foot_rest - hip
    t = foot_target - hip
    k = np.linalg.norm(t) / np.linalg.norm(r)
    k = float(np.clip(k, 0.9, kmax))
    M3 = rot_between(r, t) @ axis_scale(r, k)
    M = np.eye(4)
    M[:3, :3] = M3
    M[:3, 3] = hip - M3 @ hip
    return M


def soft_ground(y, band=0.02):
    """Anything pushed below the floor is squashed flat against it (soft, so it doesn't crease)."""
    return np.where(y > band, y, band * np.exp((y - band) / band))


SKIN = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', 'assets', 'source', 'leapling', 'Leapling_skin.npz')


def frame_rot(d_from, p_from, d_to, p_to):
    """Rotation taking the frame (direction, pole) to (direction', pole')."""
    def basis(d, p):
        d = d / np.linalg.norm(d)
        p = p - np.dot(p, d) * d
        p = p / np.linalg.norm(p)
        return np.stack([d, p, np.cross(d, p)], 1)
    return basis(d_to, p_to) @ basis(d_from, p_from).T


def about(pivot_from, R, pivot_to):
    """4x4: rotate by R about pivot_from, then move that pivot to pivot_to."""
    M = np.eye(4)
    M[:3, :3] = R
    M[:3, 3] = pivot_to - R @ pivot_from
    return M


def two_bone(root, mid, end, target, pole_hint):
    """Analytic two-bone IK with rigid bones. Returns the new mid position and the plane normal used."""
    l1 = np.linalg.norm(mid - root)
    l2 = np.linalg.norm(end - mid)
    t = target - root
    d = float(np.clip(np.linalg.norm(t), abs(l1 - l2) + 1e-4, (l1 + l2) * 0.999))
    u = t / np.linalg.norm(t)
    pn = pole_hint - np.dot(pole_hint, u) * u
    pn = pn / (np.linalg.norm(pn) + 1e-12)
    ca = (l1 * l1 + d * d - l2 * l2) / (2 * l1 * d)
    sa = math.sqrt(max(0.0, 1 - ca * ca))
    return root + l1 * (ca * u + sa * pn), root + u * d


def build(mesh, albedo):
    """Rig = the Meshy auto-rig of this very mesh (assets/source/leapling/Leapling_skin.npz, see import_skin.py):
    rigid thigh / shin / foot and upper arm / forearm / hand, posed by two-bone IK, so the legs fold and unfold
    instead of stretching."""
    p = mesh.pos.copy()
    m = classify(mesh, albedo)
    nF = FRAMES
    u = np.arange(nF) / nF

    sk = np.load(SKIN)
    assert np.abs(sk['positions'] - p).max() < 1e-3, 'skin does not match the mesh (vertex order)'
    groups = [str(g) for g in sk['groups']]
    W = sk['weights'].astype(np.float64)
    J = {str(n): sk['joint_pos'][i].astype(np.float64) for i, n in enumerate(sk['joint_names'])}
    gi = {g: i for i, g in enumerate(groups)}

    belly_w = mesh.smooth_field(m['belly'].astype(float), 3, 0.5) * smoothstep(0.45, 0.2, p[:, 1])

    def follow(arr, peak, stiffness, damping):
        a = np.asarray(arr, np.float64)
        a = a / (np.abs(a).max() + 1e-12)
        out = spring_follow(lambda x: np.interp(np.mod(x, 1.0) * nF, np.arange(nF + 1), np.append(a, a[0])),
                            frames=nF, loop_seconds=LOOP_SECONDS, stiffness=stiffness, damping=damping)
        return out / (np.abs(out).max() + 1e-12) * peak

    by = body_y(u)
    vy = (np.roll(by, -1) - np.roll(by, 1)) / 2
    acc = (np.roll(vy, -1) - np.roll(vy, 1)) / 2
    head_pitch = follow(acc, 6.0, 70, 6.0)  # the heavy head lags the body: nods down on landing, up on launch
    jig = np.zeros(nF)
    for t0, amp in ((T_LAND + 0.01, 1.0), (T_OFF - 0.01, -0.45)):
        dt = np.mod(u - t0, 1.0) * LOOP_SECONDS
        jig += amp * np.exp(-dt / 0.09) * np.sin(2 * math.pi * 9.0 * dt)
    jig *= 0.035

    center = np.array([0.0, 0.25, 0.0])
    body_bottom = np.array([[0.0, 0.04, -0.36, 1.0], [0.0, 0.04, 0.34, 1.0]])

    def body_at(x):
        sy = float(BODY_SY(x))
        sxz = 1 / math.sqrt(sy)

        def body(lift):
            return affine(center, t=(0, float(body_y(x)) + lift, BODY_Z(x)), r=(BODY_PITCH(x), 0, BODY_ROLL(x)),
                          s=(sxz, sy, sxz))
        B = body(0.0)
        low = (B @ body_bottom.T)[1].min()
        return body(-low) if low < 0.0 else B

    def to_body(x, world_pt):
        return (np.linalg.inv(body_at(x)) @ np.append(world_pt, 1.0))[:3]

    def ground_ankle(x, s, back):
        a = J[('ankle' if back else 'wrist') + f'{s:+d}']
        sl = back_slide(x) if back else slide(x, T_LAND, T_LIFT)
        return to_body(x, a + np.array([0, 0, sl]))

    def leg_targets(x, s, back):
        """Ankle / wrist target in body space and how flat the foot should stay (1 = flat on the ground)."""
        plant = float(np.clip((BACK_PLANT if back else FRONT_PLANT)(x), 0, 1))
        if back:
            hip, knee, ank = J[f'hip{s:+d}'], J[f'knee{s:+d}'], J[f'ankle{s:+d}']
            reach = np.linalg.norm(knee - hip) + np.linalg.norm(ank - knee)
            d = BACK_EXT_DIR + np.array([0.25 * s, 0, 0])
            ext = hip + d / np.linalg.norm(d) * reach * 0.97
            left = ground_ankle(T_OFF + 0.01, s, True)
            k = smoothstep(T_OFF, T_OFF + 0.10, x) if x >= T_OFF - 0.02 else 1.0
            e = float(np.clip(BACK_EXT(x), 0, 1))
            air = e * ((1 - k) * left + k * ext) + (1 - e) * (ank + np.array([0, 0.03, 0.0]))
        else:
            wr = J[f'wrist{s:+d}']
            fo = float(np.clip(FRONT_FOLD(x), 0, 1))
            re = float(np.clip(FRONT_REACH(x), 0, 1))
            air = wr + fo * np.array([0.02 * s, 0.10, -0.12]) + re * np.array([0, -0.02, 0.08])
        return plant * ground_ankle(x, s, back) + (1 - plant) * air, plant

    frames = np.zeros((nF, mesh.n, 3))
    for f in range(nF):
        x = u[f]
        B = body_at(x)
        Rb = B[:3, :3] / np.linalg.norm(B[:3, :3], axis=0)  # body rotation without squash
        mats = np.zeros((len(groups), 4, 4))
        mats[gi['body']] = B
        mats[gi['head']] = B @ affine(J['neck'], r=(head_pitch[f], 0, 0))
        for s in (-1, 1):
            for back in (True, False):
                if back:
                    r, mi, e, tip = J[f'hip{s:+d}'], J[f'knee{s:+d}'], J[f'ankle{s:+d}'], J[f'toe{s:+d}']
                    g1, g2, g3 = f'thigh{s:+d}', f'shin{s:+d}', f'foot{s:+d}'
                else:
                    r, mi, e, tip = J[f'shoulder{s:+d}'], J[f'elbow{s:+d}'], J[f'wrist{s:+d}'], J[f'finger{s:+d}']
                    g1, g2, g3 = f'upper{s:+d}', f'fore{s:+d}', f'hand{s:+d}'
                target, plant = leg_targets(x, s, back)
                rest_pole = mi - (r + e) / 2
                mid2, end2 = two_bone(r, mi, e, target, rest_pole)
                n_rest = np.cross(e - r, rest_pole)
                pole_new = mid2 - (r + end2) / 2
                R1 = frame_rot(mi - r, rest_pole, mid2 - r, pole_new)
                R2 = frame_rot(e - mi, rest_pole, end2 - mid2, pole_new)
                mats[gi[g1]] = B @ about(r, R1, r)
                mats[gi[g2]] = B @ about(mi, R2, mid2)
                # foot / hand: flat on the ground while planted (rest orientation in the world); in the air the
                # hind foot trails along the extended shin, then folds back to its rest pose before touch-down
                v = tip - e

                def blend(Ra, Rb, w):
                    if w >= 1.0:
                        return Ra
                    if w <= 0.0:
                        return Rb
                    return frame_rot(v, rest_pole, w * (Ra @ v) + (1 - w) * (Rb @ v), w * (Ra @ rest_pole) + (1 - w) * (Rb @ rest_pole))
                ext_w = float(np.clip(BACK_EXT(x), 0, 1)) if back else 0.0
                shin = (end2 - mid2) / np.linalg.norm(end2 - mid2)
                R_trail = rot_between(v, shin)        # toes point straight on from the shin, sole stays down-ish
                R_air = blend(R_trail, np.eye(3), ext_w)
                Rf = blend(Rb.T, R_air, plant)
                mats[gi[g3]] = B @ about(e, Rf, end2)
        rest = p.copy()
        rest[:, 1] += jig[f] * belly_w * -1.0
        rest[:, 2] += jig[f] * belly_w * 0.5
        rest[:, 0] += jig[f] * belly_w * np.sign(p[:, 0]) * 0.4
        h = np.concatenate([rest, np.ones((mesh.n, 1))], 1)
        per_bone = np.einsum('bij,vj->bvi', mats, h)[..., :3]
        out = np.einsum('vb,bvi->vi', W, per_bone)
        out[:, 1] = soft_ground(out[:, 1])
        frames[f] = out
    return frames, dict(weights=W, bones=groups, masks=m)
