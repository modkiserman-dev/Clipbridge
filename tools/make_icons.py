"""Generates the ClipBridge app icon (Windows .ico and Android launcher PNGs). Run: python3 tools/make_icons.py"""
from PIL import Image, ImageDraw
import os, sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
S = 1024
# App colour #CC10CF.
PURPLE = (0xCC, 0x10, 0xCF, 255)
# Gradient ends: same hue, lighter and darker by the same amount as the old blue icon (#3B82F6 to #1D4ED8 around #2563EB).
TOP = (0xEA, 0x13, 0xED)
BOTTOM = (0xB3, 0x0E, 0xB6)

def gradient():
    """Vertical gradient, lighter at the top and darker at the bottom, passing through PURPLE near the middle."""
    grad = Image.new("RGBA", (S, S))
    gd = ImageDraw.Draw(grad)
    for y in range(S):
        t = y / S
        gd.line([(0, y), (S, y)], fill=tuple(int(a + (b - a) * t) for a, b in zip(TOP, BOTTOM)) + (255,))
    return grad

def draw(size=S, background=True, cutout=False):
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    if background:
        # Purple gradient in a rounded square.
        grad = gradient()
        mask = Image.new("L", (S, S), 0)
        ImageDraw.Draw(mask).rounded_rectangle([40, 40, S - 40, S - 40], radius=220, fill=255)
        img.paste(grad, (0, 0), mask)
    white = (255, 255, 255, 255)
    blue = (0, 0, 0, 0) if cutout else PURPLE
    # Clipboard board.
    d.rounded_rectangle([262, 230, 762, 850], radius=70, fill=white)
    # Clip at the top.
    d.rounded_rectangle([392, 170, 632, 300], radius=46, fill=white)
    d.rounded_rectangle([432, 210, 592, 262], radius=24, fill=blue)
    # Two arrows: right (top) and left (bottom), meaning "share between devices".
    w = 34
    d.line([(352, 480), (640, 480)], fill=blue, width=w)
    d.polygon([(690, 480), (610, 420), (610, 540)], fill=blue)
    d.line([(384, 660), (672, 660)], fill=blue, width=w)
    d.polygon([(334, 660), (414, 600), (414, 720)], fill=blue)
    return img.resize((size, size), Image.LANCZOS)

def desktop_icon(zoom=1.25):
    """Windows icon: the purple square fills the whole canvas and the clipboard is drawn larger, so it is not
    smaller than other apps' icons on the taskbar."""
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    grad = gradient()
    mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, S - 1, S - 1], radius=200, fill=255)
    img.paste(grad, (0, 0), mask)
    glyph = draw(background=False)
    n = int(S * zoom)
    glyph = glyph.resize((n, n), Image.LANCZOS)
    img.alpha_composite(glyph, ((S - n) // 2, (S - n) // 2 + 8))
    return img

def main():
    big = desktop_icon()
    ico = os.path.join(ROOT, "windows", "ClipBridge", "Assets", "app.ico")
    big.save(ico, sizes=[(16, 16), (20, 20), (24, 24), (32, 32), (40, 40), (48, 48), (64, 64), (128, 128), (256, 256)])
    big.resize((512, 512), Image.LANCZOS).save(os.path.join(ROOT, "docs", "icon.png"))
    res = os.path.join(ROOT, "android", "app", "src", "main", "res")
    for name, px in {"mdpi": 48, "hdpi": 72, "xhdpi": 96, "xxhdpi": 144, "xxxhdpi": 192}.items():
        folder = os.path.join(res, "mipmap-" + name)
        os.makedirs(folder, exist_ok=True)
        draw(px).save(os.path.join(folder, "ic_launcher.png"))
        # Adaptive icon foreground: content within the 66% safe zone of a 108dp canvas.
        fg = Image.new("RGBA", (S, S), (0, 0, 0, 0))
        inner = draw(int(S * 0.62), background=False)
        fg.paste(inner, ((S - inner.width) // 2, (S - inner.height) // 2), inner)
        fg.resize((int(px * 108 / 48),) * 2, Image.LANCZOS).save(os.path.join(folder, "ic_launcher_foreground.png"))
    # Logo shown in the app's side menu (40 dp, sharp up to 4x screens).
    nodpi = os.path.join(res, "drawable-nodpi")
    os.makedirs(nodpi, exist_ok=True)
    draw(160).save(os.path.join(nodpi, "logo.png"))
    # Small monochrome notification icon.
    mono = draw(96, background=False)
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
