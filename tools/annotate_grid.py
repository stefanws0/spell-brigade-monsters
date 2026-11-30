"""Draw a labelled metric grid over analyse.py renders. python tools/annotate_grid.py <dir> <name> <step>"""
import json
import sys

from PIL import Image, ImageDraw

d, name, step = sys.argv[1], sys.argv[2], float(sys.argv[3])
meta = json.load(open(f'{d}/{name}_meta.json'))
c, ortho, res = meta['center'], meta['ortho'], meta['res']
# view -> (horizontal axis index, vertical axis index, horizontal sign)
axes = {'side': (1, 2), 'front': (0, 2), 'top': (0, 1)}
names = 'XYZ'
for view, (ha, va) in axes.items():
    im = Image.open(f'{d}/{name}_{view}.png').convert('RGBA')
    bg = Image.new('RGBA', im.size, (40, 44, 48, 255))
    bg.alpha_composite(im)
    dr = ImageDraw.Draw(bg)
    def to_px(h, v):
        return ((h - c[ha]) / ortho + 0.5) * res, (0.5 - (v - c[va]) / ortho) * res
    k = -40
    while k <= 40:
        val = k * step
        x, _ = to_px(val, 0)
        _, y = to_px(0, val)
        col = (255, 255, 0, 160) if k == 0 else (200, 200, 200, 70)
        if 0 <= x < res:
            dr.line([(x, 0), (x, res)], fill=col)
            dr.text((x + 2, 2), f'{names[ha]}{val:+.2f}', fill=(255, 255, 255, 255))
        if 0 <= y < res:
            dr.line([(0, y), (res, y)], fill=col)
            dr.text((2, y + 2), f'{names[va]}{val:+.2f}', fill=(255, 255, 255, 255))
        k += 1
    bg.convert('RGB').save(f'{d}/{name}_{view}_grid.png')
