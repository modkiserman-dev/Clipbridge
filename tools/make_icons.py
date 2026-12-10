"""Generates the ClipBridge app icon (Windows .ico and Android launcher PNGs). Run: python3 tools/make_icons.py"""
from PIL import Image, ImageDraw
import os, sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
S = 1024

# The original ClipBridge icon (from the first version), redrawn with a sharp arrow tip: a white frame and an arrow on blue,
# on a 108-unit canvas. The arrow wings run at 45 degrees, and the frame ends are cut parallel to the wing edge they
# face, leaving an even gap of 4 units.
BLUE = (0x35, 0x5D, 0xE8, 255)
G = 4 * 2 ** 0.5  # A 4-unit gap measured across a 45-degree cut.
SHAPES = [
    # Frame (8 wide, outer box 27..81 x 22..86). Top end cut along x+y = 81-G, right end along x+y = 125+G.
    [(27, 22), (81 - G - 22, 22), (81 - G - 30, 30), (35, 30), (35, 78), (73, 78), (73, 125 + G - 73), (81, 125 + G - 81), (81, 86), (27, 86)],
    # Shaft, ending inside the arrow head.
    [(43, 40), (71, 40), (71, 48), (43, 48)],
    # Head: tip at (81, 44), wings 8 wide; the upper wing's top corner is level with the frame's top edge.
    [(59, 22), (81, 44), (59, 66), (59 - G, 66 - G), (81 - 2 * G, 44), (59 - G, 22 + G)],
]
# Android launchers mask the adaptive foreground to a circle or squircle inside the middle 66 units: shrink it to fit.
SAFE_SCALE = 0.74

def draw(size=S, background=True, cutout=False, rounded=False, scale=1.0):
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    if background:
        if rounded:
            d.rounded_rectangle([0, 0, S - 1, S - 1], radius=S // 6, fill=BLUE)
        else:
            d.rectangle([0, 0, S, S], fill=BLUE)
    k = S / 108
    for shape in SHAPES:
        d.polygon([((54 + (x - 54) * scale) * k, (54 + (y - 54) * scale) * k) for x, y in shape], fill=(255, 255, 255, 255))
    return img.resize((size, size), Image.LANCZOS)

def main():
    big = draw(rounded=True)
    ico = os.path.join(ROOT, "windows", "ClipBridge", "Assets", "app.ico")
    big.save(ico, sizes=[(16, 16), (20, 20), (24, 24), (32, 32), (40, 40), (48, 48), (64, 64), (128, 128), (256, 256)])
    big.resize((512, 512), Image.LANCZOS).save(os.path.join(ROOT, "docs", "icon.png"))
    res = os.path.join(ROOT, "android", "app", "src", "main", "res")
    for name, px in {"mdpi": 48, "hdpi": 72, "xhdpi": 96, "xxhdpi": 144, "xxxhdpi": 192}.items():
        folder = os.path.join(res, "mipmap-" + name)
        os.makedirs(folder, exist_ok=True)
        draw(px, rounded=True).save(os.path.join(folder, "ic_launcher.png"))
        # Adaptive icon foreground, shrunk into the safe zone so the launcher mask does not cut the frame.
        draw(int(px * 108 / 48), background=False, scale=SAFE_SCALE).save(os.path.join(folder, "ic_launcher_foreground.png"))
    # Small monochrome notification icon.
    for name, px in {"mdpi": 24, "hdpi": 36, "xhdpi": 48, "xxhdpi": 72, "xxxhdpi": 96}.items():
        folder = os.path.join(res, "drawable-" + name)
        os.makedirs(folder, exist_ok=True)
        m = draw(px, background=False, cutout=True)
        alpha = m.split()[3]
        out = Image.new("RGBA", m.size, (255, 255, 255, 0))
        out.putalpha(alpha)
        out.save(os.path.join(folder, "ic_notification.png"))

if __name__ == "__main__":
    main()
