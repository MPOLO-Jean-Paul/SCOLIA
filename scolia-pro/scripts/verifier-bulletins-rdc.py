#!/usr/bin/env python3
"""Contrôles indépendants des PDF de démonstration, sans dossier réel."""
import pathlib
import re
import subprocess
import sys
import xml.etree.ElementTree as ET

directory = pathlib.Path(sys.argv[1])


def command(*args):
    return subprocess.check_output(args, text=True)


def inspect(path):
    info = command("pdfinfo", str(path))
    count = int(re.search(r"^Pages:\s+(\d+)", info, re.M).group(1))
    text = command("pdftotext", "-layout", str(path), "-")
    tree = ET.fromstring(command("pdftotext", "-bbox", str(path), "-"))
    pages = tree.findall(".//{*}page")
    assert len(pages) == count, (path.name, len(pages), count)
    for page in pages:
        width, height = float(page.attrib["width"]), float(page.attrib["height"])
        assert abs(width - 595.3) < 2 and abs(height - 841.9) < 2, (path.name, width, height)
        for word in page.findall(".//{*}word"):
            x1, y1, x2, y2 = [float(word.attrib[k]) for k in ("xMin", "yMin", "xMax", "yMax")]
            assert 24 <= x1 <= x2 <= width - 24 and 24 <= y1 <= y2 <= height - 24, (
                path.name, word.text, x1, y1, x2, y2)
    images = command("pdfimages", "-list", str(path))
    # Les deux emblèmes fournis sont des images, distinctes du sceau de l'école.
    assert len([line for line in images.splitlines() if re.match(r"^\s*\d+\s+\d+", line)]) >= 2, path.name
    for page_num in (range(1, count + 1) if "itm" in path.stem else {1, count}):
        subprocess.run(["pdftoppm", "-f", str(page_num), "-l", str(page_num), "-r", "130",
                        "-png", str(path), str(directory / (path.stem + "-apercu"))], check=True)
    print(f"OK {path.name}: {count} page(s) A4, texte dans le cadre, emblèmes présents.")
    return count, text


for stem, number in (("bulletin-rdc-23-branches", 23), ("bulletin-rdc-60-branches", 60),
                     ("bulletins-itm-deliberation", None), ("bulletin-itm-notes", None)):
    results = [inspect(directory / (stem + "-" + target + ".pdf")) for target in ("ordinateur", "telephone")]
    assert results[0][0] == results[1][0], stem
    if number is not None:
        for pages, text in results:
            names = re.findall(r"BRANCHE\s+(\d{2})", text)
            assert all(names.count(f"{i:02}") == 2 for i in range(1, number + 1)), (stem, names)
            assert "MAXIMA" in text and "POURCENTAGE" in text and "REPÊCHAGE" in text, stem
            if number == 23:
                assert pages == 2, stem
    elif stem == "bulletins-itm-deliberation":
        for pages, text in results:
            assert pages == 3 and text.count("TEST-DEMO") >= 3 and text.count("ANATOMIE") == 3, stem
            page_texts = [part for part in text.split("\f") if part.strip()]
            assert len(page_texts) == 3, stem
            for index, page_text in enumerate(page_texts):
                identity = page_text.split("Semestre 1", 1)[0]
                assert "MINISTERE DE LA SANTE PUBLIQUE" in identity and "ENSEIGNEMENT DE SCIENCE DE SANTE" in identity, stem
                assert "N° ID interne" not in page_text and "…" not in identity and "..." not in identity, stem
                # Les glyphes de chaque identifiant restent dans la ligne prévue, sans substitution.
                if index < 2:
                    code, matricule = (("A12B3C", "INF001"), ("H4J5K6", "INF002"))[index]
                    assert "PROVINCE DU HAUT-KATANGA" in identity and "INFIRMIÈRE" in identity, stem
                    assert matricule in identity and "TEST-001" in identity, stem
                    assert re.search(r"CODE\s*:\s*" + r"\s*".join(code) + r"\s*N° PERMANENT\s*:", identity), (stem, code)
                    if index == 1:
                        assert "ÉLÈVE SYNTHÉTIQUE AU NOM LONG TRÈS ACCENTUÉ" in identity, stem
                        assert re.search(r"N° PERMANENT\s*:\s*" + r"\s*".join("00123456789012") + r"\s*$", identity), stem
                    else:
                        assert re.search(r"N° PERMANENT\s*:\s*$", identity), stem
                else:
                    assert "ÉLÈVE SYNTHÉTIQUE SANS IDENTIFIANTS" in identity, stem
                    assert "INF001" not in identity and "INF002" not in identity and "TEST-001" not in identity, stem
                    assert re.search(r"CODE\s*:\s*N° PERMANENT\s*:\s*$", identity), stem
    else:
        for pages, text in results:
            assert pages == 1 and "PROVISOIRE" in text and "ANATOMIE" in text, stem
            assert "MINISTERE DE LA SANTE PUBLIQUE" in text and re.search(r"CODE\s*:\s*A\s*1\s*2\s*B\s*3\s*C", text), stem
