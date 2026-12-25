"""Puts pictures of the island on a plain backdrop for the readme, website and wiki.
usage: python crop.py PREVIEWS_DIR docs/img   (PREVIEWS_DIR: the 'previews' branch, drawn by DropDeck itself in every build)"""
import sys, os
from PIL import Image, ImageDraw, ImageFilter, ImageChops
src, dst = sys.argv[1], sys.argv[2]
BG = (197, 201, 214)

def cut(name):
    """the island without the flat color behind it"""
    im = Image.open(os.path.join(src, name + '.png')).convert('RGB')
    bg = im.getpixel((0, im.height - 1))
    diff = ImageChops.difference(im, Image.new('RGB', im.size, bg)).convert('L')
    outside = diff.point(lambda v: 255 if v < 10 else 0)
    for x, y in ((0, 0), (im.width - 1, 0), (0, im.height - 1), (im.width - 1, im.height - 1)):
        if outside.getpixel((x, y)) == 255: ImageDraw.floodfill(outside, (x, y), 128)
    out = outside.point(lambda v: 255 if v == 128 else 0)
    edge = out.filter(ImageFilter.MaxFilter(5))          # the antialiased rim next to the outside
    span = max(1, max(abs(c - 8) for c in bg))
    soft = diff.point(lambda v: min(255, int(v * 255 / 190)))
    alpha = Image.composite(soft, Image.new('L', im.size, 255), edge)
    alpha = Image.composite(Image.new('L', im.size, 0), alpha, out)
    dark = Image.composite(Image.new('RGB', im.size, (10, 10, 12)), im, ImageChops.multiply(edge, soft.point(lambda v: 255 if v < 250 else 0)))
    dark.putalpha(alpha)
    return dark

def backdrop(w, h):
    s = Image.new('RGB', (64, 64)); p = s.load()
    for y in range(64):
        for x in range(64):
            t = (x * .55 + y * .45) / 63
            a, b, c = (221, 228, 248), (190, 203, 240), (203, 190, 232)
            q = t * 2
            u, v, k = (a, b, q) if q < 1 else (b, c, q - 1)
            p[x, y] = tuple(int(u[i] + (v[i] - u[i]) * k) for i in range(3))
    return s.resize((w, h), Image.BICUBIC).convert('RGBA')

def place(name, size, parts, radius=28):
    w, h = size; bg = backdrop(w, h)
    for im, x, y in parts:
        sh = Image.new('RGBA', (w, h), (0, 0, 0, 0)); sh.paste((30, 34, 70, 90), (x, y + 14), im.getchannel('A')); bg.alpha_composite(sh.filter(ImageFilter.GaussianBlur(22)))
        bg.alpha_composite(im, (x, y))
    m = Image.new('L', (w * 2, h * 2), 0); ImageDraw.Draw(m).rounded_rectangle((0, 0, w * 2 - 1, h * 2 - 1), radius * 2, fill=255)
    bg.putalpha(m.resize((w, h), Image.LANCZOS)); bg.save(os.path.join(dst, name + '.webp'), quality=90, method=6)
    print(name, bg.size, os.path.getsize(os.path.join(dst, name + '.webp')))

mid = lambda w, im: (w - im.width) // 2
t = cut('7-clipopen'); place('tiles', (1440, 860), [(t, mid(1440, t), 36)])
t.crop(t.getchannel('A').getbbox()).save(os.path.join(dst, 'hero.webp'), quality=90, method=6)   # for the website, which has its own backdrop
c, d, k = cut('1-idle-clock'), cut('4-drag'), cut('6-clip')
place('closed', (1000, 620), [(c, mid(1000, c), 70), (k, mid(1000, k), 230), (d, mid(1000, d), 406)])
m = cut('9c-peek-timer-setup'); place('timer', (1120, 1400), [(m, mid(1120, m), 40)])
n = cut('11c-notch-menu')
box = n.getchannel('A').getbbox(); n = n.crop(box); place('notch', (1120, 694), [(n, mid(1120, n), 0)])
for a, b, h in (('general', 'settings', 1650), ('clipboard-history', 'history', 1150)):
    im = Image.open(os.path.join(src, 'settings-%s.png' % a)).convert('RGBA').crop((0, 0, 1380, h))
    r = Image.new('L', (im.width * 2, im.height * 2), 0); ImageDraw.Draw(r).rounded_rectangle((0, 0, im.width * 2 - 1, im.height * 2 - 1), 40, fill=255)
    im.putalpha(r.resize(im.size, Image.LANCZOS)); im.save(os.path.join(dst, b + '.webp'), quality=88, method=6); print(b, im.size)
