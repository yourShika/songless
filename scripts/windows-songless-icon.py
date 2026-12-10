#!/usr/bin/env python3
"""Makes the Windows app's Songless icons from the brand artwork (Pillow):

  windows/src/OpenMusic.App/Assets/Songless.ico        the tile, 16 to 256 px (exe, window, taskbar, Start menu)
  windows/src/OpenMusic.App/Assets/Songless.png        the tile, 256 px (title bar, About, the media flyout)
  windows/src/OpenMusic.App/Assets/SonglessSymbol.png  the ribbon alone, 512 px, transparent (launch splash)

Sources, first found: the Songless-assets folder beside the repository (Transparent_Original, Transparent_Symbol), else
docs/brand/icon-512.png and docs/brand/symbol-512.png. Rerun after the artwork changes:

  python scripts/windows-songless-icon.py [assets-dir]
"""
import os
import sys

from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.join(HERE, "..")
ASSETS = os.path.join(ROOT, "windows", "src", "OpenMusic.App", "Assets")
SIZES = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]


def source(kind, assets_dir):
    candidates = [
        os.path.join(assets_dir, kind, "Songless-1024x1024.png"),
        os.path.join(ROOT, "docs", "brand", "icon-512.png" if kind == "Transparent_Original" else "symbol-512.png"),
    ]
    for path in candidates:
        if os.path.exists(path):
            return Image.open(path).convert("RGBA")
    sys.exit(f"no {kind} artwork found (looked in {candidates})")


def main():
    assets_dir = sys.argv[1] if len(sys.argv) > 1 else os.path.join(ROOT, "..", "Songless-assets")
    tile = source("Transparent_Original", assets_dir)
    symbol = source("Transparent_Symbol", assets_dir)
    os.makedirs(ASSETS, exist_ok=True)
    # Each size resampled from the full artwork (not from the next size up), so small sizes stay crisp.
    frames = [tile.resize((s, s), Image.LANCZOS) for s in SIZES]
    frames[-1].save(os.path.join(ASSETS, "Songless.ico"), format="ICO", sizes=[(s, s) for s in SIZES],
                    append_images=frames[:-1])
    frames[-1].save(os.path.join(ASSETS, "Songless.png"), optimize=True)
    symbol.resize((512, 512), Image.LANCZOS).save(os.path.join(ASSETS, "SonglessSymbol.png"), optimize=True)
    print("wrote Songless.ico, Songless.png, SonglessSymbol.png to", os.path.normpath(ASSETS))


if __name__ == "__main__":
    main()
