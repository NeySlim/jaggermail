#!/usr/bin/env python3
"""Regenerates the Jaggermail images from logo/*.svg.

For every Wino brand image, draws our logo at the same place and size and saves it under Assets/. The build replaces
Wino's images with these; the originals are never changed. Run it again when a logo changes or Wino adds sizes.

    python3 branding/jaggermail/build-artwork.py

Needs Pillow and rsvg-convert (librsvg) on the PATH. The logos use gradients, so keep them free of filters and
clip paths: Windows draws the SVG files themselves and ignores both.
"""
import io
import re
import shutil
import struct
import subprocess
import sys
from pathlib import Path

from PIL import Image

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
SOURCE = ROOT / "src" / "Wino.Mail.WinUI" / "Assets"
MAC_ICONS = ROOT / "src" / "Wino.Mail.MacOS" / "Assets.xcassets" / "AppIcon.appiconset"
OUTPUT = HERE / "Assets"
NAMES = ("Mail", "Calendar", "People", "ToDo")
UNREAD = '<circle cx="68" cy="68" r="25" fill="#FFFFFF"/><circle cx="68" cy="68" r="19" fill="#E5432D"/>'


def read_logo(name: str) -> str:
    text = (HERE / "logo" / f"{name}.svg").read_text(encoding="utf-8")
    return re.sub(r"^\s*<svg[^>]*>|</svg>\s*$", "", text)


def render(logo: str, width: int, height: int, size: float, unread: bool = False) -> bytes:
    scale = size / 96
    svg = (f'<svg xmlns="http://www.w3.org/2000/svg" width="{width}" height="{height}" viewBox="0 0 {width} {height}">'
           f'<g transform="translate({(width - size) / 2} {(height - size) / 2}) scale({scale})">{logo}{UNREAD if unread else ""}</g></svg>')
    return subprocess.run(["rsvg-convert", "-f", "png"], input=svg.encode("utf-8"), capture_output=True, check=True).stdout


def measure(path: Path) -> tuple[int, int, int]:
    """The image size and the side of the original logo (its opaque part), to keep the margins Windows expects."""
    with Image.open(path) as image:
        alpha = image.convert("RGBA").getchannel("A")
    width, height = alpha.size
    middle = height // 2
    left = 0
    while left < width / 2 and alpha.getpixel((left, middle)) <= 127:
        left += 1
    if left >= width / 2:
        raise SystemExit(f"No logo found in {path}")
    return width, height, width - 2 * left


def icon(logo: str, unread: bool = False) -> bytes:
    sizes = (16, 20, 24, 32, 40, 48, 64, 128, 256)
    frames = [render(logo, size, size, size, unread) for size in sizes]
    out = io.BytesIO()
    out.write(struct.pack("<HHH", 0, 1, len(sizes)))
    offset = 6 + 16 * len(sizes)
    for size, frame in zip(sizes, frames):
        out.write(struct.pack("<BBHHHII", size % 256, size % 256, 0, 1, 32, len(frame), offset))
        offset += len(frame)
    for frame in frames:
        out.write(frame)
    return out.getvalue()


def save(relative: str, data: bytes) -> None:
    path = OUTPUT / relative
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data)


def main() -> None:
    if shutil.which("rsvg-convert") is None:
        raise SystemExit("rsvg-convert (librsvg) is not on the PATH.")
    logos = {name: read_logo(name) for name in NAMES}
    if OUTPUT.exists():
        shutil.rmtree(OUTPUT)
    count = 0
    for name in NAMES:
        for file in sorted((SOURCE / "AppEntries" / f"{name}Assets").glob("*.png")):
            width, height, size = measure(file)
            save(f"AppEntries/{name}Assets/{file.name}", render(logos[name], width, height, size))
            count += 1
        save(f"AppEntries/{name}.svg", (HERE / "logo" / f"{name}.svg").read_bytes())
        count += 1
    for file in sorted(SOURCE.glob("StoreLogo*.png")) + [SOURCE / "WinoLogo.png"]:
        width, height, size = measure(file)
        save(file.name, render(logos["Mail"], width, height, size))
        count += 1
    # Linux takes the margins of Wino's macOS icons.
    for size in (16, 32, 64, 128, 256, 512):
        original = "icon_32x32@2x.png" if size == 64 else f"icon_{size}x{size}.png"
        width, height, logo_size = measure(MAC_ICONS / original)
        path = HERE / "linux" / "icons" / f"icon_{size}x{size}.png"
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(render(logos["Mail"], width, height, logo_size))
        count += 1
        print(f"Linux {size}: logo of {logo_size}")
    save("AppEntries/Wino.svg", (HERE / "logo" / "Mail.svg").read_bytes())
    save("Wino_Icon.ico", icon(logos["Mail"]))
    save("Wino_Icon_Unread.ico", icon(logos["Mail"], unread=True))
    print(f"{count + 3} files in {OUTPUT}")


if __name__ == "__main__":
    sys.exit(main())
