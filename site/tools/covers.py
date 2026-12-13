#!/usr/bin/env python3
"""Draws the covers of the sample catalog for the website's screenshots (site/art/<seed>.jpg).

The sample catalog (MockCatalog, `--dataset sample`) has invented artists and simple drawn covers. These are nicer ones,
made by this script alone: no photos, nobody else's art. The apps use them with `--demo-art site/art`.
  python site/tools/covers.py            needs numpy and Pillow
"""
import pathlib
import zlib

import numpy as np
from PIL import Image, ImageFilter

OUT = pathlib.Path(__file__).resolve().parent.parent / "art"
N = 640
PALETTES = [
    ["#0b1d3a", "#1f5f8b", "#f2a65a", "#f9e0c7"], ["#1b1035", "#6d2e8c", "#f0577a", "#ffc48c"],
    ["#06231f", "#0f6b5c", "#7ecec8", "#f3f7e9"], ["#2a0f14", "#a3243b", "#ff7a59", "#ffe3c9"],
    ["#101319", "#3c4b63", "#a9b8cc", "#f4f6fa"], ["#14213d", "#3d5a80", "#98c1d9", "#ee6c4d"],
    ["#23180b", "#8a5a1f", "#f0b84a", "#fff1c9"], ["#0e1a12", "#2f6b3a", "#b6d36b", "#fdf6c3"],
    ["#1a0b2e", "#40318d", "#5fa8ff", "#e6f4ff"], ["#2b0a2f", "#c1276d", "#ffb3c7", "#fff0f3"],
]


def rgb(h):
    return np.array([int(h[i:i + 2], 16) / 255 for i in (1, 3, 5)])


def noise(rng, cells, n=N):
    """Smooth noise, 0 to 1."""
    small = Image.fromarray((rng.random((cells + 3, cells + 3)) * 255).astype("uint8"))
    a = np.asarray(small.resize((n, n), Image.BICUBIC), dtype=float) / 255
    return (a - a.min()) / (np.ptp(a) + 1e-9)


def ramp(t, colors):
    t = np.clip(t, 0, 1) * (len(colors) - 1)
    i = np.minimum(t.astype(int), len(colors) - 2)
    f = (t - i)[..., None]
    f = f * f * (3 - 2 * f)
    c = np.stack([rgb(x) for x in colors])
    return c[i] * (1 - f) + c[i + 1] * f


def sample(a, x, y):
    return a[np.clip(y, 0, N - 1).astype(int), np.clip(x, 0, N - 1).astype(int)]


def silk(rng, p, x, y):
    """Wide folds of cloth, lit from the side."""
    a = rng.uniform(-.7, .7)
    u, v = x * np.cos(a) + y * np.sin(a), y * np.cos(a) - x * np.sin(a)
    wave = v + .13 * np.sin(u * rng.uniform(3, 5) + rng.uniform(0, 6)) + .05 * np.sin(u * 9 + v * 5)
    fold = wave * rng.uniform(5, 8) + (noise(rng, 2) - .5) * 1.6
    h = .5 + .5 * np.sin(fold * 2)
    light = np.clip(np.gradient(h, axis=0) * 42, -1, 1)
    base = ramp(np.clip(.15 + wave * .6 + h * .22, 0, 1), p)
    return np.clip(base + light[..., None] * .16, 0, 1)


def dunes(rng, p, x, y):
    """A low sun over ridges that fade into haze."""
    img = ramp(1 - y * 1.1, [p[1], p[2], p[3]][::-1] if rng.random() < .5 else [p[2], p[3], p[3]])
    sx, sy, r = rng.uniform(.3, .7), rng.uniform(.28, .42), rng.uniform(.1, .17)
    d = np.hypot(x - sx, y - sy)
    glow = np.exp(-(d / (r * 2.6)) ** 2)[..., None]
    img = img * (1 - glow * .45) + np.ones(3) * glow * .45
    disc = np.clip((r - d) * 260, 0, 1)[..., None]
    img = img * (1 - disc) + (rgb(p[3]) * .4 + .6) * disc
    for k in range(5):
        base = .46 + k * .115
        ridge = base + (noise(rng, 2 + k)[0][None, :] - .5) * (.2 - k * .015)
        m = np.clip((y - ridge) * 320, 0, 1)[..., None]
        c = ramp(np.full((1, 1), .62 - k * .155), p)[0, 0]
        shade = np.clip(1 - (y - ridge) * .9, .55, 1)[..., None]
        img = img * (1 - m) + (c * shade) * m
    return img


def rings(rng, p, x, y):
    """Soft discs that overlap, like coloured light."""
    img = ramp((x * rng.uniform(.2, .8) + y * .7), p[:2] + [p[1]])
    for _ in range(4):
        cx, cy, r = rng.uniform(.1, .9), rng.uniform(.1, .9), rng.uniform(.2, .46)
        d = np.hypot(x - cx, y - cy)
        a = (np.clip((r - d) * 130, 0, 1) * np.clip(.25 + d / r * .75, 0, 1))[..., None] * rng.uniform(.55, .95)
        c = ramp(np.full((1, 1), rng.uniform(.45, 1)), p)[0, 0]
        img = 1 - (1 - img) * (1 - c * a) if rng.random() < .6 else img * (1 - a) + c * a
    return img


def mesh(rng, p, x, y):
    """Big soft colour fields."""
    img = np.zeros((N, N, 3))
    total = np.zeros((N, N, 1))
    for k in range(7):
        cx, cy = rng.uniform(-.1, 1.1, 2)
        w = np.exp(-(np.hypot(x - cx, y - cy) / rng.uniform(.22, .42)) ** 2)[..., None] + 1e-4
        img += rgb(p[k % 4]) * w
        total += w
    img /= total
    return img


def stripes(rng, p, x, y):
    """Bent stripes, a little like printed paper."""
    t = x * np.cos(a := rng.uniform(0, 3.1)) + y * np.sin(a) + (noise(rng, 2) - .5) * .7
    k = np.floor(t * rng.integers(6, 11))
    v = (k * .37 + rng.random()) % 1
    edge = (t * 8) % 1
    return ramp(v, p) * (.86 + .14 * edge[..., None])


STYLES = [silk, dunes, rings, mesh, stripes]
# The album of the song in most of the pictures, and its neighbours.
PICKED = {"yt-al0": (dunes, 1), "yt-al1": (silk, 5), "yt-al2": (rings, 2), "sp-al0": (silk, 2), "sp-al1": (dunes, 8)}


def draw(seed, index):
    rng = np.random.default_rng(zlib.crc32(seed.encode()))
    g = (np.arange(N) + .5) / N
    x, y = np.meshgrid(g, g)
    portrait = "-ar" in seed
    style = mesh if portrait and index % 2 else silk if portrait else STYLES[index % len(STYLES)]
    palette = rng.integers(len(PALETTES))
    style, palette = PICKED.get(seed, (style, palette))
    img = style(rng, PALETTES[palette], x, y)
    grain = rng.normal(0, .016, (N, N, 1))
    vignette = 1 - .22 * np.clip(np.hypot(x - .5, y - .5) * 1.3, 0, 1)[..., None] ** 2
    out = Image.fromarray((np.clip(img * vignette + grain, 0, 1) * 255).astype("uint8"))
    out.filter(ImageFilter.SMOOTH).save(OUT / f"{seed}.jpg", quality=82)


if __name__ == "__main__":
    OUT.mkdir(exist_ok=True)
    for s in ("yt", "sp", "sc"):
        for kind, count in (("al", 26), ("ar", 10), ("pl", 8)):
            for i in range(count):
                draw(f"{s}-{kind}{i}", i)
    print(len(list(OUT.glob("*.jpg"))), "covers")
