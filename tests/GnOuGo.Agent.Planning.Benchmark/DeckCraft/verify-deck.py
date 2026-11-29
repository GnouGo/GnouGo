"""Independently inspect both OOXML files of the eight-slide qualification."""
import json
import hashlib
import runpy
import sys
import zipfile
from decimal import Decimal
from pathlib import Path
from xml.etree import ElementTree as ET

chart = runpy.run_path(str(Path(__file__).with_name("verify-chart.py")))
ns, rid, related, require = (chart[key] for key in ("NS", "RID", "related", "require"))
components = ("GnOuGo.Flow.Planning", "GnOuGo.Agent.Server", "GnOuGo.Flow.Core",
              "GnOuGo.Flow.Integrations", "GnOuGo.Flow.Persistence")


def inspect(path, title, quantities):
    with zipfile.ZipFile(path) as deck:
        presentation = "ppt/presentation.xml"
        ids = ET.fromstring(deck.read(presentation)).findall("p:sldIdLst/p:sldId", ns)
        require(len(ids) == 8, "Expected eight slides")
        parts = [related(deck, presentation, item.attrib[rid], "slide") for item in ids]
        slides = [ET.fromstring(deck.read(p)) for p in parts]
        texts = lambda node: ["".join(t.itertext()) for t in node.findall(".//a:t", ns)]
        require(title in texts(slides[0]), "Expected editable title on slide one")
        require(len(slides[1].findall(".//p:sp", ns)) >= 3, "Expected editable diagram objects")
        table, = slides[2].findall(".//a:tbl", ns)
        rows = [["".join(texts(cell)) for cell in row.findall("a:tc", ns)] for row in table.findall("a:tr", ns)]
        expected = [["Étape", "Dossiers", "Vérifiés"], ["Planification", "12", "10"], ["Validation", "18", "16"], ["Exécution", "24", "21"]]
        require(rows == expected, "Wrong native table values or column order")
        picture, = slides[4].findall(".//p:pic/p:blipFill/a:blip", ns)
        image = related(deck, parts[4], picture.attrib["{" + ns["r"] + "}embed"], "image")
        illustration = deck.read(image)
        require(illustration == Path(__file__).with_name("panel-k.png").read_bytes(), "Expected the supplied illustration")
        require(any(c in " ".join(texts(slides[5])).lower() for c in "àâçéèêëîôù"), "Missing accented example on slide six")
        require(len(slides[6].findall(".//p:sp", ns)) >= 2 and any(texts(slides[6])), "Missing editable release diagram or annotations")
        notes_sources = []
        for part in parts:
            folder, name = part.rsplit("/", 1)
            rels = ET.fromstring(deck.read(folder + "/_rels/" + name + ".rels"))
            notes, = (r for r in rels if r.get("Type") == ns["r"] + "/notesSlide")
            note = ET.fromstring(deck.read(related(deck, part, notes.get("Id"), "notesSlide")))
            bodies = [shape for shape in note.findall(".//p:sp", ns)
                      if shape.find("p:nvSpPr/p:nvPr/p:ph[@type='body']", ns) is not None]
            note_text = " ".join(t for body in bodies for t in texts(body))
            sources = [component for component in components if component in note_text]
            require(sources, "Missing component source in speaker notes on " + part)
            notes_sources.append(sources)
    result = chart["verify"](path, 3, None, "Dossiers", ["Nord", "Centre", "Sud"], [Decimal(x) for x in quantities])
    return dict(result, title=title, table=rows, illustration=image,
                illustration_sha256=hashlib.sha256(illustration).hexdigest(), notes_sources=notes_sources)


if __name__ == "__main__":
    root = Path(sys.argv[1])
    print(json.dumps({"before": inspect(root / "before.pptx", "GnOuGo en équipe", [12, 18, 24]),
                      "after": inspect(root / "after.pptx", "GnOuGo en équipe — édition révisée", [12, 20, 24])}, indent=2))
