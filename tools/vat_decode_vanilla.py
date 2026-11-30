"""Decode a vanilla Spell Brigade VAT texture against its mesh (both as AssetRipper YAML dumps) to learn the encoding.

Usage: python tools/vat_decode_vanilla.py research/y_<mesh>.yaml research/y_<tex>.yaml research/<mat>.yaml
"""
import re
import sys

import numpy as np


def hexfield(text, key):
    m = re.search(rf'^\s*{key}: ([0-9a-f]*)$', text, re.M)
    return bytes.fromhex(m.group(1))


def mesh_from_yaml(path):
    t = open(path, encoding='utf-8').read()
    vd = t[t.index('m_VertexData:'):]
    n = int(re.search(r'm_VertexCount: (\d+)', vd).group(1))
    chans = re.findall(r'- stream: (\d+)\n\s+offset: (\d+)\n\s+format: (\d+)\n\s+dimension: (\d+)', vd)
    chans = [tuple(map(int, c)) for c in chans]
    data = hexfield(vd, '_typelessdata')
    # stream strides
    strides = {}
    for s, o, f, d in chans:
        if d == 0:
            continue
        size = {0: 4, 1: 2, 10: 4, 11: 4, 2: 1}.get(f, 4)
        strides[s] = max(strides.get(s, 0), o + size * d)
    starts, off = {}, 0
    for s in sorted(strides):
        starts[s] = off
        off += strides[s] * n
        off = (off + 15) // 16 * 16
    def channel(i):
        s, o, f, d = chans[i]
        arr = np.zeros((n, d), np.float32)
        dt, size = (np.float16, 2) if f == 1 else (np.float32, 4)  # format 1 = half floats (Snipjaw's UVs)
        for v in range(n):
            b = starts[s] + v * strides[s] + o
            arr[v] = np.frombuffer(data[b:b + size * d], dt)
        return arr
    pos = channel(0)
    uv = channel(4)
    ib = hexfield(t, 'm_IndexBuffer')
    idx = np.frombuffer(ib, np.uint16)
    return pos, uv, idx


def vat_from_yaml(path):
    t = open(path, encoding='utf-8').read()
    w = int(re.search(r'm_Width: (\d+)', t).group(1))
    h = int(re.search(r'm_Height: (\d+)', t).group(1))
    fmt = int(re.search(r'm_TextureFormat: (\d+)', t).group(1))
    data = hexfield(t, '_typelessdata')
    assert fmt == 3, f'expected RGB24, got {fmt}'
    return np.frombuffer(data[:w * h * 3], np.uint8).reshape(h, w, 3).astype(np.float32) / 255.0


def mat_vec(path, key):
    t = open(path, encoding='utf-8').read()
    m = re.search(rf'{key}: {{r: ([-\d.eE]+), g: ([-\d.eE]+), b: ([-\d.eE]+)', t)
    return np.array([float(x) for x in m.groups()], np.float32)


if __name__ == '__main__':
    pos, uv, idx = mesh_from_yaml(sys.argv[1])
    vat = vat_from_yaml(sys.argv[2])
    c = mat_vec(sys.argv[3], '_BakedAnimationCenter')
    s = mat_vec(sys.argv[3], '_BakedAnimationScale')
    print('verts', len(pos), 'tris', len(idx) // 3, 'vat', vat.shape, 'center', c, 'scale', s)
    print('mesh min', pos.min(0), 'max', pos.max(0))
    print('vat raw min', vat.reshape(-1, 3).min(0), 'max', vat.reshape(-1, 3).max(0))
    for name, dec in [
        ('c+(p-.5)*2s', lambda p: c + (p - 0.5) * 2 * s),
        ('c+(p-.5)*s', lambda p: c + (p - 0.5) * s),
        ('c+p*s', lambda p: c + p * s),
        ('(p*2-1)*s+c', lambda p: (p * 2 - 1) * s + c),
    ]:
        for row in (0, vat.shape[0] - 1):
            f = dec(vat[row])
            err = np.abs(f - pos).mean(0)
            print(f'{name:14s} row {row:2d}: mean abs err per axis {err}, maxerr {np.abs(f - pos).max():.4f}')
    # per-frame error vs rest pose for the best one, and swizzles
    dec = lambda p: c + (p - 0.5) * 2 * s
    errs = [np.abs(dec(vat[r]) - pos).mean() for r in range(vat.shape[0])]
    print('per-row err (2s):', np.round(errs, 4))
    for perm in ([0, 1, 2], [0, 2, 1], [2, 1, 0]):
        for sign in ([1, 1, 1], [-1, 1, 1], [1, 1, -1]):
            f = dec(vat[0])[:, perm] * sign
            print(perm, sign, np.abs(f - pos).mean().round(4))
    # frame-to-frame motion
    d = np.abs(np.diff(vat, axis=0)).mean((1, 2))
    print('frame diffs', np.round(d, 4), 'wrap', np.abs(vat[0] - vat[-1]).mean().round(4))
