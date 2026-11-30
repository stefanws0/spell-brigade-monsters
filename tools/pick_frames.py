"""Quick look: chosen frames of one view side by side (optionally an onion-skin overlay of all of them).
python tools/pick_frames.py <render_dir> <name> <view> <out.png> <f1,f2,...> [onion]"""
import sys
from PIL import Image, ImageChops
rd, name, view, out, fr = sys.argv[1:6]
fr = [int(x) for x in fr.split(',')]
ims = []
for f in fr:
    im = Image.open(f'{rd}/{name}/{view}_{f:03d}.png').convert('RGBA')
    bg = Image.new('RGBA', im.size, (52, 62, 50, 255)); bg.alpha_composite(im); ims.append(bg.convert('RGB'))
w, h = ims[0].size
sheet = Image.new('RGB', (w * len(ims), h))
for i, im in enumerate(ims): sheet.paste(im, (i * w, 0))
if len(sys.argv) > 6:
    on = ims[0]
    for im in ims[1:]: on = ImageChops.blend(on, im, 1.0 / (ims.index(im) + 1))
    big = Image.new('RGB', (sheet.width + w, h)); big.paste(sheet, (0, 0)); big.paste(on, (sheet.width, 0)); sheet = big
sheet.save(out)
