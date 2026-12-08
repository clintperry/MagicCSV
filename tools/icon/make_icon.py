import math
import sys
from PIL import Image, ImageDraw, ImageFilter

S = 1024
macos_app_icon = "--macos" in sys.argv[1:]
def lerp(a, b, t): return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(len(a)))

# Background: diagonal violet -> cyan gradient in a rounded square.
grad = Image.new("RGBA", (S, S))
px = grad.load()
c1, c2, c3 = (124, 58, 237), (79, 70, 229), (6, 182, 212)
for y in range(S):
    for x in range(S):
        t = (x + y) / (2 * S - 2)
        col = lerp(c1, c2, t / 0.5) if t < 0.5 else lerp(c2, c3, (t - 0.5) / 0.5)
        px[x, y] = col + (255,)
mask = Image.new("L", (S, S), 0)
if macos_app_icon:
    ImageDraw.Draw(mask).rectangle((0, 0, S - 1, S - 1), fill=255)
else:
    ImageDraw.Draw(mask).rounded_rectangle((40, 40, S - 40, S - 40), radius=210, fill=255)
icon = Image.new("RGBA", (S, S), (0, 0, 0, 0))
icon.paste(grad, (0, 0), mask)

# Soft highlight at the top.
hl = Image.new("RGBA", (S, S), (0, 0, 0, 0))
ImageDraw.Draw(hl).ellipse((-200, -620, S + 200, 420), fill=(255, 255, 255, 38))
icon = Image.alpha_composite(icon, Image.composite(hl, Image.new("RGBA", (S, S)), mask))

# Sheet card with shadow.
card = (150, 230, 820, 860)
shadow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
ImageDraw.Draw(shadow).rounded_rectangle((card[0] + 10, card[1] + 26, card[2] + 10, card[3] + 26), radius=64, fill=(30, 10, 80, 110))
icon = Image.alpha_composite(icon, shadow.filter(ImageFilter.GaussianBlur(24)))
d = ImageDraw.Draw(icon)
d.rounded_rectangle(card, radius=64, fill=(255, 255, 255, 255))

# Header band and grid.
x0, y0, x1, y1 = card
header_h = 120
band = Image.new("RGBA", (S, S), (0, 0, 0, 0))
ImageDraw.Draw(band).rounded_rectangle(card, radius=64, fill=(237, 233, 254, 255))
band_mask = Image.new("L", (S, S), 0)
ImageDraw.Draw(band_mask).rectangle((x0, y0, x1, y0 + header_h), fill=255)
icon.paste(band, (0, 0), band_mask)
d = ImageDraw.Draw(icon)
line = (167, 139, 250, 255)
cols = 3
for i in range(1, cols):
    x = x0 + (x1 - x0) * i / cols
    d.line((x, y0 + 18, x, y1 - 18), fill=line, width=10)
rows = 4
for j in range(rows):
    y = y0 + header_h + (y1 - y0 - header_h) * j / rows
    d.line((x0 + 18, y, x1 - 18, y), fill=line, width=10)
# "Data" bars in cells.
bar = (124, 58, 237, 255)
bar2 = (6, 182, 212, 255)
cw = (x1 - x0) / cols
rh = (y1 - y0 - header_h) / rows
lens = [[0.62, 0.45, 0.55], [0.4, 0.66, 0.35], [0.58, 0.3, 0.6], [0.35, 0.55, 0.42]]
for j in range(rows):
    for i in range(cols):
        cx = x0 + cw * i + 34
        cy = y0 + header_h + rh * j + rh / 2
        d.rounded_rectangle((cx, cy - 14, cx + (cw - 68) * lens[j][i] / 0.66, cy + 14), radius=14, fill=bar if i != 1 else bar2)
for i in range(cols):
    cx = x0 + cw * i + 34
    cy = y0 + header_h / 2
    d.rounded_rectangle((cx, cy - 16, cx + (cw - 68) * 0.8, cy + 16), radius=16, fill=(91, 33, 182, 255))

def sparkle(img, cx, cy, r, color, glow=True):
    pts = []
    for k in range(8):
        ang = math.pi / 4 * k - math.pi / 2
        rad = r if k % 2 == 0 else r * 0.26
        pts.append((cx + rad * math.cos(ang), cy + rad * math.sin(ang)))
    if glow:
        g = Image.new("RGBA", (S, S), (0, 0, 0, 0))
        ImageDraw.Draw(g).polygon(pts, fill=(255, 236, 140, 200))
        img = Image.alpha_composite(img, g.filter(ImageFilter.GaussianBlur(r * 0.18)))
    ImageDraw.Draw(img).polygon(pts, fill=color)
    return img

icon = sparkle(icon, 770, 285, 190, (255, 224, 102, 255))
icon = sparkle(icon, 770, 285, 92, (255, 250, 220, 255), glow=False)
icon = sparkle(icon, 880, 520, 70, (255, 255, 255, 255))
icon = sparkle(icon, 640, 150, 48, (255, 255, 255, 235))

import os
os.chdir(os.path.dirname(os.path.abspath(__file__)))
if macos_app_icon:
    icon.resize((1024, 1024), Image.LANCZOS).save("magiccsv-macos-1024.png")
    icon.resize((256, 256), Image.LANCZOS).save("magiccsv-macos-256.png")
else:
    icon.save("magiccsv-1024.png")
    icon.resize((256, 256), Image.LANCZOS).save("magiccsv-256.png")
    icon.save("magiccsv.ico", sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
