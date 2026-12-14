#!/usr/bin/env python3
"""Level-select art for Too Late: LevelCard01.png, LevelCard02.png and LevelPath.png (written next to this script).

The cards are instant-camera prints (instax-square proportions) of in-game screenshots, graded like 2000s
disposable-camera flash snapshots, with the level number handwritten on the bottom strip in Permanent Marker
(../../Fonts/PermanentMarker-Regular.ttf, Apache 2.0). The path is a worn, hand-drawn dashed trail.
Output is deterministic (fixed seeds).

Inputs (src/): room01.jpg, room02.jpg = 1280x720 captures from dev-tools/play.ps1 with TOOLATE_PHOTO=1, -Quality Max,
TOOLATE_AMBIENT=0.7:
  room01.jpg  TOOLATE_SPAWN="100,0.1,0,0", then MOUSE:-35:40 (basement: grandfather clock, shelves, table)
  room02.jpg  TOOLATE_SPAWN="116.91,0.1,-4.83,-158", then MOUSE:0:100, MOUSE:0:-40, MOUSE:-40:20, S:300, MOUSE:0:40,
              W:600, MOUSE:0:-40 (Dining Room: north end of the feast table, chandeliers, stairs at the far end)

Layout contract (UI virtual space 1280x720; the level-select box is a centred 1200x640):
  LevelPath.png    2400x1280 = 2x the box, transparent; cards are drawn over it at box (330, 360) and (830, 300).
  LevelCardNN.png  520x620, shown at 260x310 centred on those points; the card face (432x516) is centred in the PNG,
                   tilt and drop shadow baked in. Card 01 leans left (-4 deg), card 02 leans right (+3 deg).

usage: python gen_level_cards.py [--mockup out.png]      (needs Pillow + numpy)
"""
import argparse
import math
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFont

HERE = Path(__file__).resolve().parent
SRC = HERE / "src"
FONT = HERE.parent.parent / "Fonts" / "PermanentMarker-Regular.ttf"

SS = 2                      # cards are built at 2x and downsampled
CARD_PNG = (520, 620)       # output size (w, h)
FACE = (432, 516)           # card face, 72x86 mm at 6 px/mm
PHOTO = 372                 # 62x62 mm photo window
PHOTO_X, PHOTO_Y = 30, 33   # borders: 30 sides, 33 top, 111 bottom strip
PAPER = (232, 226, 210)
INK = (20, 24, 52)          # blue-black marker

# crop = (x, y, size) of the square taken from the 1280x720 screenshot (above the player's hands);
# flash = centre of the simulated on-camera flash in photo-relative coordinates; exposure = linear gain;
# tilt in screen degrees (+ = clockwise)
CARDS = [
    dict(out="LevelCard01.png", number="01", src="room01.jpg", crop=(250, 80, 540), tilt=-4.0, seed=101,
         flash=(0.6, 0.58), exposure=2.1, leak=True),
    dict(out="LevelCard02.png", number="02", src="room02.jpg", crop=(400, 60, 480), tilt=3.0, seed=202,
         flash=(0.62, 0.7), exposure=1.2, leak=False),
]

PATH_SIZE = (2400, 1280)
BONE = (226, 218, 196)
# Path through PNG space (2x box): enters at the lower left, passes behind card 01 (centre 660,720), dips, passes
# behind card 02 (centre 1660,600), then trails off to the right.
PATH_POINTS = [(-90, 1330), (40, 1236), (190, 1168), (350, 1128), (490, 1072), (590, 1002), (660, 900),
               (760, 870), (900, 925), (1030, 1012), (1190, 1040), (1350, 1000), (1480, 930), (1580, 860),
               (1650, 760), (1760, 720), (1900, 712), (2030, 668), (2150, 668), (2260, 628), (2380, 600)]
PATH_FADE = (1960, 2330)    # x range over which the trail fades to nothing
PATH_ALPHA = (0.42, 0.6)    # per-dash opacity range (before the scuff texture, which takes ~25% off on average)


# ---------------------------------------------------------------------------------------------------------- helpers
def blur(a, sigma, mode="edge"):
    """Separable Gaussian blur of a float array (H, W) or (H, W, C)."""
    if sigma <= 0:
        return a
    r = int(math.ceil(3 * sigma))
    k = np.exp(-np.arange(-r, r + 1) ** 2 / (2 * sigma * sigma))
    k /= k.sum()
    for axis in (0, 1):
        pad = [(0, 0)] * a.ndim
        pad[axis] = (r, r)
        p = np.pad(a, pad, mode=mode)
        n = a.shape[axis]
        out = np.zeros(a.shape, np.float32)
        for i, w in enumerate(k):
            sl = [slice(None)] * a.ndim
            sl[axis] = slice(i, i + n)
            out += w * p[tuple(sl)]
        a = out
    return a


def noise2(rng, h, w, cell):
    """Smooth value noise in [0, 1] with features about `cell` px wide."""
    cell = max(1, int(round(cell)))
    gh, gw = h // cell + 3, w // cell + 3
    g = Image.fromarray(rng.random((gh, gw)).astype(np.float32), "F")
    big = np.asarray(g.resize((gw * cell, gh * cell), Image.BICUBIC))
    return np.clip(big[cell:cell + h, cell:cell + w], 0, 1)


def noise1(rng, s, period):
    """Smooth 1D value noise in [-1, 1] sampled at positions s."""
    n = int(np.max(s) / period) + 3
    v = rng.uniform(-1, 1, n)
    x = s / period
    i = np.floor(x).astype(int)
    f = x - i
    f = f * f * (3 - 2 * f)
    return v[i] * (1 - f) + v[i + 1] * f


def smoothstep(e0, e1, x):
    t = np.clip((x - e0) / (e1 - e0), 0, 1)
    return t * t * (3 - 2 * t)


def shift(a, dx, dy):
    out = np.zeros_like(a)
    h, w = a.shape[:2]
    out[max(dy, 0):h + min(dy, 0), max(dx, 0):w + min(dx, 0)] = a[max(-dy, 0):h - max(dy, 0), max(-dx, 0):w - max(dx, 0)]
    return out


def f_img(a):
    return Image.fromarray(np.ascontiguousarray(a, np.float32), "F")


def save_rgba(path, rgb, alpha):
    """rgb straight (unpremultiplied) 0..1, alpha 0..1."""
    rgba = np.dstack([np.clip(rgb, 0, 1), np.clip(alpha, 0, 1)[..., None]])
    Image.fromarray((rgba * 255 + 0.5).astype(np.uint8), "RGBA").save(path, optimize=True)


# ------------------------------------------------------------------------------------------------------------ photo
def film_photo(card, rng):
    """Screenshot crop -> 2000s disposable-camera flash print, PHOTO x PHOTO, 0..1 RGB."""
    x, y, s = card["crop"]
    im = Image.open(SRC / card["src"]).convert("RGB").crop((x, y, x + s, y + s)).resize((PHOTO, PHOTO), Image.LANCZOS)
    a = np.asarray(im, np.float32) / 255
    n = PHOTO
    yy, xx = (np.mgrid[0:n, 0:n].astype(np.float32) + 0.5) / n

    # linear light: pull the game's blue ambient towards neutral, then the on-camera flash (bright near the
    # subject and the foreground, quick falloff into the room) and a soft highlight shoulder
    lin = a ** 2.2 * np.array([1.06, 1.0, 0.8], np.float32)
    fx, fy = card["flash"]
    d2 = (xx - fx) ** 2 + ((yy - fy) * 1.15) ** 2
    gain = 0.62 + 1.25 * np.exp(-d2 / (2 * 0.2 ** 2)) + 0.35 * smoothstep(0.55, 1.0, yy)
    lin = lin * gain[..., None] * card["exposure"]
    lin = lin * (1 + lin / 4.0) / (1 + lin)
    c = np.clip(lin, 0, 1) ** (1 / 2.2)

    # print grade: less saturation, gentle S-curve, green-teal shadows, warm highlights, lifted blacks, dull whites
    lum = c @ np.array([0.299, 0.587, 0.114], np.float32)
    c = lum[..., None] + (c - lum[..., None]) * 0.86
    c = c + 0.2 * (c * c * (3 - 2 * c) - c)
    sh = (1 - c) ** 2
    c = c + sh * np.array([-0.012, 0.022, 0.010], np.float32)
    c = c * (1 + c ** 2 * np.array([0.04, 0.0, -0.12], np.float32))
    black = np.array([0.075, 0.08, 0.068], np.float32)
    c = black + (np.array([0.97, 0.955, 0.9], np.float32) - black) * np.clip(c, 0, 1)

    # halation around the flash hotspot, lens softness, vignette
    lum = c @ np.array([0.299, 0.587, 0.114], np.float32)
    c = c + blur(np.maximum(lum - 0.7, 0), 6)[..., None] * np.array([0.8, 0.45, 0.25], np.float32)
    c = blur(c, 0.6)
    r = np.hypot(xx - 0.5, yy - 0.5) / math.sqrt(0.5)
    c = c * (1 - 0.3 * r ** 2.4)[..., None]

    if card["leak"]:   # faint orange-red light leak bleeding in from the left edge
        band = 0.35 + 0.65 * noise2(rng, n, n, n / 3) ** 1.5
        m = (np.exp(-xx / 0.07) * 0.48 + np.exp(-xx / 0.25) * 0.1) * band
        c = 1 - (1 - c) * (1 - m[..., None] * np.array([1.0, 0.38, 0.1], np.float32))

    # grain: luminance grain plus a little chroma, strongest in the mid tones
    g = blur(rng.standard_normal((n, n)).astype(np.float32), 0.45)
    g /= g.std()
    gc = blur(rng.standard_normal((n, n, 3)).astype(np.float32), 0.6)
    gc /= gc.std()
    lum = c @ np.array([0.299, 0.587, 0.114], np.float32)
    amp = 0.03 * (0.35 + 2.6 * lum * (1 - lum))
    c = c + amp[..., None] * (g[..., None] + 0.35 * gc)
    return np.clip(c, 0, 1)


# ------------------------------------------------------------------------------------------------------------- card
def card_shape(rng, w, h):
    """Alpha of a rounded card with slightly rough edges and worn corners, plus a corner-wear weight."""
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
    px, py = xx + 0.5 - w / 2, yy + 0.5 - h / 2
    rad = 7 * SS
    qx, qy = np.abs(px) - (w / 2 - rad), np.abs(py) - (h / 2 - rad)
    sd = -(np.hypot(np.maximum(qx, 0), np.maximum(qy, 0)) + np.minimum(np.maximum(qx, qy), 0) - rad)
    wear = np.exp(-np.hypot(np.abs(px) - w / 2, np.abs(py) - h / 2) / (20 * SS))
    sd = sd - 0.35 * SS * noise2(rng, h, w, 3 * SS) - wear * 6 * SS * noise2(rng, h, w, 7 * SS) ** 1.6
    return np.clip(sd + 0.5, 0, 1), wear


def paper(rng, w, h, wear):
    base = np.array(PAPER, np.float32) / 255
    fib = blur(rng.standard_normal((h, w)).astype(np.float32), 0.7 * SS)
    fib /= fib.std()
    streak = blur(rng.standard_normal((h // 8 + 1, w)).astype(np.float32), 1.5).repeat(8, axis=0)[:h]
    l = (1 + 0.035 * (noise2(rng, h, w, 80 * SS) - 0.5) + 0.02 * (noise2(rng, h, w, 14 * SS) - 0.5)
         + 0.008 * fib + 0.006 * streak / streak.std())
    rgb = base * l[..., None]
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
    edge = np.minimum(np.minimum(xx, w - 1 - xx), np.minimum(yy, h - 1 - yy))
    e = np.exp(-edge / (12 * SS)) * (0.6 + 0.4 * noise2(rng, h, w, 30 * SS))
    rgb = rgb * (1 - e[..., None] * np.array([0.05, 0.065, 0.12], np.float32))
    rgb = rgb * (1 - wear[..., None] * np.array([0.08, 0.085, 0.1], np.float32))
    # a few faint grime specks
    spots = Image.new("L", (w, h), 0)
    dr = ImageDraw.Draw(spots)
    for _ in range(14):
        cx, cy, r = rng.uniform(0, w), rng.uniform(0, h), rng.uniform(0.6, 2.2) * SS
        dr.ellipse((cx - r, cy - r * rng.uniform(0.5, 1), cx + r, cy + r), fill=int(rng.uniform(60, 160)))
    sp = blur(np.asarray(spots, np.float32) / 255, 0.6 * SS)
    return rgb * (1 - 0.18 * sp[..., None])


def handwrite(text, rng, size, w, h, cx, cy, tilt):
    """Marker-ink coverage mask (h, w) of `text` centred at (cx, cy), each glyph jittered like a quick scrawl."""
    font = ImageFont.truetype(str(FONT), size)
    pad = size // 2
    glyphs = []
    for ch in text:
        l, t, r, b = font.getbbox(ch)
        g = Image.new("L", (r - l + 2 * pad, b - t + 2 * pad), 0)
        ImageDraw.Draw(g).text((pad - l, pad - t), ch, font=font, fill=255)
        glyphs.append((g.rotate(rng.uniform(-7, 7), Image.BICUBIC), r - l, b - t))
    gaps = [size * rng.uniform(0.06, 0.12) for _ in glyphs[1:]]
    total = sum(gw for _, gw, _ in glyphs) + sum(gaps)
    layer = Image.new("L", (w, h), 0)
    x = cx - total / 2
    for i, (g, gw, gh) in enumerate(glyphs):
        gx = x + gw / 2 + rng.uniform(-0.02, 0.02) * size
        gy = cy + rng.uniform(-0.04, 0.04) * size
        layer.paste(255, (int(round(gx - g.width / 2)), int(round(gy - g.height / 2))), g)
        x += gw + (gaps[i] if i < len(gaps) else 0)
    layer = layer.rotate(tilt, Image.BICUBIC, center=(cx, cy))
    return np.asarray(layer, np.float32) / 255


def build_card(card):
    rng = np.random.default_rng(card["seed"])
    w, h = FACE[0] * SS, FACE[1] * SS
    alpha, wear = card_shape(rng, w, h)
    rgb = paper(rng, w, h, wear)

    # photo window: the print sits slightly recessed, so a thin dark rim and a soft inner shadow on its top/left
    photo = np.asarray(Image.fromarray((film_photo(card, rng) * 255 + 0.5).astype(np.uint8))
                       .resize((PHOTO * SS, PHOTO * SS), Image.LANCZOS), np.float32) / 255
    px0, py0, ps = PHOTO_X * SS, PHOTO_Y * SS, PHOTO * SS
    yy, xx = np.mgrid[0:ps, 0:ps].astype(np.float32)
    inner = np.exp(-np.minimum(xx, yy) / (2.5 * SS)) * 0.28 + np.exp(-np.minimum(ps - 1 - xx, ps - 1 - yy) / (1.2 * SS)) * 0.1
    photo = photo * (1 - inner[..., None])
    rim = np.zeros((h, w), np.float32)
    rim[py0 - SS:py0 + ps + SS, px0 - SS:px0 + ps + SS] = 1
    rim = blur(rim, 0.7 * SS, "constant")
    rgb = rgb * (1 - 0.22 * rim[..., None])
    rgb[py0:py0 + ps, px0:px0 + ps] = photo

    # the level number, in marker on the bottom strip
    strip_top = PHOTO_Y + PHOTO
    ink = handwrite(card["number"], rng, 90 * SS, w, h, w / 2 + rng.uniform(-6, 6) * SS,
                    (strip_top + (FACE[1] - strip_top) * 0.5) * SS, rng.uniform(-3.5, 1.5))
    ink = blur(ink, 0.45 * SS, "constant")
    cover = ink * (0.86 + 0.12 * noise2(rng, h, w, 5 * SS)) + blur(ink, 2.5 * SS, "constant") * 0.06
    rgb = rgb * (1 - cover[..., None]) + np.array(INK, np.float32) / 255 * cover[..., None]

    # tilt (premultiplied, at 2x), downsample to 1x, then the drop shadow
    pm = [f_img(rgb[..., i] * alpha) for i in range(3)] + [f_img(alpha)]
    pm = [ch.rotate(-card["tilt"], Image.BICUBIC, expand=True) for ch in pm]
    cw, chh = CARD_PNG[0] * SS, CARD_PNG[1] * SS
    ox, oy = (cw - pm[0].width) // 2, (chh - pm[0].height) // 2
    out = []
    for ch in pm:
        canvas = Image.new("F", (cw, chh), 0.0)
        canvas.paste(ch, (ox, oy))
        out.append(np.asarray(canvas.resize(CARD_PNG, Image.LANCZOS)))
    a = np.clip(out[3], 0, 1)
    prgb = np.clip(np.dstack(out[:3]), 0, a[..., None])
    s1 = shift(blur(a, 7, "constant"), 3, 7) * 0.5
    s2 = shift(blur(a, 1.8, "constant"), 1, 2) * 0.3
    s = 1 - (1 - s1) * (1 - s2)
    oa = a + s * (1 - a)
    rgb_out = np.where(oa[..., None] > 1e-4, prgb / np.maximum(oa, 1e-4)[..., None], 0)
    save_rgba(HERE / card["out"], rgb_out, oa)


# ------------------------------------------------------------------------------------------------------------- path
def catmull_rom(points, step=1.0):
    p = np.array(points, np.float64)
    p = np.vstack([2 * p[0] - p[1], p, 2 * p[-1] - p[-2]])
    out = []
    for i in range(1, len(p) - 2):
        p0, p1, p2, p3 = p[i - 1], p[i], p[i + 1], p[i + 2]
        n = max(8, int(np.linalg.norm(p2 - p1) / 2))
        t = np.linspace(0, 1, n, endpoint=False)[:, None]
        out.append(0.5 * ((2 * p1) + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t ** 2
                          + (-p0 + 3 * p1 - 3 * p2 + p3) * t ** 3))
    out.append(p[-2][None])
    c = np.vstack(out)
    s = np.concatenate([[0], np.cumsum(np.linalg.norm(np.diff(c, axis=0), axis=1))])
    su = np.arange(0, s[-1], step)
    return np.stack([np.interp(su, s, c[:, 0]), np.interp(su, s, c[:, 1])], 1), su


def build_path():
    rng = np.random.default_rng(7)
    W, H = PATH_SIZE
    pts, s = catmull_rom(PATH_POINTS, 1.5)
    d = np.gradient(pts, axis=0)
    d /= np.linalg.norm(d, axis=1)[:, None]
    normal = np.stack([-d[:, 1], d[:, 0]], 1)
    pts = pts + normal * (9 * noise1(rng, s, 280) + 2.5 * noise1(rng, s, 60))[:, None]
    width = 11.5 + 2.5 * noise1(rng, s, 300) + 1.2 * noise1(rng, s, 70)
    fade_of = lambda x: 1 - smoothstep(PATH_FADE[0], PATH_FADE[1], x)

    # hand-drawn dashes: uneven length, each a little off the line and skewed, heavier where the pen lands and
    # thinner where it lifts; shorter, thinner and further apart where the trail fades
    k = 2   # supersampled mask
    mask = Image.new("L", (W * k, H * k), 0)
    shade = Image.new("L", (W * k, H * k), 0)
    dm, ds = ImageDraw.Draw(mask), ImageDraw.Draw(shade)
    pos = rng.uniform(0, 20)
    while pos < s[-1]:
        i = min(int(pos / 1.5), len(s) - 1)
        f = 1 - fade_of(pts[i, 0])
        dash = rng.uniform(26, 60) * (1 - 0.55 * f)
        sel = (s >= pos) & (s <= pos + dash)
        pos += dash + rng.uniform(18, 36) * (1 + 1.8 * f)
        if sel.sum() < 2:
            continue
        t = np.linspace(0, 1, sel.sum())
        p = (pts[sel] + normal[sel] * (rng.uniform(-3, 3) + rng.uniform(-4, 4) * (t - 0.5))[:, None]) * k
        r = width[sel] * (1.08 - 0.38 * t ** 1.5) * (1 - 0.35 * f) * rng.uniform(0.85, 1.1) * k / 2
        level = int(255 * rng.uniform(*PATH_ALPHA))
        for (x, y), rr in zip(p, r):
            dm.ellipse((x - rr, y - rr, x + rr, y + rr), fill=255)
            ds.ellipse((x - rr - 6, y - rr - 6, x + rr + 6, y + rr + 6), fill=level)
    m = np.asarray(mask.resize((W, H), Image.LANCZOS), np.float32) / 255
    level = np.asarray(shade.resize((W, H), Image.BILINEAR), np.float32) / 255

    # scuffed edges (noisy threshold) and dry-marker texture with worn-through patches
    m2 = blur(m, 1.6, "constant")
    thr = 0.5 + 0.36 * (noise2(rng, H, W, 4) - 0.5)
    rough = smoothstep(thr - 0.07, thr + 0.07, m2)
    speck = smoothstep(0.15, 0.4, noise2(rng, H, W, 3))
    patch = smoothstep(0.08, 0.32, noise2(rng, H, W, 22))
    tex = (0.8 + 0.2 * noise2(rng, H, W, 8)) * (0.72 + 0.28 * speck) * (0.4 + 0.6 * patch)
    fade = fade_of(np.arange(W, dtype=np.float32))[None, :]
    alpha = rough * tex * level * fade
    rgb = np.broadcast_to(np.array(BONE, np.float32) / 255, (H, W, 3))
    save_rgba(HERE / "LevelPath.png", rgb, alpha)


# ----------------------------------------------------------------------------------------------------------- mockup
def mockup(path):
    """1280x720 preview: dark menu background, the path and both cards at the contract positions (scale 0.5)."""
    rng = np.random.default_rng(3)
    yy, xx = np.mgrid[0:720, 0:1280].astype(np.float32)
    r = np.hypot((xx - 640) / 640, (yy - 360) / 360)
    bg = (np.array([30, 26, 24], np.float32) * (1 - 0.55 * np.clip(r, 0, 1.4) / 1.4)[..., None]
          + rng.normal(0, 2.0, (720, 1280, 1)))
    img = Image.fromarray(np.clip(bg, 0, 255).astype(np.uint8), "RGB").convert("RGBA")
    box = (40, 40)
    img.alpha_composite(Image.open(HERE / "LevelPath.png").resize((1200, 640), Image.LANCZOS), box)
    for name, (cx, cy) in (("LevelCard01.png", (330, 360)), ("LevelCard02.png", (830, 300))):
        c = Image.open(HERE / name).resize((260, 310), Image.LANCZOS)
        img.alpha_composite(c, (box[0] + cx - 130, box[1] + cy - 155))
    img.convert("RGB").save(path)


if __name__ == "__main__":
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--mockup", help="also write a 1280x720 composition preview to this path")
    args = ap.parse_args()
    for c in CARDS:
        build_card(c)
    build_path()
    if args.mockup:
        mockup(args.mockup)
