"""Usage: python gen_flashlight_cookie.py FlashlightCookie.png

Generates the flashlight light cookie (projective texture) for the spot light.

The texture spans the spot light's outer cone; r = 1 is the middle of an edge.
Values are designed in linear light and stored sRGB-encoded (the .sdtex samples it as sRGB).
"""
import math, random, sys
import numpy as np
from PIL import Image, ImageFilter

N = 512
rng = np.random.default_rng(1337)
random.seed(1337)

y, x = np.mgrid[0:N, 0:N].astype(np.float64)
cx = cy = (N - 1) / 2
# Slightly off-center hotspot: real reflectors are never perfectly aligned.
hx, hy = cx + N * 0.012, cy - N * 0.008
r = np.hypot(x - cx, y - cy) / (N / 2)
rh = np.hypot(x - hx, y - hy) / (N / 2)
theta = np.arctan2(y - cy, x - cx)


def smoothstep(e0, e1, v):
    t = np.clip((v - e0) / (e1 - e0), 0, 1)
    return t * t * (3 - 2 * t)


def blur_noise(scale_px, amp):
    """Smooth value noise: random field blurred with a gaussian of scale_px."""
    small = max(4, int(N / scale_px))
    field = rng.random((small, small))
    img = Image.fromarray((field * 255).astype(np.uint8)).resize((N, N), Image.BICUBIC)
    img = img.filter(ImageFilter.GaussianBlur(scale_px * 0.35))
    a = np.asarray(img).astype(np.float64) / 255.0
    a = (a - a.mean()) / (a.std() + 1e-6)
    return a * amp


# --- Radial profile (linear light) ---
# Hotspot: bright core with a soft shoulder.
hot = np.exp(-(rh / 0.17) ** 2.4)
# Bright reflector ring around the hotspot and a faint dark "donut" just outside it.
ring = 0.22 * np.exp(-((rh - 0.215) / 0.035) ** 2)
donut = -0.06 * np.exp(-((rh - 0.30) / 0.04) ** 2)
# Spill light: wide, dim, slowly falling off.
spill = 0.07 * (1 - smoothstep(0.25, 0.9, r)) + 0.02 * (1 - smoothstep(0.45, 0.9, r))
# Faint concentric reflector facets in the spill.
facets = 0.004 * np.sin(r * 61.0 + 0.8 * np.sin(r * 17.0)) * smoothstep(0.28, 0.4, r) * (1 - smoothstep(0.75, 0.9, r))
# Lens rim: a slightly brighter edge ring right before the cut-off.
rim = 0.0 * np.exp(-((r - 0.86) / 0.025) ** 2)

v = hot * 0.92 + ring + donut + spill + facets + rim
v = np.maximum(v, 0)

# --- Imperfections ---
# Low-frequency smudges on the lens (stronger in the spill than in the hotspot).
smudge = blur_noise(90, 0.06) + blur_noise(35, 0.03)
v *= 1 + smudge * (0.4 + 0.6 * smoothstep(0.1, 0.4, r))
# Faint radial streaks from the reflector.
streaks = np.zeros_like(r)
for _ in range(14):
    a0 = random.uniform(-math.pi, math.pi)
    w = random.uniform(0.01, 0.04)
    d = np.angle(np.exp(1j * (theta - a0)))
    streaks += random.uniform(-0.05, 0.06) * np.exp(-(d / w) ** 2)
v *= 1 + streaks * smoothstep(0.2, 0.45, r)
# Dust specks / scratches on the lens: small soft dark spots.
spots = np.ones_like(r)
for _ in range(22):
    sx, sy = random.uniform(0.1, 0.9) * N, random.uniform(0.1, 0.9) * N
    sr = random.uniform(2.5, 9.0)
    spots *= 1 - random.uniform(0.04, 0.16) * np.exp(-(((x - sx) ** 2 + (y - sy) ** 2) / (sr * sr)))
v *= spots
# Very fine grain so the pattern does not look procedural.
v *= 1 + blur_noise(3, 0.012)

# Hard-ish outer cut-off (the cone edge is also softened by the spot light angles).
v *= 1 - smoothstep(0.6, 0.92, r)
v = np.clip(v, 0, 1)

# --- Subtle color: warm core, faintly cool/yellow fringe at the edge of the hotspot and the rim ---
rgb = np.stack([v, v, v], axis=-1)
fringe = np.exp(-((rh - 0.24) / 0.04) ** 2)
rimf = np.exp(-((r - 0.87) / 0.03) ** 2)
rgb[..., 0] *= 1 + 0.03 * fringe - 0.05 * rimf
rgb[..., 1] *= 1 + 0.02 * fringe - 0.01 * rimf
rgb[..., 2] *= 1 - 0.08 * fringe + 0.06 * rimf
rgb = np.clip(rgb, 0, 1)


def to_srgb(c):
    return np.where(c <= 0.0031308, 12.92 * c, 1.055 * np.power(c, 1 / 2.4) - 0.055)


out = (to_srgb(rgb) * 255 + 0.5).astype(np.uint8)
Image.fromarray(out, "RGB").save(sys.argv[1])
print("saved", sys.argv[1])
