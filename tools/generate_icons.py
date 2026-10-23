"""Renders the PWA / home-screen icons from the brand mark (indigo→cyan tile with the lightning bolt of the topbar).

Usage: python tools/generate_icons.py   (writes wwwroot/icons/*.png and wwwroot/favicon.png, needs Pillow)

- icon-{192,512}.png          purpose "any": rounded tile on a transparent background
- maskable-{192,512}.png      purpose "maskable": full-bleed tile, glyph inside the 80 % safe zone (Android adaptive icons)
- apple-touch-icon.png        180 px, full-bleed and opaque (iOS applies its own corner mask)
- shortcut-*-96.png           app shortcuts (dashboard grid, projects board)
- favicon.png                 32 px browser tab icon
"""
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[1] / "wwwroot"
OUT = ROOT / "icons"
# Same gradient as .brand-mark in app.css: linear-gradient(135deg, #6366f1, #22d3ee)
START, END = (0x63, 0x66, 0xF1), (0x22, 0xD3, 0xEE)
SS = 4  # supersampling factor for smooth edges

# Lightning bolt of the brand-mark SVG (viewBox 0 0 24 24), corners as cubic Béziers like the original path.
BOLT = [
    ("M", (13, 2)), ("L", (4.2, 13.2)), ("C", (3.9, 13.6), (4.2, 14.0), (4.6, 14.0)), ("L", (11, 14)),
    ("L", (9.4, 21.3)), ("C", (9.3, 21.8), (9.9, 22.1), (10.2, 21.7)), ("L", (19.8, 10)),
    ("C", (20.1, 9.6), (19.8, 9.2), (19.4, 9.2)), ("L", (13, 9.2)), ("L", (14.6, 2.4)),
    ("C", (14.7, 1.9), (14.1, 1.6), (13.7, 2.0)),
]


def gradient(size):
    img = Image.new("RGB", (size, size))
    px = img.load()
    for y in range(size):
        for x in range(size):
            t = (x + y) / (2 * (size - 1))
            px[x, y] = tuple(round(a + (b - a) * t) for a, b in zip(START, END))
    return img


def flatten(path, steps=12):
    points = []
    for cmd, *args in path:
        if cmd in ("M", "L"):
            points.append(args[0])
        else:
            p0, (p1, p2, p3) = points[-1], args
            for i in range(1, steps + 1):
                t = i / steps
                points.append(tuple((1 - t) ** 3 * a + 3 * (1 - t) ** 2 * t * b + 3 * (1 - t) * t * t * c + t ** 3 * d
                                    for a, b, c, d in zip(p0, p1, p2, p3)))
    return points


def bolt(draw, size, scale):
    """Draws the bolt (24-unit box, visually centred at 12/11.85) scaled by `scale` of the tile."""
    u = size * scale / 24
    ox, oy = size / 2 - 12 * u, size / 2 - 11.85 * u
    draw.polygon([(ox + x * u, oy + y * u) for x, y in flatten(BOLT)], fill="white")


def dashboard(draw, size, scale):
    """2×2 tiles like the bi-grid-1x2 nav icon."""
    u = size * scale / 24
    o = size / 2 - 12 * u
    for x0, y0, x1, y1 in [(2, 2, 10.5, 13), (13.5, 2, 22, 8.5), (13.5, 11.5, 22, 22), (2, 16, 10.5, 22)]:
        draw.rounded_rectangle([o + x0 * u, o + y0 * u, o + x1 * u, o + y1 * u], radius=1.6 * u, fill="white")


def projects(draw, size, scale):
    """Three kanban columns of different height."""
    u = size * scale / 24
    o = size / 2 - 12 * u
    for x0, h in [(2, 20), (9.5, 13), (17, 16.5)]:
        draw.rounded_rectangle([o + x0 * u, o + 2 * u, o + (x0 + 5) * u, o + (2 + h) * u], radius=1.6 * u, fill="white")


def render(size, glyph=bolt, rounded=True, glyph_scale=0.62, opaque=False):
    big = size * SS
    tile = gradient(big)
    glyph(ImageDraw.Draw(tile), big, glyph_scale)
    if rounded:
        mask = Image.new("L", (big, big), 0)
        ImageDraw.Draw(mask).rounded_rectangle([0, 0, big - 1, big - 1], radius=round(big * 0.225), fill=255)
        out = Image.new("RGBA", (big, big), (0, 0, 0, 0))
        out.paste(tile, (0, 0), mask)
    else:
        out = tile.convert("RGB" if opaque else "RGBA")
    return out.resize((size, size), Image.LANCZOS)


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    for size in (192, 512):
        render(size).save(OUT / f"icon-{size}.png", optimize=True)
        render(size, rounded=False, glyph_scale=0.48, opaque=True).save(OUT / f"maskable-{size}.png", optimize=True)
    render(180, rounded=False, glyph_scale=0.56, opaque=True).save(OUT / "apple-touch-icon.png", optimize=True)
    render(96, glyph=dashboard, glyph_scale=0.56).save(OUT / "shortcut-dashboard-96.png", optimize=True)
    render(96, glyph=projects, glyph_scale=0.56).save(OUT / "shortcut-projects-96.png", optimize=True)
    render(32, glyph_scale=0.72).save(ROOT / "favicon.png", optimize=True)
    print("icons written to", OUT)


if __name__ == "__main__":
    main()
