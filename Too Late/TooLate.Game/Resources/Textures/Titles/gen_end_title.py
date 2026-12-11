"""Usage: python gen_end_title.py EndTitle.png

Generates the game over title: "TOO LATE" in thin Raleway (../../Fonts/), drawn like a glowing bulb filament.
Each channel is one light layer, linear intensity stored sRGB-encoded (the .sdtex samples it as sRGB):
  R = the sharp filament core, G = its glow, B = a wide halo.
FilamentTitle.cs splits them into three additive layers and tints each by the filament's heat at runtime.
"""
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFont

TEXT_WIDTH = 1024  # width of the letters in the image; the halo needs PAD around them
PAD = 110
WEIGHT = 150  # Raleway's weight axis runs 100 (hairline) to 900
SUPERSAMPLE = 4
TEXT = "TOO LATE"
LETTER_SPACING = 0.047  # extra space after each letter, relative to the font size
# Blur radii relative to the text width: the filament's own soft edge, its glow, its halo.
BLURS = (1.2 / 700, 6 / 700, 22 / 700)
FONT = Path(__file__).resolve().parents[2] / "Fonts" / "Raleway.ttf"

size = 100 * SUPERSAMPLE
font = ImageFont.truetype(str(FONT), size)
font.set_variation_by_axes([WEIGHT])
canvas = Image.new("L", (int(font.getlength(TEXT) * 1.3) + size, size * 2), 0)
draw = ImageDraw.Draw(canvas)
x = size / 2
for ch in TEXT:
    draw.text((x, size / 2), ch, font=font, fill=255)
    x += draw.textlength(ch, font=font) + LETTER_SPACING * size
canvas = canvas.crop(canvas.getbbox())
text = canvas.resize((TEXT_WIDTH, round(canvas.height * TEXT_WIDTH / canvas.width)), Image.LANCZOS)

mask = np.zeros((text.height + 2 * PAD, TEXT_WIDTH + 2 * PAD), np.float32)
mask[PAD:PAD + text.height, PAD:TEXT_WIDTH + PAD] = np.asarray(text, np.float32) / 255


def blur(image, sigma):
    """Separable Gaussian blur (FFT convolution, zero outside the image) in float precision."""
    radius = int(3 * sigma) + 1
    kernel = np.exp(-0.5 * (np.arange(-radius, radius + 1) / sigma) ** 2)
    kernel /= kernel.sum()
    for axis in (0, 1):
        n = image.shape[axis] + len(kernel)
        shape = [1, 1]
        shape[axis] = -1
        spectrum = np.fft.rfft(image, n, axis=axis) * np.fft.rfft(kernel, n).reshape(shape)
        image = np.take(np.fft.irfft(spectrum, n, axis=axis), range(radius, radius + image.shape[axis]), axis=axis)
    return image


def to_srgb(linear):
    linear = np.clip(linear, 0, 1)
    return np.where(linear <= 0.0031308, linear * 12.92, 1.055 * linear ** (1 / 2.4) - 0.055)


layers = [blur(mask, b * TEXT_WIDTH) for b in BLURS]
rgb = np.stack([to_srgb(layer) for layer in layers], axis=-1)
Image.fromarray((rgb * 255 + 0.5).astype(np.uint8), mode="RGB").save(sys.argv[1] if len(sys.argv) > 1 else "EndTitle.png")
