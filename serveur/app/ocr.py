"""OCR : PDF scanné ou photo de document -> PDF où l'on peut chercher et copier le texte (OCRmyPDF + Tesseract)."""

from __future__ import annotations

from pathlib import Path

from . import conversions
from .formats import Moteurs, famille
from .outils import ErreurConversion, executer


def ocr(m: Moteurs, src: Path, travail: Path, sortie: str) -> Path:
    if not (m.ocrmypdf and m.pdftotext):
        raise ErreurConversion("OCR indisponible sur ce serveur.", 501)
    f = famille(src.suffix)
    if f in ("image", "raw"):
        inter = travail / "image-en-pdf"
        inter.mkdir()
        pdf = conversions.image(m, src, "pdf", travail, inter, conversions.Options(nettoyer=True))
    elif f == "pdf":
        pdf = src
    else:
        raise ErreurConversion("L'OCR se fait sur les images et les PDF.", 415)
    out = travail / "ocr.pdf"
    # --skip-text : les pages qui ont déjà du texte sont laissées telles quelles
    executer([m.ocrmypdf, "-l", "fra+eng", "--skip-text", "--output-type", "pdf", "--optimize", "0", "--jobs", "2",
              "--quiet", str(pdf), str(out)], 3600, travail)
    if sortie == "txt":
        txt = travail / "ocr.txt"
        executer([m.pdftotext, "-layout", "-enc", "UTF-8", str(out), str(txt)], 300, travail)
        return txt
    return out
