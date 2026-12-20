"""Draws assets/app.ico: the green tray shield with a check mark, the icon of Setup and both programs.

Same shape and colours as src/KillSwitchTray/TrayIcons.cs. Run: python build/make-icon.py
"""

from pathlib import Path

from PIL import Image, ImageDraw

GREEN = (0x1E, 0xA4, 0x4A, 255)
EDGE = (0x18, 0x83, 0x3B, 255)
SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]
BIG = 1024


def bezier(p0, p1, p2, p3, steps=48):
    for i in range(steps + 1):
        t = i / steps
        u = 1 - t
        yield (
            u**3 * p0[0] + 3 * u * u * t * p1[0] + 3 * u * t * t * p2[0] + t**3 * p3[0],
            u**3 * p0[1] + 3 * u * u * t * p1[1] + 3 * u * t * t * p2[1] + t**3 * p3[1],
        )


def shield(s):
    pts = [(s * .5, s * .03), (s * .92, s * .18), (s * .92, s * .45)]
    pts += bezier((s * .92, s * .45), (s * .92, s * .72), (s * .72, s * .88), (s * .5, s * .97))
    pts += bezier((s * .5, s * .97), (s * .28, s * .88), (s * .08, s * .72), (s * .08, s * .45))
    pts += [(s * .08, s * .18)]
    return pts


def draw(size):
    s = BIG
    img = Image.new('RGBA', (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    outline = shield(s)
    d.polygon(outline, fill=GREEN, outline=EDGE, width=int(s / 22))
    check = [(s * .3, s * .5), (s * .45, s * .65), (s * .72, s * .36)]
    w = int(s / 9)
    d.line(check, fill='white', width=w, joint='curve')
    for x, y in (check[0], check[-1]):
        d.ellipse((x - w / 2, y - w / 2, x + w / 2, y + w / 2), fill='white')
    return img.resize((size, size), Image.Resampling.LANCZOS)


def main():
    out = Path(__file__).resolve().parent.parent / 'assets' / 'app.ico'
    out.parent.mkdir(exist_ok=True)
    images = [draw(n) for n in SIZES]
    images[-1].save(out, format='ICO', sizes=[(n, n) for n in SIZES], append_images=images[:-1])
    print(out)


if __name__ == '__main__':
    main()
