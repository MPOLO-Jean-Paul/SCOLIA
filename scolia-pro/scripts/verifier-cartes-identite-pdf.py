"""Vérification indépendante des PDF synthétiques, sans données réelles."""
import pathlib
import subprocess
import sys
import xml.etree.ElementTree as ET

root = pathlib.Path(sys.argv[1])
mm = 72 / 25.4
pdfs = sorted(root.glob("cartes-identite-*.pdf"))
assert len(pdfs) == 4, pdfs
for pdf in pdfs:
    data = subprocess.check_output(["pdftotext", "-bbox", str(pdf), "-"])
    xml = ET.fromstring(data)
    pages = xml.findall(".//{*}page")
    assert len(pages) == 2, pdf
    count = 0
    for page_index, page in enumerate(pages):
        assert abs(float(page.attrib["width"]) - 210 * mm) < 2
        assert abs(float(page.attrib["height"]) - 297 * mm) < 2
        words = page.findall("{*}word")
        lines = " ".join(w.text or "" for w in words)
        assert not any(value in lines for value in ("ANON-EXAM-SECRET", "NE-PAS-IMPRIMER-QR"))
        count += lines.count("CARTE")
        for word in words:
            x0, x1, y0, y1 = (float(word.attrib[k]) for k in ("xMin", "xMax", "yMin", "yMax"))
            cards = 8 if page_index == 0 else 1
            assert any(
                x0 >= (16 + col * 91.6) * mm - 2 and x1 <= (16 + col * 91.6 + 85.6) * mm + 2
                and y0 >= (16 + row * 60.98) * mm - 2 and y1 <= (16 + row * 60.98 + 53.98) * mm + 2
                for row, col in [(i // 2, i % 2) for i in range(cards)]
            ), (pdf, page_index, word.text, word.attrib)
    assert count == 9, (pdf, count)
    subprocess.run(["pdftoppm", "-r", "220", "-png", "-f", "1", "-l", "1", str(pdf), str(pdf.with_suffix(""))], check=True)
    subprocess.run(["pdftoppm", "-r", "220", "-png", "-f", "1", "-l", "1",
                    "-x", "139", "-y", "139", "-W", "742", "-H", "468", str(pdf),
                    str(pdf.with_name(pdf.stem + "-carte"))], check=True)
    print(f"{pdf.name}: A4, 8 + 1, neuf titres, texte contenu dans les cartes")
