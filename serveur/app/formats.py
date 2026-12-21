"""Familles de formats et matrice de conversion selon les moteurs présents."""

from __future__ import annotations

import re
import shutil
import subprocess

# Extensions reconnues, par famille
IMAGES = {
    "jpg", "jpeg", "jfif", "png", "webp", "gif", "bmp", "tif", "tiff", "heic", "heif",
    "avif", "ico", "psd", "svg", "tga", "jxl",
}
RAW = {"dng", "cr2", "cr3", "nef", "arw", "orf", "rw2", "raf", "srw", "pef"}
PDF = {"pdf"}
DOCS_TEXTE = {"doc", "docx", "odt", "rtf", "txt", "wpd", "pages"}
TABLEURS = {"xls", "xlsx", "ods", "csv"}
PRESENTATIONS = {"ppt", "pptx", "odp", "pps", "ppsx", "key"}
BALISAGE = {"md", "markdown", "html", "htm", "rst", "org"}
EBOOKS = {"epub", "mobi", "azw", "azw3", "fb2", "lit", "pdb", "cbz"}
VIDEOS = {"mp4", "mov", "mkv", "avi", "webm", "wmv", "flv", "m4v", "3gp", "mpg", "mpeg", "ts", "mts", "m2ts"}
AUDIOS = {"mp3", "m4a", "aac", "wav", "flac", "ogg", "opus", "wma", "aiff", "aif", "amr", "m4b"}
DONNEES = {"json"}

SORTIES_IMAGES = ["jpg", "png", "webp", "avif", "gif", "tiff", "bmp", "ico", "pdf"]
SORTIES_PDF = ["docx", "odt", "txt", "png", "jpg"]
SORTIES_TEXTE = ["pdf", "docx", "odt", "rtf", "txt", "html", "epub"]
SORTIES_TABLEURS = ["xlsx", "ods", "csv", "pdf", "html", "json"]
SORTIES_PRESENTATIONS = ["pdf", "pptx", "odp"]
SORTIES_BALISAGE = ["docx", "odt", "html", "md", "txt", "epub", "pdf"]
SORTIES_EBOOKS = ["epub", "mobi", "azw3", "pdf", "docx", "txt", "fb2"]
SORTIES_VIDEOS = ["mp4", "mkv", "webm", "mov", "gif", "mp3", "m4a", "wav", "flac", "ogg", "opus"]
SORTIES_AUDIOS = ["mp3", "m4a", "wav", "flac", "ogg", "opus"]
SORTIES_DONNEES = ["csv", "xlsx"]

# Extensions qu'on n'accepte jamais en entrée (exécutables, scripts)
INTERDITES = {"exe", "dll", "bat", "cmd", "ps1", "vbs", "js", "jar", "msi", "scr", "com", "sh", "lnk"}


def normaliser(ext: str) -> str:
    ext = (ext or "").lower().lstrip(".").strip()
    return {"jpeg": "jpg", "jfif": "jpg", "tif": "tiff", "htm": "html", "markdown": "md", "aif": "aiff", "heif": "heic"}.get(ext, ext)


def famille(ext: str) -> str:
    e = (ext or "").lower().lstrip(".")
    for nom, ens in (
        ("image", IMAGES), ("raw", RAW), ("pdf", PDF), ("texte", DOCS_TEXTE), ("tableur", TABLEURS),
        ("presentation", PRESENTATIONS), ("balisage", BALISAGE), ("ebook", EBOOKS), ("video", VIDEOS),
        ("audio", AUDIOS), ("donnees", DONNEES),
    ):
        if e in ens:
            return nom
    return ""


class Moteurs:
    """Outils présents dans le conteneur (ou sur la machine de test)."""

    def __init__(self) -> None:
        self.magick = shutil.which("magick") or shutil.which("convert")
        self.magick7 = bool(shutil.which("magick"))
        self.ffmpeg = shutil.which("ffmpeg")
        self.ffprobe = shutil.which("ffprobe")
        self.soffice = shutil.which("soffice") or shutil.which("libreoffice")
        self.pandoc = shutil.which("pandoc")
        self.calibre = shutil.which("ebook-convert")
        self.gs = shutil.which("gs")
        self.pdftoppm = shutil.which("pdftoppm")
        self.pdftotext = shutil.which("pdftotext")
        self.img2pdf = shutil.which("img2pdf")
        self.exiftool = shutil.which("exiftool")
        self.rsvg = shutil.which("rsvg-convert")
        self.qpdf = shutil.which("qpdf")
        self.heif_convert = shutil.which("heif-convert") or shutil.which("heif-dec")
        self.dcraw = shutil.which("dcraw_emu")
        self.ocrmypdf = shutil.which("ocrmypdf")
        self.im_ecrit, self.im_lit = self._formats_im()

    def _formats_im(self) -> tuple[set, set]:
        """Formats qu'ImageMagick sait écrire et lire ici (AVIF et HEIC dépendent des greffons installés)."""
        if not self.magick:
            return set(), set()
        try:
            sortie = subprocess.run([self.magick, "-list", "format"], capture_output=True, timeout=30).stdout.decode("utf-8", "replace")
        except Exception:
            return set(), set()
        ecrit, lit = set(), set()
        for ligne in sortie.splitlines():
            mo = re.match(r"^\s*([A-Z0-9-]+)\*?\s+(?:\S+\s+)?([r-])([w-])[+-]", ligne)
            if mo:
                if mo.group(2) == "r":
                    lit.add(mo.group(1).lower())
                if mo.group(3) == "w":
                    ecrit.add(mo.group(1).lower())
        return ecrit, lit

    def liste(self) -> dict:
        return {
            "images": bool(self.magick),
            "video_audio": bool(self.ffmpeg and self.ffprobe),
            "bureautique": bool(self.soffice),
            "textes": bool(self.pandoc),
            "livres": bool(self.calibre),
            "pdf_compression": bool(self.gs),
            "pdf_images": bool(self.pdftoppm),
            "pdf_texte": bool(self.pdftotext),
            "metadonnees": bool(self.exiftool),
            "ocr": bool(self.ocrmypdf and self.pdftotext),
        }

    def sorties(self, ext: str) -> list[str]:
        """Formats de sortie possibles pour une extension, selon les moteurs présents."""
        e = normaliser(ext)
        f = famille(ext)
        res: list[str] = []
        if f in ("image", "raw") and self.magick:
            coders = {"jpg": "jpeg", "tiff": "tiff", "pdf": "pdf"}
            res = [x for x in SORTIES_IMAGES if x == "pdf" or coders.get(x, x) in self.im_ecrit]
            lisible = {"jpg": "jpeg", "heic": "heic", "svg": "svg"}.get(e, e)
            if f == "image" and e not in ("svg",) and self.im_lit and lisible not in self.im_lit:
                if not (e == "heic" and self.heif_convert):
                    res = []
            if e == "svg" and not self.rsvg:
                res = []
        elif f == "pdf":
            if self.soffice:
                res += ["docx", "odt"]
            if self.pdftotext:
                res.append("txt")
            if self.pdftoppm:
                res += ["png", "jpg"]
        elif f == "texte" and self.soffice:
            res = list(SORTIES_TEXTE)
        elif f == "tableur" and self.soffice:
            res = list(SORTIES_TABLEURS)
        elif f == "presentation" and self.soffice:
            res = list(SORTIES_PRESENTATIONS)
        elif f == "balisage" and self.pandoc:
            res = [s for s in SORTIES_BALISAGE if s != "pdf" or self.soffice]
        elif f == "ebook" and self.calibre:
            res = list(SORTIES_EBOOKS)
        elif f == "video" and self.ffmpeg:
            res = list(SORTIES_VIDEOS)
        elif f == "audio" and self.ffmpeg:
            res = list(SORTIES_AUDIOS)
        elif f == "donnees":
            res = ["csv"] + (["xlsx"] if self.soffice else [])
        return [s for s in res if s != e]

    def matrice(self) -> dict:
        toutes = (IMAGES | RAW | PDF | DOCS_TEXTE | TABLEURS | PRESENTATIONS | BALISAGE | EBOOKS | VIDEOS | AUDIOS | DONNEES)
        return {e: self.sorties(e) for e in sorted(toutes) if self.sorties(e)}
