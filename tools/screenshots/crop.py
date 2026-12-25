"""Crops the pictures for the readme, website and wiki.
usage: python crop.py SHOTS_DIR PREVIEWS_DIR docs/img
SHOTS_DIR: the 'screenshots' branch (shots.py, a real desktop). PREVIEWS_DIR: the 'previews' branch (Control Center pages, drawn in every build)"""
import sys, os
from PIL import Image, ImageDraw, ImageFilter, ImageChops
src, pages, dst = sys.argv[1:4]
BG = (197, 201, 214)

def cut(name, box=(360, 0, 1560, 1000)):
    """the island without the flat color behind it"""
    im = Image.open(os.path.join(src, name + '.png')).convert('RGB').crop(box)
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
    return dark.crop(alpha.getbbox())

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
t = cut('flat-copied-open'); place('tiles', (1440, t.height + 92), [(t, mid(1440, t), 40)])
t.save(os.path.join(dst, 'hero.webp'), quality=90, method=6)   # for the website, which has its own backdrop
pills = [cut(n, (360, 0, 1560, 160)) for n in ('flat-idle', 'music-idle', 'flat-copied', 'flat-drag-pill')]
y, parts = 60, []
for p in pills: parts.append((p, mid(1000, p), y)); y += p.height + 56
place('closed', (1000, y + 4), parts)
n = cut('flat-notch-menu', (360, 0, 1560, 500)); place('notch', (1120, 683), [(n, mid(1120, n), 0)])
a, b = cut('flat-toggle-off', (360, 0, 1560, 500)), cut('flat-toggle-on', (360, 0, 1560, 500))
place('toggle', (1120, a.height + b.height + 130), [(a, mid(1120, a), 40), (b, mid(1120, b), a.height + 84)])
h = cut('flat-history', (1240, 240, 1740, 760)); place('history', (760, h.height + 90), [(h, mid(760, h), 40)])

def corners(im, r):
    m = Image.new('L', (im.width * 2, im.height * 2), 0); ImageDraw.Draw(m).rounded_rectangle((0, 0, im.width * 2 - 1, im.height * 2 - 1), r * 2, fill=255)
    im = im.convert('RGBA'); im.putalpha(m.resize(im.size, Image.LANCZOS)); return im
def save(im, name, r=28): corners(im, r).save(os.path.join(dst, name + '.webp'), quality=90, method=6); print(name, im.size)
shot = lambda n, box: Image.open(os.path.join(src, n + '.png')).convert('RGB').crop(box)
save(shot('drag-open', (400, 0, 1520, 1010)), 'drag')
save(shot('drag-convert', (400, 0, 1520, 1010)), 'convert')
d = cut('flat-copied-download'); place('download', (1440, d.height + 92), [(d, mid(1440, d), 40)])
save(shot('toggles-page', (360, 200, 1560, 1020)), 'toggles-page', 16)
save(shot('timer', (430, 0, 1490, 760)), 'timer')
save(shot('calendar', (458, 0, 1462, 720)), 'calendar')
save(Image.open(os.path.join(pages, 'settings-general.png')), 'settings', 20)
