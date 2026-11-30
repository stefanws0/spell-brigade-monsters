"""Contact sheet + GIF + in-game-size thumbnail from vat_review.py renders.

python tools/review_sheet.py <render_dir> <name> <docs_review_dir>
"""
import os
import sys

from PIL import Image, ImageDraw

rd, name, out = sys.argv[1], sys.argv[2], sys.argv[3]
d = os.path.join(rd, name)
views = ['side', 'q34', 'game']
n = len([f for f in os.listdir(d) if f.startswith('side_')])
fr = float(open(os.path.join(d, 'framerate.txt')).read())
BG = (52, 62, 50)


def load(view, f, size):
    im = Image.open(os.path.join(d, f'{view}_{f:03d}.png')).convert('RGBA')
    bg = Image.new('RGBA', im.size, BG + (255,))
    bg.alpha_composite(im)
    return bg.convert('RGB').resize((size, size), Image.LANCZOS)


# contact sheet: every frame, one band per view
cols = 12
cell = 150
rows_per_view = (n + cols - 1) // cols
label_h = 22
W = cols * cell
H = len(views) * (rows_per_view * cell + label_h) + 30
sheet = Image.new('RGB', (W, H), (30, 30, 30))
dr = ImageDraw.Draw(sheet)
dr.text((6, 8), f'{name}: {n} frames @ {fr:g} fps = {n / fr:.2f} s loop (decoded from the VAT exactly as the game shader does)', fill=(255, 255, 255))
y = 30
for v in views:
    dr.text((6, y + 4), {'side': 'side', 'q34': 'front 3/4', 'game': 'game camera'}[v], fill=(255, 230, 120))
    y += label_h
    for f in range(n):
        x0, y0 = (f % cols) * cell, y + (f // cols) * cell
        sheet.paste(load(v, f, cell), (x0, y0))
        dr.text((x0 + 4, y0 + 2), str(f), fill=(255, 255, 255))
    y += rows_per_view * cell
os.makedirs(out, exist_ok=True)
sheet.save(os.path.join(out, f'{name}_frames.png'), optimize=True)

# GIF: side + game camera, real speed, three loops worth is just the loop repeated by the viewer
gif = []
for f in range(n):
    a, b = load('side', f, 320), load('game', f, 320)
    im = Image.new('RGB', (640, 320))
    im.paste(a, (0, 0))
    im.paste(b, (320, 0))
    gif.append(im)
ms = int(round(1000 / fr))
gif[0].save(os.path.join(out, f'{name}_loop.gif'), save_all=True, append_images=gif[1:], duration=ms, loop=0, optimize=False)

# in-game-size thumbnail strip: game camera at about the size the mob covers on a 1080p screen
thumb = [load('game', f, 96) for f in range(0, n, max(1, n // 8))]
strip = Image.new('RGB', (96 * len(thumb), 96))
for i, t in enumerate(thumb):
    strip.paste(t, (i * 96, 0))
strip.save(os.path.join(out, f'{name}_ingame_size.png'))
print('wrote', name)
