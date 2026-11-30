"""Shellsnail move loop: a slow, heavy slither.

Read it as an animator's sheet. One loop = one stride (1.2 s):
  * a pedal wave runs from the tail to the head: each slice of the foot slides forward in turn, the foot bunches up
    and swells where the wave is, so a hump rolls forward along the body;
  * the shell is a heavy load on top: it rides the hump with a spring (lags, overshoots a little, settles), pitches
    back when the front lifts and rolls slightly from side to side;
  * the head leads: it is the last slice of the wave, so it surges forward late in the stride, lifts a little and
    nods down as it lands;
  * the eye stalks hang off the head with their own springs (base, then eyeball), so they sway after every head move;
    left and right are slightly out of step;
  * the tail tip wags gently, late.
Everything here is in Unity space: Y up, +Z = front (head), X = right.
"""
import math

import numpy as np

from rig import Curve, Rig, normalise_weights, smoothstep, spring_follow

NAME = 'Shellsnail'
HEIGHT = 2.12          # 1.3 x Snipjaw's 1.63 m
FRAMES = 48
FRAMERATE = 40.0       # 48 / 40 = 1.2 s loop
LOOP_SECONDS = FRAMES / FRAMERATE


def classify(mesh, albedo):
    """Per-vertex part masks from position + painted colour."""
    p = mesh.pos
    H, W, _ = albedo.shape
    col = albedo[np.clip(((1 - mesh.uv[:, 1]) * H).astype(int), 0, H - 1), np.clip((mesh.uv[:, 0] * W).astype(int), 0, W - 1)]
    sat = col.max(1) - col.min(1)
    cream = (sat < 0.25) & (col.mean(1) > 0.45)
    shell = cream & (p[:, 2] < 0.95) & (p[:, 1] > 0.45)
    # also anything clearly inside the shell's volume above the body
    inside = (p[:, 1] > 0.8) & (p[:, 2] < 0.8) & (p[:, 2] > -0.95)
    shell = shell | inside
    stalk = (p[:, 1] > 1.05) & (p[:, 2] > 0.9) & ~shell
    return dict(shell=shell.astype(float), stalk=stalk, col=col)


def build(mesh, albedo):
    p = mesh.pos.copy()
    masks = classify(mesh, albedo)
    z_tail, z_head = p[:, 2].min(), p[:, 2].max()
    L = z_head - z_tail
    nF = FRAMES
    u = np.arange(nF) / nF

    # ------------------------------------------------------------ the pedal wave (body field)
    LAG_HEAD = 0.55      # the head moves this much of a loop after the tail: the wave runs tail -> head
    A = 0.11             # forward slide of each slice of the foot (m)
    SWELL = 0.09         # how far the top of the foot rises where it bunches up (m)
    WIDEN = 0.06         # and how much wider it gets there (fraction)
    # one slice of the foot, relative to the root (which the game moves at a constant speed): it grips the ground
    # (drifts back slowly and evenly), then lets go and surges forward quickly with an ease in and out.
    SURGE = Curve([(0.0, -0.5), (0.08, -0.44), (0.32, 0.44), (0.40, 0.5), (0.7, 0.0)])

    def slide(z, uu):
        ph = (uu - LAG_HEAD * (z - z_tail) / L) % 1.0
        return A * SURGE(ph)

    def compression(z, uu):
        eps = 0.03
        return -(slide(z + eps, uu) - slide(z - eps, uu)) / (2 * eps)  # >0 where the foot bunches up

    zs = np.linspace(z_tail, z_head, 200)
    COMP_MAX = max(np.abs(compression(zs, x)).max() for x in u)

    def body_field(pts, uu):
        z = pts[:, 2]
        c = compression(z, uu) / COMP_MAX  # -1..1
        h = np.clip(pts[:, 1] / 0.6, 0, 1.3)  # the sole stays flat on the ground, the top of the foot swells
        out = pts.copy()
        out[:, 2] += slide(z, uu)
        out[:, 1] += SWELL * np.clip(c, -0.6, 1) * h
        out[:, 0] *= 1 + WIDEN * np.clip(c, -0.6, 1) * h
        return out

    # ------------------------------------------------------------ bones
    rig = Rig()
    rig.bone('root', (0, 0, 0))
    shell_pivot = np.array([0.0, 0.68, -0.05])
    rig.bone('shell', shell_pivot, 'root')
    head_pivot = np.array([0.0, 0.55, 0.95])
    rig.bone('head', head_pivot, 'root')
    stalk_base = {s: np.array([0.28 * s, 1.12, 1.30]) for s in (-1, 1)}
    eye_base = {s: np.array([0.30 * s, 1.52, 1.36]) for s in (-1, 1)}
    for s, nm in ((-1, 'L'), (1, 'R')):
        rig.bone(f'stalk.{nm}', stalk_base[s], 'head')
        rig.bone(f'eye.{nm}', eye_base[s], f'stalk.{nm}')
    tail_pivot = np.array([0.0, 0.2, -0.85])
    rig.bone('tail', tail_pivot, 'root')
    B = len(rig.bones)
    bi = rig.index

    # ------------------------------------------------------------ weights
    raw = np.zeros((mesh.n, B))
    shell_w = mesh.smooth_field(masks['shell'], iterations=2, amount=0.5)
    shell_w = smoothstep(0.25, 0.75, shell_w)
    body = 1 - shell_w
    raw[:, bi['shell']] = shell_w
    raw[:, bi['head']] = smoothstep(0.55, 1.05, p[:, 2]) * body
    raw[:, bi['tail']] = smoothstep(-0.8, -1.45, p[:, 2]) * body
    for s, nm in ((-1, 'L'), (1, 'R')):
        side = (p[:, 0] * s > 0.02).astype(float)
        st = masks['stalk'] * side
        raw[:, bi[f'stalk.{nm}']] = mesh.smooth_field(st * smoothstep(1.08, 1.32, p[:, 1]), 2, 0.4)
        raw[:, bi[f'eye.{nm}']] = st * smoothstep(1.42, 1.58, p[:, 1])
    # hierarchy order for normalise_weights: later columns take first
    W = normalise_weights(raw, root_index=bi['root'])

    # ------------------------------------------------------------ channels
    # Each secondary channel = a spring chasing a driver (lag + overshoot), rescaled so its peak is a chosen angle
    # or distance. The springs settle into the loop, so every channel is seamless.
    def at(z):  # body-field displacement of the slice at z (top of the foot), per frame
        pts = np.array([[0.0, 0.6, z]])
        return np.array([body_field(pts, x)[0] - pts[0] for x in u])

    def as_curve(arr):
        return lambda x: np.interp(np.mod(np.asarray(x), 1.0) * nF, np.arange(nF + 1), np.append(arr, arr[0]))

    def follow(driver, peak, stiffness, damping, lag=0.0):
        d = np.asarray(driver, np.float64)
        d = d / (np.abs(d).max() + 1e-12)
        out = spring_follow(lambda x: as_curve(d)(x - lag), frames=nF, loop_seconds=LOOP_SECONDS,
                            stiffness=stiffness, damping=damping)
        return out / (np.abs(out).max() + 1e-12) * peak

    def deriv(arr):
        return (np.roll(arr, -1) - np.roll(arr, 1)) / 2

    shell_drive = at(shell_pivot[2])
    head_drive = at(head_pivot[2])
    slope = at(0.55)[:, 1] - at(-0.65)[:, 1]   # >0 when the hump is under the front of the shell
    ROLL = Curve([(0.0, 0.0), (0.25, 1.0), (0.5, 0.0), (0.75, -1.0)])
    roll_d = ROLL(u)

    # the shell: a heavy load, so soft springs (late, a little overshoot)
    shell_y = follow(shell_drive[:, 1], 0.06, 30, 5.0)
    shell_z = follow(shell_drive[:, 2], 0.06, 24, 5.0)
    shell_pitch = follow(-slope, 4.0, 22, 4.0)          # front lifts -> nose up (negative X rotation)
    shell_roll = follow(roll_d, 3.0, 18, 3.0)
    shell_yaw = follow(ROLL(u - 0.12), 1.2, 18, 3.5)

    # the head rides its slice; it lifts and tips up while it surges, then nods down as it stops
    head_vel = deriv(head_drive[:, 2])
    head_lift = follow(np.clip(head_vel, 0, None), 0.05, 50, 8.0)
    head_pitch = follow(-head_vel, 6.0, 38, 5.0)

    # eye stalks: left behind when the head surges, swing through when it stops; eyeballs lag the stalks
    head_acc = deriv(head_vel)
    stalk = {}
    for s, nm, off in ((-1, 'L', 0.0), (1, 'R', 0.05)):
        pitch = follow(-head_acc, 12.0, 30, 3.2, lag=off)
        sway = follow(ROLL(u - 0.15 - off) * s, 7.0, 20, 2.8)
        eye_p = follow(pitch, 8.0, 40, 3.5)
        eye_s = follow(sway, 5.0, 40, 3.5)
        stalk[nm] = (pitch, sway, eye_p, eye_s)

    TAIL = Curve([(0.0, 0.0), (0.3, 1.0), (0.55, 0.0), (0.8, -1.0)])
    tail_yaw = follow(TAIL(u - 0.35), 3.0, 18, 3.0)
    channels = dict(shell_y=shell_y, shell_z=shell_z, shell_pitch=shell_pitch, shell_roll=shell_roll,
                    head_lift=head_lift, head_pitch=head_pitch, stalk_L_pitch=stalk['L'][0], eye_L_pitch=stalk['L'][2],
                    tail_yaw=tail_yaw)

    # ------------------------------------------------------------ pose every frame
    frames = np.zeros((nF, mesh.n, 3))
    for f in range(nF):
        pose = {
            'shell': dict(t=(0, shell_y[f], shell_z[f]), r=(shell_pitch[f], shell_yaw[f], shell_roll[f])),
            'head': dict(t=(0, head_drive[f, 1] + head_lift[f], head_drive[f, 2]), r=(head_pitch[f], 0, 0)),
            'tail': dict(t=(0, 0, 0), r=(0, tail_yaw[f], 0)),
        }
        for nm in ('L', 'R'):
            pitch, sway, eye_p, eye_s = stalk[nm]
            pose[f'stalk.{nm}'] = dict(r=(pitch[f], 0, sway[f]))
            pose[f'eye.{nm}'] = dict(r=(eye_p[f], 0, eye_s[f]))
        # the root "bone" is the body field itself; every other bone is rigid
        mats = np.stack(rig.world(pose))
        h = np.concatenate([p, np.ones((mesh.n, 1))], 1)
        per_bone = np.einsum('bij,vj->bvi', mats, h)[..., :3]
        per_bone[bi['root']] = body_field(p, u[f])
        # the tail rides the field too, then yaws about its pivot
        tail_field = body_field(p, u[f])
        tail_pivot_now = body_field(tail_pivot[None], u[f])[0]
        per_bone[bi['tail']] = (tail_field - tail_pivot_now) @ np.array(
            [[math.cos(math.radians(tail_yaw[f])), 0, -math.sin(math.radians(tail_yaw[f]))],
             [0, 1, 0],
             [math.sin(math.radians(tail_yaw[f])), 0, math.cos(math.radians(tail_yaw[f]))]]) + tail_pivot_now
        out = np.einsum('vb,bvi->vi', W, per_bone)
        # the sole is pressed flat on the floor, never through it
        out[:, 1] = np.where(out[:, 1] > 0.02, out[:, 1], 0.02 * np.exp((out[:, 1] - 0.02) / 0.02))
        frames[f] = out
    return frames, dict(weights=W, bones=[b[0] for b in rig.bones], masks=masks, channels=channels)
