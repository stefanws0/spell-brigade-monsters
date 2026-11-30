"""Bake the move loops into the mod's assets.

    python tools/anim/bake.py [Shellsnail|Leapling ...]

Writes assets/<Name>.sbm (mesh + VAT, read by the mod), assets/<Name>.png (albedo, 1024),
assets/<Name>_vat.png (the same VAT as an image, for eyes and diffs) and research/vanilla_*.sbm (comparison only).
"""
import os
import sys

import numpy as np
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
sys.path.insert(0, os.path.join(HERE, '..'))
ROOT = os.path.abspath(os.path.join(HERE, '..', '..'))

import vat  # noqa: E402
from meshio import load_obj  # noqa: E402

CREATURES = {
    'Shellsnail': 'shellsnail',
    'Leapling': 'leapling',
    'Urchin': 'urchin',
    'Sporecap': 'sporecap',
}


def bake(name):
    mod = __import__(name.lower())
    src = os.path.join(ROOT, 'assets', 'source', CREATURES[name])
    mesh = load_obj(os.path.join(src, f'{name}.obj'))
    mesh.normalise(mod.HEIGHT)
    img = Image.open(os.path.join(src, f'{name}.png')).convert('RGB')
    albedo = np.asarray(img).astype(np.float64) / 255.0
    frames, info = mod.build(mesh, albedo)
    assert np.isfinite(frames).all()
    out = os.path.join(ROOT, 'assets')
    normals = mesh.normals(frames[0])
    tex, c, s = vat.write_sbm(os.path.join(out, f'{name}.sbm'), frames, normals, mesh.uv, mesh.tris, mod.FRAMERATE)
    # image rows: PNG row 0 is the top; put frame 0 at the bottom like Unity's texture origin
    Image.fromarray(tex[::-1]).save(os.path.join(out, f'{name}_vat.png'))
    img.resize((1024, 1024), Image.LANCZOS).save(os.path.join(out, f'{name}.png'), optimize=True)
    write_extra_maps(img, out, name)
    err = np.abs(vat.decode(tex, c, s) - frames).max()
    loop_jump = np.abs(frames[0] - frames[-1]).max()
    step = np.abs(np.diff(frames, axis=0)).max()
    print(f'{name}: {mesh.n} verts, {len(mesh.tris)} tris, {len(frames)} frames @ {mod.FRAMERATE} fps; '
          f'center {np.round(c, 3)} scale {np.round(s, 3)}; quantisation err {err * 1000:.1f} mm; '
          f'max per-frame move {step * 1000:.0f} mm, last->first {loop_jump * 1000:.0f} mm')
    np.save(os.path.join(ROOT, 'research', f'{name}_weights.npy'), info['weights'])
    for clip in getattr(mod, 'CLIPS', []):
        cf, _ = mod.build(mesh, albedo, clip)
        assert np.isfinite(cf).all()
        ctex, cc, cs = vat.write_sbm(os.path.join(out, f'{clip.name}.sbm'), cf, normals, mesh.uv, mesh.tris, mod.FRAMERATE)
        seam = np.abs(cf[0] - frames[0]).max()
        print(f'  clip {clip.name}: {len(cf)} frames; first frame vs main clip frame 0: {seam * 1000:.0f} mm; '
              f'last->first {np.abs(cf[0] - cf[-1]).max() * 1000:.0f} mm; max per-frame move {np.abs(np.diff(cf, axis=0)).max() * 1000:.0f} mm')
        np.save(os.path.join(ROOT, 'research', f'{clip.name}_frames.npy'), cf.astype(np.float32))


def write_extra_maps(img, out, name, size=512):
    """The other three maps the game's mob material uses, made the way the vanilla ones look (see crabling_*):
    _EmissionMap = only the yellow eyes glow; _DarkColor = the body re-tinted violet (Dark corruption);
    _DarkEmmision = the eyes glow violet."""
    a = np.asarray(img.resize((size, size), Image.LANCZOS)).astype(np.float64) / 255.0
    r, g, b = a[..., 0], a[..., 1], a[..., 2]
    yellow = np.clip((np.minimum(r, g) - b - 0.25) * 4, 0, 1) * (r > 0.55)
    from PIL import ImageFilter
    ym = np.asarray(Image.fromarray((yellow * 255).astype(np.uint8)).filter(ImageFilter.GaussianBlur(2))) / 255.0
    em = a * ym[..., None] * 0.9
    lum = 0.3 * r + 0.55 * g + 0.15 * b
    violet = np.stack([0.55 * lum + 0.12, 0.32 * lum + 0.05, 0.85 * lum + 0.2], -1)
    dark = violet * (1 - ym[..., None]) + np.array([0.35, 0.15, 0.75]) * ym[..., None]
    dark_em = np.array([0.55, 0.25, 1.0]) * ym[..., None] * 0.9
    for suffix, arr in (('em', em), ('dark', dark), ('dark_em', dark_em)):
        Image.fromarray(np.clip(arr * 255, 0, 255).astype(np.uint8)).save(os.path.join(out, f'{name}_{suffix}.png'), optimize=True)


def export_vanilla():
    from vat_decode_vanilla import mesh_from_yaml, vat_from_yaml, mat_vec
    r = os.path.join(ROOT, 'research')
    for name, m, t, mat in [('Crabling', 'y_5229.yaml', 'y_4276.yaml', 'crabling_mat.yaml'),
                            ('Snipjaw', 'y_5214.yaml', 'y_4030.yaml', 'y_300.yaml')]:
        pos, uv, idx = mesh_from_yaml(os.path.join(r, m))
        tex = vat_from_yaml(os.path.join(r, t))
        c, s = mat_vec(os.path.join(r, mat), '_BakedAnimationCenter'), mat_vec(os.path.join(r, mat), '_BakedAnimationScale')
        frames = vat.decode((tex * 255).round().astype(np.uint8), c, s)
        vat.write_sbm(os.path.join(r, f'vanilla_{name}.sbm'), frames, np.zeros_like(pos), uv, idx.reshape(-1, 3), 60.0)


if __name__ == '__main__':
    names = sys.argv[1:] or list(CREATURES)
    for n in names:
        if n == 'vanilla':
            export_vanilla()
        else:
            bake(n)
