"""Usage: python gen_menu_title.py MenuTitle.png

Generates the main menu title mask: "TOO LATE" in Rubik Distressed (../../Fonts/), worn and unevenly faded like old
paint on a wall. Grayscale = how much paint covers the texel. MenuTitle.cs lights it with a sweeping flashlight beam
at runtime, so the image itself carries no lighting.
"""
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFont

WIDTH = 1280  # final mask width; the height follows the text
PAD = 8  # empty border so the bilinear filter never clips a letter edge
SUPERSAMPLE = 4
TEXT = "TOO LATE"
FONT = Path(__file__).resolve().parents[2] / "Fonts" / "RubikDistressed-Regular.ttf"

rng = np.random.default_rng(23)

# Text, rendered large and downsampled for clean edges.
font = ImageFont.truetype(str(FONT), 100 * SUPERSAMPLE)
canvas = Image.new("L", (int(font.getlength(TEXT)) + 200 * SUPERSAMPLE, 200 * SUPERSAMPLE), 0)
ImageDraw.Draw(canvas).text((100 * SUPERSAMPLE, 40 * SUPERSAMPLE), TEXT, font=font, fill=255)
canvas = canvas.crop(canvas.getbbox())
inner = WIDTH - 2 * PAD
text = canvas.resize((inner, round(canvas.height * inner / canvas.width)), Image.LANCZOS)
height = text.height + 2 * PAD
mask = np.zeros((height, WIDTH), np.float32)
mask[PAD:PAD + text.height, PAD:PAD + inner] = np.asarray(text, np.float32) / 255


def noise(cells_y, cells_x):
    """Smooth value noise in 0..1 over the whole mask, cells_y x cells_x random values bicubic-upsampled."""
    grid = rng.random((cells_y, cells_x)).astype(np.float32)
    img = Image.fromarray(grid, mode="F").resize((WIDTH, height), Image.BICUBIC)
    return np.asarray(img)


# Uneven fading: large blotches of thinner paint plus finer wear, never below ~45% so every letter stays readable.
fbm = 0.55 * noise(4, 14) + 0.3 * noise(8, 30) + 0.15 * noise(18, 70)
fbm = (fbm - fbm.min()) / (fbm.max() - fbm.min())
t = np.clip((fbm - 0.15) / 0.7, 0, 1)
fade = 0.45 + 0.55 * t * t * (3 - 2 * t)
# Paint is worn more near the bottom of the letters (scuffed, wiped).
y = np.linspace(0, 1, height, dtype=np.float32)[:, None]
fade *= 1 - 0.18 * np.clip((y - 0.55) / 0.45, 0, 1)

out = np.clip(mask * fade, 0, 1)
Image.fromarray((out * 255 + 0.5).astype(np.uint8), mode="L").save(sys.argv[1] if len(sys.argv) > 1 else "MenuTitle.png")
