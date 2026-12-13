#!/usr/bin/env python3
"""Turns captures into the layers of the website's scenes (site/img/*.webp).

  python site/tools/scenes.py <folder>      needs Pillow and numpy
The folder holds captures of the sample library with the drawn covers (docs/maintainers.md#the-website):
  mix.png, mix-light.png      the playlist Late Night Drive on Windows
  np.png, np-light.png        Now Playing on Windows with the song the iPhone's picture shows
  film-0.png … film-3.png     Windows in full screen, four lines of the lyrics in a row
  android-*.png               the Android app, drawn by android/src/Songless.Shots
The lyrics are taken off their background, so the page can move them line by line as the app does.
"""
import pathlib
import sys

import numpy as np
from PIL import Image, ImageFilter

FROM = pathlib.Path(sys.argv[1])
OUT = pathlib.Path(__file__).resolve().parent.parent / "img"


def load(path):
    im = Image.open(path).convert("RGB")
    return im.crop((8, 1, 1448, im.height - 8)) if im.width == 1456 else im   # a window's invisible border


def save(im, name, quality=88, **more):
    im.save(OUT / f"{name}.webp", quality=quality, method=6, **more)
    print(name, im.size, (OUT / f"{name}.webp").stat().st_size // 1024, "KB")


def both(im, name, small):
    save(im, name)
    save(im.resize((small, round(im.height * small / im.width)), Image.LANCZOS), f"{name}-s", 84)


def away(im, name):
    """The same picture out of focus: the device the song isn't on."""
    small = im.resize((360, round(im.height * 360 / im.width)), Image.LANCZOS)
    save(small.filter(ImageFilter.GaussianBlur(9)), f"{name}-away", 97)


def film(files, name, x0, x1, y0, y1, width):
    """The shared background, and the lines of each frame as white with their own transparency."""
    frames = [np.asarray(Image.open(f).convert("RGB")).astype(float) for f in files]
    k = 41

    def column(a, b):
        line = frames[0][y0:y1, a:b].mean(1)
        line = np.pad(line, ((k // 2, k // 2), (0, 0)), "edge")
        return np.stack([np.convolve(line[:, c], np.ones(k) / k, "valid") for c in range(3)], 1)[:, None]
    t = np.linspace(0, 1, x1 - x0)[None, :, None]
    fill = column(x0 - 14, x0) * (1 - t) + column(x1, x1 + 14) * t
    least = np.min(np.stack([f[y0:y1, x0:x1] for f in frames]), 0) - fill
    fill = fill + np.median(least, axis=0, keepdims=True)
    ground = frames[0].copy()
    ground[y0:y1, x0:x1] = fill + np.random.default_rng(1).uniform(-.5, .5, fill.shape)      # no steps in the gradient
    h, w = ground.shape[:2]
    to = (width, round(h * width / w))
    save(Image.fromarray(np.clip(ground, 0, 255).round().astype("uint8")).resize(to, Image.LANCZOS), name, 90)
    for i, f in enumerate(frames):
        a = np.clip(((f[y0:y1, x0:x1] - fill) / (255 - fill)).mean(2) / .98 - .0204, 0, 1)
        im = np.full(a.shape + (4,), 255, "uint8")
        im[..., 3] = (a * 255).round()
        im = Image.fromarray(im)
        save(im.resize((round(im.width * width / w), round(im.height * width / w)), Image.LANCZOS), f"{name}-{i}", 80, alpha_quality=80)
    print("  lines:", [round(100 * v / n, 3) for v, n in ((x0, w), (y0, h), (x1 - x0, w), (y1 - y0, h))], "% of the picture")


for name in ("mix", "np"):
    for look in ("", "-light"):
        both(load(FROM / f"{name}{look}.png"), name + look, 800)
away(load(FROM / "np.png"), "np")
away(load(FROM / "np-light.png"), "np-light")
away(Image.open(OUT / "phone.webp").convert("RGB"), "phone")
load(FROM / "np.png").crop((557, 127, 1134, 704)).save(OUT / "song.webp", quality=90, method=6)
film([FROM / f"film-{i}.png" for i in range(4)], "film", 640, 1490, 3, 1077, 1600)
film([FROM / f"android-lyrics{i}.png" for i in range(4)], "android-film", 44, 986, 470, 1690, 780)
for path in sorted(FROM.glob("android-*.png")):
    if "lyrics" not in path.stem:
        im = Image.open(path).convert("RGB")
        both(im.resize((780, round(im.height * 780 / im.width)), Image.LANCZOS), path.stem, 390)

# The light behind the top of the page: three covers, very much out of focus, as the app colors its own background.
ART = OUT.parent / "art"
glow = Image.new("RGB", (192, 96))
for i, cover in enumerate(("sc-al4", "yt-al0", "sp-al1")):
    glow.paste(Image.open(ART / f"{cover}.jpg").convert("RGB").resize((64, 96), Image.LANCZOS), (64 * i, 0))
save(glow.filter(ImageFilter.GaussianBlur(20)), "glow", 90)
