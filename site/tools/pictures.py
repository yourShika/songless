#!/usr/bin/env python3
"""Turns screenshots into the website's pictures (site/img/*.webp, each with a small one for phones).

  python site/tools/pictures.py <folder with home.png, home-light.png, mix.png … phone.png>      needs Pillow
A capture of a Windows window has an invisible border of 8 px left, right and below; it is cut off here.
"""
import pathlib
import sys

from PIL import Image

OUT = pathlib.Path(__file__).resolve().parent.parent / "img"
for path in sorted(pathlib.Path(sys.argv[1]).glob("*.png")):
    name, im = path.stem, Image.open(path).convert("RGB")
    if im.width == 1456:
        im = im.crop((8, 1, im.width - 8, im.height - 8))
    if name.startswith("phone"):
        im = im.resize((780, round(im.height * 780 / im.width)), Image.LANCZOS)
    elif im.width > 1920:
        im = im.resize((1920, round(im.height * 1920 / im.width)), Image.LANCZOS)
    im.save(OUT / f"{name}.webp", quality=88, method=6)
    small = 390 if name.startswith("phone") else 800
    im.resize((small, round(im.height * small / im.width)), Image.LANCZOS).save(OUT / f"{name}-s.webp", quality=84, method=6)
    print(name, im.size)
