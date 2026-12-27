#!/usr/bin/env python3
"""Vérifie les coordonnées des textes vectoriels des cartes PDF réellement générées."""
from pathlib import Path
import subprocess
import sys
import xml.etree.ElementTree as ET

MM = 72 / 25.4
WIDTH, HEIGHT, GAP_X, GAP_Y, MARGIN = 85.6, 53.98, 6, 7, 16
QR_LEFT = WIDTH - 2.1 - 9.4
HEADER_END = 17.6
TOL = 1.5  # tolérance métrique PDF en points, inférieure à la marge avant le QR

def verify(path: Path):
    xml = subprocess.check_output(["pdftotext", "-bbox", str(path), "-"])
    root = ET.fromstring(xml)
    pages = root.findall(".//{*}page")
    if len(pages) != 2:
        raise AssertionError(f"{path.name}: {len(pages)} pages au lieu de 2")
    for page_number, page in enumerate(pages, start=1):
        if abs(float(page.attrib["width"]) - 210 * MM) > 2 or abs(float(page.attrib["height"]) - 297 * MM) > 2:
            raise AssertionError(f"{path.name}: format A4 incorrect")
        count = 8 if page_number == 1 else 1
        cells = [(MM * (MARGIN + (i % 2) * (WIDTH + GAP_X)),
                  MM * (MARGIN + (i // 2) * (HEIGHT + GAP_Y))) for i in range(count)]
        headers = [0] * count
        words_per_card = [0] * count
        for word in page.findall(".//{*}word"):
            x0, y0, x1, y1 = (float(word.attrib[k]) for k in ("xMin", "yMin", "xMax", "yMax"))
            letters = word.text or ""
            cx, cy = (x0 + x1) / 2, (y0 + y1) / 2
            idx = next((i for i, (x, y) in enumerate(cells)
                        if x <= cx <= x + WIDTH * MM and y <= cy <= y + HEIGHT * MM), None)
            if idx is None:
                raise AssertionError(f"{path.name} p{page_number}: texte hors carte : {letters!r}")
            x, y = cells[idx]
            if x0 < x - TOL or y0 < y - TOL or x1 > x + WIDTH * MM + TOL or y1 > y + HEIGHT * MM + TOL:
                raise AssertionError(f"{path.name} p{page_number} carte {idx+1}: dépassement : {letters!r}")
            words_per_card[idx] += 1
            if cy < y + HEADER_END * MM:
                headers[idx] += 1
                if x1 > x + QR_LEFT * MM - TOL:
                    raise AssertionError(f"{path.name} p{page_number} carte {idx+1}: en-tête dans la zone QR : {letters!r}")
        if not all(headers) or not all(n > 5 for n in words_per_card):
            raise AssertionError(f"{path.name} p{page_number}: en-tête ou identité absent")
    print(f"OK {path.name}: 9 cartes, 2 pages A4, textes à l'intérieur, en-têtes hors QR.")

if __name__ == "__main__":
    if len(sys.argv) != 3:
        raise SystemExit("Usage: verifier-cartes-pdf.py PDF-TELEPHONE PDF-ORDINATEUR")
    for value in sys.argv[1:]:
        verify(Path(value))
