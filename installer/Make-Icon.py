"""Genera l'icona dell'app dall'immagine di partenza assets/icon_S8.jpeg.

L'immagine ha uno sfondo scuro attorno al quadrato arrotondato: si ritaglia il quadrato,
si rendono trasparenti gli angoli e si salvano
  - src/SnapEight/App/SnapEight.ico (16-256 px: exe, tray, finestre, installer)
  - assets/icon_S8.png (1024 px trasparente: icone del pacchetto MSIX)
Uso: python installer/Make-Icon.py   (richiede Pillow)
"""
from pathlib import Path
from PIL import Image, ImageDraw

root = Path(__file__).resolve().parent.parent
source = Image.open(root / "assets" / "icon_S8.jpeg").convert("RGB")
w, h = source.size
px = source.load()

# Il quadrato è colorato, lo sfondo è grigio: si cercano i pixel saturi
def saturated(x, y):
    r, g, b = px[x, y]
    return max(r, g, b) - min(r, g, b) > 40

xs = [x for x in range(w) if any(saturated(x, y) for y in range(0, h, 4))]
ys = [y for y in range(h) if any(saturated(x, y) for x in range(0, w, 4))]
left, right, top, bottom = min(xs), max(xs), min(ys), max(ys)
side = min(right - left, bottom - top)
# Un pixel dentro per non tenere il bordo sfumato verso lo sfondo
box = (left + 2, top + 2, left + side - 2, top + side - 2)
square = source.crop(box).resize((1024, 1024), Image.LANCZOS)

# Maschera arrotondata disegnata 4 volte più grande per avere bordi morbidi
scale = 4
mask = Image.new("L", (1024 * scale, 1024 * scale), 0)
ImageDraw.Draw(mask).rounded_rectangle((0, 0, 1024 * scale - 1, 1024 * scale - 1), radius=int(1024 * 0.19 * scale), fill=255)
mask = mask.resize((1024, 1024), Image.LANCZOS)
icon = square.convert("RGBA")
icon.putalpha(mask)
icon.save(root / "assets" / "icon_S8.png")

sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
icon.save(root / "src" / "SnapEight" / "App" / "SnapEight.ico", sizes=[(s, s) for s in sizes])
print("bordo trovato:", box, "-> SnapEight.ico", sizes)
