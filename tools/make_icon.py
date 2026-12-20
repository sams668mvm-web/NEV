"""Generates the NeVZapret icon: Assets/nevzapret.ico and Assets/nevzapret.png.

Concept: geometric letter N (two vertical "barrier" bars + a diagonal) where the
diagonal is broken in the middle, and a glowing cyan spark passes through the gap.
Run:  python tools/make_icon.py
"""
import os
from PIL import Image, ImageDraw, ImageFilter

S = 1024  # working canvas
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "Assets")
os.makedirs(OUT, exist_ok=True)

CYAN = (34, 211, 238)
BLUE = (56, 140, 255)


def lerp(a, b, t):
    return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(3))


# --- background: rounded square with vertical graphite gradient -------------
bg = Image.new("RGBA", (S, S), (0, 0, 0, 0))
grad = Image.new("RGBA", (S, S))
gp = grad.load()
top, bottom = (40, 44, 52), (18, 20, 25)
for y in range(S):
    c = lerp(top, bottom, y / (S - 1))
    for x in range(S):
        gp[x, y] = c + (255,)
mask = Image.new("L", (S, S), 0)
ImageDraw.Draw(mask).rounded_rectangle((24, 24, S - 24, S - 24), radius=230, fill=255)
bg.paste(grad, (0, 0), mask)

# thin inner border
border = Image.new("RGBA", (S, S), (0, 0, 0, 0))
ImageDraw.Draw(border).rounded_rectangle((24, 24, S - 24, S - 24), radius=230,
                                         outline=(255, 255, 255, 28), width=6)
bg = Image.alpha_composite(bg, border)

# --- N geometry ---------------------------------------------------------------
L, R = 290, 734          # x of the left / right bar centers
T, B = 270, 754          # top / bottom
W = 84                   # stroke width

glow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
shape = Image.new("RGBA", (S, S), (0, 0, 0, 0))
gd = ImageDraw.Draw(glow)
sd = ImageDraw.Draw(shape)


def bar(d, x, color):
    d.rounded_rectangle((x - W // 2, T, x + W // 2, B), radius=W // 2, fill=color)


def seg(d, p, q, color, width):
    d.line([p, q], fill=color, width=width)
    r = width // 2
    for (x, y) in (p, q):
        d.ellipse((x - r, y - r, x + r, y + r), fill=color)


# diagonal runs from top-left to bottom-right; broken around the center
p0, p1 = (L, T + 20), (R, B - 20)
cx, cy = (p0[0] + p1[0]) // 2, (p0[1] + p1[1]) // 2
gap = 0.17  # fraction of the diagonal left empty


def at(t):
    return (int(p0[0] + (p1[0] - p0[0]) * t), int(p0[1] + (p1[1] - p0[1]) * t))


a_end, b_start = at(0.5 - gap), at(0.5 + gap)

for d, col in ((sd, (236, 244, 250, 255)),):
    bar(d, L, col)
    bar(d, R, col)
    seg(d, p0, a_end, col, W)
    seg(d, b_start, p1, col, W)

# bars/segments take a cyan-white tint toward the break
tint = Image.new("RGBA", (S, S), (0, 0, 0, 0))
td = ImageDraw.Draw(tint)
for i in range(60):
    t = i / 59
    r = 380 - i * 5
    td.ellipse((cx - r, cy - r, cx + r, cy + r), fill=CYAN + (int(2 + 2.2 * t),))
shape_alpha = shape.split()[3]
tinted = Image.alpha_composite(shape, Image.composite(tint, Image.new("RGBA", (S, S), (0, 0, 0, 0)), shape_alpha))

# glow behind the whole N (soft cyan) + strong glow at the break
for d in (gd,):
    bar(d, L, CYAN + (110,))
    bar(d, R, CYAN + (110,))
    seg(d, p0, a_end, CYAN + (110,), W)
    seg(d, b_start, p1, CYAN + (110,), W)
glow = glow.filter(ImageFilter.GaussianBlur(34))

spark = Image.new("RGBA", (S, S), (0, 0, 0, 0))
spd = ImageDraw.Draw(spark)
for r, a in ((150, 70), (105, 110), (70, 170)):
    spd.ellipse((cx - r, cy - r, cx + r, cy + r), fill=CYAN + (a,))
spark = spark.filter(ImageFilter.GaussianBlur(26))

core = Image.new("RGBA", (S, S), (0, 0, 0, 0))
cd = ImageDraw.Draw(core)
cd.ellipse((cx - 46, cy - 46, cx + 46, cy + 46), fill=(150, 235, 255, 255))
cd.ellipse((cx - 26, cy - 26, cx + 26, cy + 26), fill=(255, 255, 255, 255))
# horizontal flare: the spark "passing through" the barrier
cd.rounded_rectangle((cx - 230, cy - 7, cx + 230, cy + 7), radius=7, fill=CYAN + (200,))
flare = core.filter(ImageFilter.GaussianBlur(3))

img = bg
for layer in (glow, tinted, spark, flare, core):
    img = Image.alpha_composite(img, layer)

# clip once more to the rounded square so glow never leaks out
final = Image.new("RGBA", (S, S), (0, 0, 0, 0))
final.paste(img, (0, 0), mask)

final.resize((512, 512), Image.LANCZOS).save(os.path.join(OUT, "nevzapret.png"))
final.save(
    os.path.join(OUT, "nevzapret.ico"),
    format="ICO",
    sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)],
)
print("OK ->", os.path.abspath(OUT))
