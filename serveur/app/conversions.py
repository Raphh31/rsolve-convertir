"""Conversions : chaque famille de formats a son moteur."""

from __future__ import annotations

import csv
import io
import json
import zipfile
from pathlib import Path

from .formats import Moteurs, famille, normaliser, RAW
from .outils import ErreurConversion, executer, flux_media, duree_media, unique

# Coder ImageMagick forcé selon l'extension : le fichier est lu comme ce qu'il dit être,
# jamais deviné à partir de son contenu (protège contre les fichiers piégés).
CODERS_IM = {
    "jpg": "jpeg", "jpeg": "jpeg", "jfif": "jpeg", "png": "png", "webp": "webp", "gif": "gif", "bmp": "bmp",
    "tif": "tiff", "tiff": "tiff", "heic": "heic", "heif": "heic", "avif": "avif", "ico": "ico", "psd": "psd",
    "tga": "tga", "jxl": "jxl",
}

FILTRES_LO = {
    "pdf": "pdf",
    "docx": "docx:MS Word 2007 XML",
    "odt": "odt",
    "rtf": "rtf",
    "txt": "txt:Text (encoded):UTF8",
    "html": "html",
    "epub": "epub",
    "xlsx": "xlsx:Calc MS Excel 2007 XML",
    "ods": "ods",
    "csv": "csv:Text - txt - csv (StarCalc):44,34,76,1",
    "pptx": "pptx:Impress MS PowerPoint 2007 XML",
    "odp": "odp",
}

PANDOC_ENTREE = {"md": "markdown", "html": "html", "rst": "rst", "org": "org"}
PANDOC_SORTIE = {"docx": "docx", "odt": "odt", "html": "html", "md": "gfm", "txt": "plain", "epub": "epub"}


class Options:
    def __init__(self, qualite: int | None = None, largeur_max: int | None = None, nettoyer: bool = True,
                 debut: float | None = None, duree: float | None = None) -> None:
        self.qualite = max(1, min(100, qualite)) if qualite else None
        self.largeur_max = max(16, min(20000, largeur_max)) if largeur_max else None
        self.nettoyer = nettoyer
        self.debut = debut if debut and debut > 0 else None
        self.duree = duree if duree and duree > 0 else None


def convertir(m: Moteurs, src: Path, vers: str, travail: Path, opt: Options) -> tuple[Path, str]:
    """Convertit src vers l'extension demandée. Renvoie (fichier produit, note éventuelle)."""
    ext = normaliser(src.suffix)
    vers = normaliser(vers)
    if vers not in m.sorties(ext):
        raise ErreurConversion(f"Conversion {ext.upper()} vers {vers.upper()} non disponible sur ce serveur.", 415)
    sortie = travail / "sortie"
    sortie.mkdir(exist_ok=True)
    f = famille(src.suffix)
    if f in ("image", "raw"):
        return image(m, src, vers, travail, sortie, opt), ""
    if f == "pdf":
        return pdf(m, src, vers, travail, sortie)
    if f == "tableur" and vers == "json":
        return tableur_vers_json(m, src, travail, sortie), ""
    if f in ("texte", "tableur", "presentation"):
        return libreoffice(m, src, vers, travail, sortie), ""
    if f == "balisage":
        return balisage(m, src, vers, travail, sortie), ""
    if f == "ebook":
        return livre(m, src, vers, travail, sortie), ""
    if f in ("video", "audio"):
        return media(m, src, vers, travail, sortie, opt)
    if f == "donnees":
        return donnees(m, src, vers, travail, sortie), ""
    raise ErreurConversion("Format non reconnu.", 415)


# ---------------------------------------------------------------- images

def magick_cmd(m: Moteurs) -> list[str]:
    return [m.magick]


def entree_im(fichier: Path, ext: str, premiere_image: bool = True) -> str:
    coder = CODERS_IM.get(ext.lower()) or (ext.lower() if ext.lower() in RAW else "")
    chemin = str(fichier) + ("[0]" if premiere_image else "")
    return f"{coder}:{chemin}" if coder else chemin


def preparer_image(m: Moteurs, src: Path, travail: Path) -> tuple[Path, str]:
    """Ramène les formats que ImageMagick lit mal (SVG, HEIC sans greffon, RAW) vers un PNG/TIFF intermédiaire."""
    ext = src.suffix.lower().lstrip(".")
    if ext == "svg":
        if not m.rsvg:
            raise ErreurConversion("Lecture des SVG indisponible sur ce serveur.", 501)
        png = travail / "svg.png"
        executer([m.rsvg, "-f", "png", "-o", str(png), str(src)], 120, travail)
        return png, "png"
    if ext in ("heic", "heif") and m.heif_convert:
        # On tente d'abord ImageMagick ; libheif sert de secours
        try:
            executer(magick_cmd(m) + [entree_im(src, ext), "-format", "%w", "info:"], 60, travail)
        except ErreurConversion:
            jpg = travail / "heic.png"
            executer([m.heif_convert, str(src), str(jpg)], 300, travail)
            return jpg, "png"
    if ext in RAW and m.dcraw:
        try:
            executer(magick_cmd(m) + [entree_im(src, ext), "-format", "%w", "info:"], 120, travail)
        except ErreurConversion:
            executer([m.dcraw, "-T", "-w", str(src)], 600, travail)
            tiff = src.with_suffix(src.suffix + ".tiff")
            if not tiff.exists():
                raise ErreurConversion("Photo RAW illisible.")
            return tiff, "tiff"
    return src, ext


def image(m: Moteurs, src: Path, vers: str, travail: Path, sortie: Path, opt: Options) -> Path:
    src, ext = preparer_image(m, src, travail)
    multi = vers in ("gif", "webp", "tiff") and ext in ("gif", "webp", "tiff")
    args = magick_cmd(m) + [entree_im(src, ext, premiere_image=not multi), "-auto-orient"]
    if opt.nettoyer:
        args.append("-strip")
    if opt.largeur_max:
        args += ["-resize", f"{opt.largeur_max}x{opt.largeur_max}>"]

    if vers == "pdf":
        png = travail / "pour-pdf.png"
        executer(args + ["-background", "white", "-alpha", "remove", "-alpha", "off", f"png:{png}"], 300, travail)
        out = sortie / "resultat.pdf"
        if m.img2pdf:
            executer([m.img2pdf, str(png), "-o", str(out)], 300, travail)
        else:
            executer(magick_cmd(m) + [f"png:{png}", f"pdf:{out}"], 300, travail)
        return out

    if vers in ("jpg", "bmp"):
        args += ["-background", "white", "-alpha", "remove", "-alpha", "off"]
    if vers == "ico":
        args += ["-resize", "256x256>", "-define", "icon:auto-resize=256,128,64,48,32,16"]
    if vers in ("jpg", "webp", "avif"):
        args += ["-quality", str(opt.qualite or (85 if vers != "avif" else 60))]
    if vers == "png":
        args += ["-define", "png:compression-level=9"]
    out = sortie / f"resultat.{vers}"
    coder = {"jpg": "jpeg", "tiff": "tiff"}.get(vers, vers)
    executer(args + [f"{coder}:{out}"], 600, travail)
    return unique(list(sortie.glob("resultat*")))


# ---------------------------------------------------------------- PDF

def pdf(m: Moteurs, src: Path, vers: str, travail: Path, sortie: Path) -> tuple[Path, str]:
    if vers == "txt":
        out = sortie / "resultat.txt"
        executer([m.pdftotext, "-layout", "-enc", "UTF-8", str(src), str(out)], 300, travail)
        return out, ""
    if vers in ("png", "jpg"):
        pages = travail / "pages"
        pages.mkdir()
        args = [m.pdftoppm, "-r", "150"]
        args += ["-jpeg", "-jpegopt", "quality=88"] if vers == "jpg" else ["-png"]
        executer(args + [str(src), str(pages / "page")], 900, travail)
        produits = sorted(pages.iterdir())
        if not produits:
            raise ErreurConversion("Aucune page n'a pu être extraite.")
        if len(produits) == 1:
            out = sortie / f"resultat.{vers}"
            produits[0].rename(out)
            return out, ""
        out = sortie / "resultat.zip"
        with zipfile.ZipFile(out, "w", zipfile.ZIP_STORED) as z:
            for i, p in enumerate(produits, 1):
                z.write(p, f"page-{i:03d}.{vers}")
        return out, f"{len(produits)} pages, rangées dans un ZIP"
    # PDF vers Word/ODT : import Draw de LibreOffice, mise en page approximative
    out = libreoffice(m, src, vers, travail, sortie, filtre_entree="writer_pdf_import")
    return out, "Mise en page approximative : un PDF n'est pas fait pour être modifié"


# ---------------------------------------------------------------- bureautique

def separateur_csv(src: Path) -> int:
    try:
        extrait = src.read_bytes()[:20000].decode("utf-8", "replace")
        return ord(csv.Sniffer().sniff(extrait, delimiters=",;\t|").delimiter)
    except Exception:
        return 44


def libreoffice(m: Moteurs, src: Path, vers: str, travail: Path, sortie: Path, filtre_entree: str | None = None) -> Path:
    profil = travail / "profil-lo"
    profil.mkdir(exist_ok=True)
    args = [m.soffice, f"-env:UserInstallation={profil.as_uri()}", "--headless", "--invisible", "--norestore",
            "--nolockcheck", "--nodefault", "--nofirststartwizard"]
    ext = normaliser(src.suffix)
    if filtre_entree:
        args.append(f"--infilter={filtre_entree}")
    elif ext == "csv":
        args.append(f"--infilter=CSV:{separateur_csv(src)},34,76,1")
    elif ext == "txt":
        args.append("--infilter=Text (encoded):UTF8")
    args += ["--convert-to", FILTRES_LO[vers], "--outdir", str(sortie), str(src)]
    executer(args, 600, travail)
    produits = [p for p in sortie.iterdir() if p.suffix.lower() == "." + vers]
    return unique(produits)


# ---------------------------------------------------------------- Markdown, HTML…

def neutraliser_ast(noeud):
    """Retire du document toute référence à un fichier ou une adresse externe (images, HTML brut).

    Sans ça, un Markdown ou un HTML piégé (<img src="/etc/passwd">) ferait embarquer un fichier
    du serveur dans le document produit, ou lui ferait télécharger une adresse du réseau.
    """
    if isinstance(noeud, list):
        return [neutraliser_ast(n) for n in noeud if not (isinstance(n, dict) and n.get("t") in ("RawBlock", "RawInline"))]
    if isinstance(noeud, dict):
        if noeud.get("t") == "Image" and isinstance(noeud.get("c"), list) and len(noeud["c"]) == 3:
            attr, legende, (url, titre) = noeud["c"]
            if not str(url).startswith("data:"):
                return {"t": "Span", "c": [attr, neutraliser_ast(legende)]}
        return {k: neutraliser_ast(v) for k, v in noeud.items()}
    return noeud


def balisage(m: Moteurs, src: Path, vers: str, travail: Path, sortie: Path) -> Path:
    ext = normaliser(src.suffix)
    cible = "docx" if vers == "pdf" else vers
    out = sortie / f"resultat.{cible}"
    # 1. Lecture en mode bac à sable vers l'arbre du document (JSON)
    ast = travail / "document.json"
    executer([m.pandoc, "--sandbox", "-f", PANDOC_ENTREE[ext], "-t", "json", "-o", str(ast), str(src)], 300, travail)
    # 2. On retire toute référence externe, 3. on écrit le format demandé
    try:
        arbre = json.loads(ast.read_text(encoding="utf-8"))
    except Exception:
        raise ErreurConversion("Document illisible.")
    arbre["blocks"] = neutraliser_ast(arbre.get("blocks", []))
    ast.write_text(json.dumps(arbre, ensure_ascii=False), encoding="utf-8")
    args = [m.pandoc, "-f", "json", "-t", PANDOC_SORTIE[cible], "-o", str(out), "--resource-path", str(travail / "vide")]
    if cible in ("html", "epub"):
        args += ["--standalone", "--metadata", "title=Document"]
    executer(args + [str(ast)], 300, travail)
    if vers == "pdf":
        intermediaire = travail / "intermediaire.docx"
        out.rename(intermediaire)
        return libreoffice(m, intermediaire, "pdf", travail, sortie)
    return out


# ---------------------------------------------------------------- livres numériques

def livre(m: Moteurs, src: Path, vers: str, travail: Path, sortie: Path) -> Path:
    out = sortie / f"resultat.{vers}"
    args = [m.calibre, str(src), str(out)]
    if vers == "pdf":
        args += ["--paper-size", "a4"]
    executer(args, 900, travail)
    if not out.exists():
        raise ErreurConversion("Calibre n'a produit aucun fichier.")
    return out


# ---------------------------------------------------------------- vidéo et audio

def media(m: Moteurs, src: Path, vers: str, travail: Path, sortie: Path, opt: Options) -> tuple[Path, str]:
    info = flux_media(m.ffprobe, src)
    args = [m.ffmpeg, "-hide_banner", "-nostdin", "-y"]
    if opt.debut:
        args += ["-ss", f"{opt.debut:.3f}"]
    args += ["-i", str(src)]
    if opt.duree:
        args += ["-t", f"{opt.duree:.3f}"]
    if opt.nettoyer:
        args += ["-map_metadata", "-1", "-map_chapters", "-1", "-fflags", "+bitexact"]
    note = ""
    out = sortie / f"resultat.{vers}"
    h264 = ["-c:v", "libx264", "-preset", "veryfast", "-crf", "23", "-pix_fmt", "yuv420p"]

    if vers in ("mp4", "mov"):
        if not info["video"]:
            raise ErreurConversion("Ce fichier ne contient pas d'image vidéo.")
        args += ["-map", "0:v:0", "-map", "0:a:0?"]
        if info["video"] == "h264" and info["audio"] in ("aac", "mp3", ""):
            args += ["-c", "copy"]
            note = "Vidéo recopiée sans perte (déjà en H.264)"
        else:
            args += h264 + ["-c:a", "aac", "-b:a", "160k"]
        if vers == "mp4":
            args += ["-movflags", "+faststart"]
    elif vers == "mkv":
        args += ["-map", "0:v:0?", "-map", "0:a?", "-c", "copy"]
    elif vers == "webm":
        args += ["-map", "0:v:0", "-map", "0:a:0?", "-c:v", "libvpx-vp9", "-crf", "33", "-b:v", "0",
                 "-row-mt", "1", "-deadline", "good", "-cpu-used", "4", "-c:a", "libopus", "-b:a", "128k"]
    elif vers == "gif":
        if not opt.duree and duree_media(m.ffprobe, src) - (opt.debut or 0) > 30:
            args += ["-t", "30"]
            note = "GIF limité aux 30 premières secondes"
        args += ["-an", "-vf", "fps=12,scale='min(480,iw)':-2:flags=lanczos,split[a][b];"
                 "[a]palettegen=stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=4", "-loop", "0"]
    else:
        if not info["audio"]:
            raise ErreurConversion("Ce fichier ne contient pas de son.")
        args += ["-vn", "-map", "0:a:0"]
        args += {
            "mp3": ["-c:a", "libmp3lame", "-q:a", "2"],
            "m4a": ["-c:a", "aac", "-b:a", "192k"],
            "wav": ["-c:a", "pcm_s16le"],
            "flac": ["-c:a", "flac"],
            "ogg": ["-c:a", "libvorbis", "-q:a", "5"],
            "opus": ["-c:a", "libopus", "-b:a", "128k"],
        }[vers]
    executer(args + [str(out)], 7200, travail)
    return out, note


# ---------------------------------------------------------------- données

def lire_json_en_lignes(src: Path) -> tuple[list[str], list[list[str]]]:
    try:
        data = json.loads(src.read_text(encoding="utf-8-sig"))
    except Exception:
        raise ErreurConversion("JSON illisible.")
    if isinstance(data, dict):
        # {"cle": [...]} avec une seule liste : on prend la liste, sinon une ligne
        listes = [v for v in data.values() if isinstance(v, list)]
        data = listes[0] if len(listes) == 1 else [data]
    if not isinstance(data, list):
        raise ErreurConversion("Le JSON doit contenir une liste d'objets.")
    if all(isinstance(x, list) for x in data):
        return [], [[cellule(v) for v in ligne] for ligne in data]
    entetes: list[str] = []
    for x in data:
        if isinstance(x, dict):
            for k in x:
                if k not in entetes:
                    entetes.append(str(k))
    lignes = [[cellule(x.get(k)) if isinstance(x, dict) else cellule(x) for k in entetes] for x in data]
    return entetes, lignes


def cellule(v) -> str:
    if v is None:
        return ""
    if isinstance(v, (dict, list)):
        return json.dumps(v, ensure_ascii=False)
    if isinstance(v, bool):
        return "vrai" if v else "faux"
    return str(v)


def csv_vers_json(src: Path, out: Path) -> None:
    texte = src.read_bytes().decode("utf-8-sig", "replace")
    try:
        dialecte = csv.Sniffer().sniff(texte[:20000], delimiters=",;\t|")
    except Exception:
        dialecte = csv.excel
    lecteur = csv.DictReader(io.StringIO(texte), dialect=dialecte)
    out.write_text(json.dumps(list(lecteur), ensure_ascii=False, indent=2), encoding="utf-8")


def donnees(m: Moteurs, src: Path, vers: str, travail: Path, sortie: Path) -> Path:
    entetes, lignes = lire_json_en_lignes(src)
    csv_out = (travail if vers != "csv" else sortie) / "resultat.csv"
    with open(csv_out, "w", encoding="utf-8", newline="") as f:
        w = csv.writer(f)
        if entetes:
            w.writerow(entetes)
        w.writerows(lignes)
    if vers == "csv":
        return csv_out
    return libreoffice(m, csv_out, vers, travail, sortie)


def tableur_vers_json(m: Moteurs, src: Path, travail: Path, sortie: Path) -> Path:
    if normaliser(src.suffix) == "csv":
        csv_in = src
    else:
        inter = travail / "inter"
        inter.mkdir(exist_ok=True)
        csv_in = libreoffice(m, src, "csv", travail, inter)
    out = sortie / "resultat.json"
    csv_vers_json(csv_in, out)
    return out
