"""VAT encoding in the exact format of the game's "Shader Graphs/BakedVertexAnimation_Lit" (decoded from Crabling,
see docs/vat-format.md):

    texture RGB24, linear (not sRGB), width = vertex count, height = frame count, bilinear, wrap repeat
    texel (x = vertex index, y = frame; row 0 = frame 0) = (pos - _BakedAnimationCenter) / _BakedAnimationScale * 0.5 + 0.5
    R, G, B = Unity x, y, z (object space)
    _BakedAnimationCenter = (min + max) / 2 over all frames, _BakedAnimationScale = (max - min) / 2
    the loop wraps from the last row to row 0 (no duplicated end frame)

and the mod's mesh file (.sbm), read by Core/SbmFile.cs:

    "SBM1" | int32 version (1) | int32 V | int32 I | int32 frames | float32 framerate
    | float32[3] center | float32[3] scale
    | float32[3*V] positions (frame 0) | float32[3*V] normals | float32[2*V] uv | int32[I] indices (Unity winding)
    | uint8[3*V*frames] VAT texels, row-major from row 0
"""
import struct

import numpy as np

MAGIC = b'SBM1'
VERSION = 1


def encode(frames):
    """frames (F,V,3) -> (texels uint8 (F,V,3), center (3,), scale (3,))"""
    flat = frames.reshape(-1, 3)
    mn, mx = flat.min(0), flat.max(0)
    center = (mn + mx) / 2
    scale = np.maximum((mx - mn) / 2, 1e-5)
    tex = np.clip(np.round(((frames - center) / scale * 0.5 + 0.5) * 255), 0, 255).astype(np.uint8)
    return tex, center.astype(np.float32), scale.astype(np.float32)


def decode(tex, center, scale):
    return center + (tex.astype(np.float32) / 255.0 * 2 - 1) * scale


def write_sbm(path, frames, normals, uv, tris, framerate):
    tex, center, scale = encode(frames)
    F, V, _ = frames.shape
    idx = tris.reshape(-1).astype(np.int32)
    with open(path, 'wb') as f:
        f.write(MAGIC)
        f.write(struct.pack('<iiiif', VERSION, V, len(idx), F, framerate))
        f.write(struct.pack('<3f', *center))
        f.write(struct.pack('<3f', *scale))
        f.write(decode(tex[0], center, scale).astype('<f4').tobytes())
        f.write(normals.astype('<f4').tobytes())
        f.write(uv.astype('<f4').tobytes())
        f.write(idx.astype('<i4').tobytes())
        f.write(tex.tobytes())
    return tex, center, scale


def read_sbm(path):
    b = open(path, 'rb').read()
    assert b[:4] == MAGIC, 'not an SBM1 file'
    ver, V, I, F, fr = struct.unpack_from('<iiiif', b, 4)
    o = 24
    center = np.frombuffer(b, '<f4', 3, o); o += 12
    scale = np.frombuffer(b, '<f4', 3, o); o += 12
    pos = np.frombuffer(b, '<f4', 3 * V, o).reshape(V, 3); o += 12 * V
    nrm = np.frombuffer(b, '<f4', 3 * V, o).reshape(V, 3); o += 12 * V
    uv = np.frombuffer(b, '<f4', 2 * V, o).reshape(V, 2); o += 8 * V
    idx = np.frombuffer(b, '<i4', I, o); o += 4 * I
    tex = np.frombuffer(b, np.uint8, 3 * V * F, o).reshape(F, V, 3); o += 3 * V * F
    assert o == len(b), f'trailing bytes: {len(b) - o}'
    return dict(version=ver, framerate=fr, center=center, scale=scale, pos=pos, normals=nrm, uv=uv,
                tris=idx.reshape(-1, 3), tex=tex)
