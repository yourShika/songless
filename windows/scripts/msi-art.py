"""Makes the MSI's dialog pictures and license text: windows/installer/{dialog,banner}.bmp and license.rtf.

Run from the repository root: python -I windows/scripts/msi-art.py
"""
from pathlib import Path
from PIL import Image, ImageDraw

root = Path(__file__).resolve().parents[2]
out = root / "windows" / "installer"
icon = Image.open(root / "docs" / "brand" / "icon-512.png").convert("RGBA")
dark = (11, 19, 25)

# Welcome and finish pages: the left 164 px are the picture, WiX writes text on the white rest.
dialog = Image.new("RGB", (493, 312), "white")
d = ImageDraw.Draw(dialog)
for y in range(312):
    k = y / 311
    d.line([(0, y), (163, y)], fill=(int(11 + 20 * k), int(19 + 40 * k), int(25 + 40 * k)))
mark = icon.resize((112, 112), Image.LANCZOS)
dialog.paste(mark, (26, 90), mark)
dialog.save(out / "dialog.bmp")

# Top banner of the other pages: white, the icon at the right.
banner = Image.new("RGB", (493, 58), "white")
small = icon.resize((44, 44), Image.LANCZOS)
banner.paste(small, (493 - 44 - 8, 7), small)
banner.save(out / "banner.bmp")

# The license page shows RTF.
text = (root / "LICENSE").read_text(encoding="utf-8").replace("\r\n", "\n").strip()
def esc(s: str) -> str:
    return "".join(c if ord(c) < 128 and c not in "\\{}" else ("\\" + c if c in "\\{}" else f"\\u{ord(c)}?") for c in s)
paras = [esc(p.replace("\n", " ")) for p in text.split("\n\n")]
rtf = "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0 Segoe UI;}}\\fs18 " + "\\par\\par ".join(paras) + "\\par}"
(out / "license.rtf").write_text(rtf, encoding="ascii", newline="\r\n")
print("ok")
