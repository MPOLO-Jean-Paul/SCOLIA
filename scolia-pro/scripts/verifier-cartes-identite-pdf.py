"""Vérification indépendante de l'imposition duplex, sans données réelles."""
import pathlib
import subprocess
import sys
import xml.etree.ElementTree as ET

root = pathlib.Path(sys.argv[1])
mm = 72 / 25.4
pdfs = sorted(root.glob("cartes-identite-*.pdf"))
assert len(pdfs) == 4, pdfs
for pdf in pdfs:
    # Page 2 est le verso recto 1. Les découpes sont en positions miroir, retournement bord long.
    for page_number, x, side in [(1, 139, "recto"), (2, 939, "verso")]:
        subprocess.run(["pdftoppm", "-r", "220", "-png", "-f", str(page_number), "-l", str(page_number),
                        str(pdf), str(pdf.with_name(pdf.stem + "-A4-" + side))], check=True)
        subprocess.run(["pdftoppm", "-r", "220", "-png", "-f", str(page_number), "-l", str(page_number),
                        "-x", str(x), "-y", "139", "-W", "742", "-H", "468", str(pdf),
                        str(pdf.with_name(pdf.stem + "-carte-" + side))], check=True)
for pdf in pdfs:
    data = subprocess.check_output(["pdftotext", "-bbox", str(pdf), "-"])
    xml = ET.fromstring(data)
    pages = xml.findall(".//{*}page")
    assert len(pages) == 4, pdf
    for page_index, page in enumerate(pages):
        assert abs(float(page.attrib["width"]) - 210 * mm) < 2
        assert abs(float(page.attrib["height"]) - 297 * mm) < 2
        words = page.findall(".//{*}word")
        lines = " ".join(w.text or "" for w in words)
        assert not any(value in lines for value in ("ANON-EXAM-SECRET", "NE-PAS-IMPRIMER-QR"))
        back = page_index % 2 == 1
        cards = 8 if page_index < 2 else 1
        assert lines.count("INFORMATIONS" if back else "CARTE") == cards, (pdf, page_index, lines)
        left = 210 - 16 - (2 * 85.6 + 6) if back else 16
        slots = [(i // 2, 1 - i % 2 if back else i % 2) for i in range(cards)]
        if back:
            exact = "Les autorités tant civiles, policières que militaires sont priées de porter assistance au porteur de la présente carte."
            for row, col in slots:
                selected = []
                for word in words:
                    x0, x1, y0, y1 = (float(word.attrib[k]) for k in ("xMin", "xMax", "yMin", "yMax"))
                    if (x0 >= (left + col * 91.6) * mm - 2 and x1 <= (left + col * 91.6 + 85.6) * mm + 2
                        and y0 >= (16 + row * 60.98) * mm - 2 and y1 <= (16 + row * 60.98 + 53.98) * mm + 2):
                        selected.append(word.text or "")
                assert exact in " ".join(selected), (pdf, page_index, row, col, selected)
        else:
            assert "porter assistance au porteur" not in lines, (pdf, page_index)
        for word in words:
            x0, x1, y0, y1 = (float(word.attrib[k]) for k in ("xMin", "xMax", "yMin", "yMax"))
            assert any(
                x0 >= (left + col * 91.6) * mm - 2 and x1 <= (left + col * 91.6 + 85.6) * mm + 2
                and y0 >= (16 + row * 60.98) * mm - 2 and y1 <= (16 + row * 60.98 + 53.98) * mm + 2
                for row, col in slots
            ), (pdf, page_index, word.text, word.attrib)
    print(f"{pdf.name}: A4 duplex, 8 + 1, neuf rectos et versos, position miroir exacte")
