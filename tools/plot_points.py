"""Debug: scatter a mesh's vertices in 3 orthographic views, coloured by a mask dict. Used to tune weight regions."""
import numpy as np
from PIL import Image, ImageDraw
def plot(pos, masks, out, scale=500):
    cols = [(255,80,80),(80,200,255),(255,220,60),(120,255,120),(255,120,255),(255,160,40)]
    views = [('side (Z right, Y up)', 2, 1), ('front (X right, Y up)', 0, 1), ('top (X right, Z up)', 0, 2)]
    W = 520
    img = Image.new('RGB', (W * 3, W + 40), (25, 25, 25)); d = ImageDraw.Draw(img)
    c = (pos.min(0) + pos.max(0)) / 2; s = (W - 40) / (pos.max(0) - pos.min(0)).max()
    for vi, (title, a, b) in enumerate(views):
        ox = vi * W; d.text((ox + 5, 5), title, fill=(255,255,255))
        for k in range(-10, 11):
            for ax, horiz in ((a, True), (b, False)):
                v = k * 0.1; px = (v - c[ax]) * s
                if horiz: x = ox + W/2 + px; d.line([(x, 20), (x, W+20)], fill=(50,50,50)); d.text((x+1, W+22), f'{v:.1f}', fill=(120,120,120))
                else: y = 20 + W/2 - px; d.line([(ox, y), (ox+W, y)], fill=(50,50,50)); d.text((ox+1, y), f'{v:.1f}', fill=(120,120,120))
        order = np.argsort(pos[:, 3 - a - b] * (1 if vi != 1 else -1))
        for i in order:
            x = ox + W/2 + (pos[i, a] - c[a]) * s; y = 20 + W/2 - (pos[i, b] - c[b]) * s
            col = (110,110,110)
            for k, (n, m) in enumerate(masks.items()):
                if m[i] > 0.5: col = cols[k % len(cols)]
            d.ellipse([x-1.5, y-1.5, x+1.5, y+1.5], fill=col)
    y = 5
    for k, n in enumerate(masks): d.text((W*3 - 200, y), n, fill=cols[k % len(cols)]); y += 12
    img.save(out)
