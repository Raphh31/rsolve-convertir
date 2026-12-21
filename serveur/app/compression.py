"""Compression jusqu'à une taille maximale (en octets), pour tous les types de fichiers courants."""

from __future__ import annotations

import zipfile
from pathlib import Path

from .conversions import entree_im, magick_cmd, preparer_image
from .formats import Moteurs, famille, normaliser
from .outils import ErreurConversion, duree_media, executer, flux_media

# Formats bureautiques et livres qui sont en fait des ZIP : on recompresse les images qu'ils contiennent
ZIPS_DOCUMENTS = {"docx", "xlsx", "pptx", "odt", "ods", "odp", "epub"}
IMAGES_INTERNES = {".jpg", ".jpeg", ".png"}


class Resultat:
    def __init__(self, fichier: Path, avant: int, note: str = "") -> None:
        self.fichier = fichier
        self.avant = avant
        self.apres = fichier.stat().st_size
        self.note = note

    def atteint(self, cible: int) -> bool:
        return self.apres <= cible


def compresser(m: Moteurs, src: Path, cible: int, travail: Path, nom: str = "fichier") -> Resultat:
    avant = src.stat().st_size
    if avant <= cible:
        return Resultat(src, avant, "Le fichier fait déjà moins que la taille demandée")
    sortie = travail / "compresse"
    sortie.mkdir(exist_ok=True)
    ext = normaliser(src.suffix)
    f = famille(src.suffix)
    if f in ("image", "raw"):
        if not m.magick:
            raise ErreurConversion("Compression d'images indisponible sur ce serveur.", 501)
        return image(m, src, cible, travail, sortie, avant)
    if f == "pdf":
        return pdf(m, src, cible, travail, sortie, avant)
    if f == "video":
        if not m.ffmpeg:
            raise ErreurConversion("Compression vidéo indisponible sur ce serveur.", 501)
        return video(m, src, cible, travail, sortie, avant)
    if f == "audio":
        if not m.ffmpeg:
            raise ErreurConversion("Compression audio indisponible sur ce serveur.", 501)
        return audio(m, src, cible, travail, sortie, avant)
    if ext in ZIPS_DOCUMENTS and m.magick:
        res = document_zip(m, src, cible, travail, sortie, avant)
        if res.atteint(cible):
            return res
    return archive(src, sortie, avant, nom)


def meilleur(essais: list[Path], cible: int) -> tuple[Path, bool]:
    ok = [e for e in essais if e.exists() and e.stat().st_size <= cible]
    if ok:
        return max(ok, key=lambda e: e.stat().st_size), True
    existants = [e for e in essais if e.exists()]
    if not existants:
        raise ErreurConversion("La compression n'a rien produit.")
    return min(existants, key=lambda e: e.stat().st_size), False


# ---------------------------------------------------------------- images

def a_transparence(m: Moteurs, src: Path, ext: str, travail: Path) -> bool:
    try:
        sortie = executer(magick_cmd(m) + [entree_im(src, ext), "-format", "%[opaque]", "info:"], 120, travail)
        return sortie.strip().lower().startswith("false")
    except ErreurConversion:
        return False


def image(m: Moteurs, src: Path, cible: int, travail: Path, sortie: Path, avant: int) -> Resultat:
    src, ext = preparer_image(m, src, travail)
    vers = "webp" if ext == "webp" or a_transparence(m, src, ext, travail) else "jpg"
    coder = "jpeg" if vers == "jpg" else "webp"
    essais: list[Path] = []
    plan = [(1.0, q) for q in (85, 75, 65, 55, 45)] + [(e, q) for e in (0.8, 0.65, 0.5, 0.4, 0.3, 0.2) for q in (70, 50)]
    for i, (echelle, qualite) in enumerate(plan):
        out = sortie / f"essai-{i:02d}.{vers}"
        args = magick_cmd(m) + [entree_im(src, ext), "-auto-orient", "-strip"]
        if echelle < 1:
            args += ["-resize", f"{echelle * 100:.0f}%"]
        if vers == "jpg":
            args += ["-background", "white", "-alpha", "remove", "-alpha", "off", "-sampling-factor", "4:2:0"]
        args += ["-quality", str(qualite), f"{coder}:{out}"]
        executer(args, 300, travail)
        essais.append(out)
        if out.stat().st_size <= cible:
            break
    fichier, ok = meilleur(essais, cible)
    note = "" if ok else "Taille demandée impossible à atteindre, voici le plus léger obtenu"
    return Resultat(fichier, avant, note)


# ---------------------------------------------------------------- PDF

def pdf(m: Moteurs, src: Path, cible: int, travail: Path, sortie: Path, avant: int) -> Resultat:
    essais: list[Path] = []
    if m.gs:
        reglages = [
            ["-dPDFSETTINGS=/ebook"],
            ["-dPDFSETTINGS=/screen"],
        ]
        for dpi, q in ((60, 50), (45, 40)):
            reglages.append([
                "-dPDFSETTINGS=/screen", "-dDownsampleColorImages=true", "-dDownsampleGrayImages=true",
                f"-dColorImageResolution={dpi}", f"-dGrayImageResolution={dpi}", "-dColorImageDownsampleThreshold=1.0",
                "-dGrayImageDownsampleThreshold=1.0", "-dAutoFilterColorImages=false", "-dAutoFilterGrayImages=false",
                "-dColorImageFilter=/DCTEncode", "-dGrayImageFilter=/DCTEncode", f"-dJPEGQ={q}",
            ])
        for i, r in enumerate(reglages):
            out = sortie / f"essai-{i}.pdf"
            executer([m.gs, "-sDEVICE=pdfwrite", "-dCompatibilityLevel=1.5", "-dNOPAUSE", "-dBATCH", "-dQUIET",
                      "-dSAFER", "-dDetectDuplicateImages=true"] + r + [f"-sOutputFile={out}", str(src)], 900, travail)
            essais.append(out)
            if out.stat().st_size <= cible:
                return Resultat(out, avant)
    # Dernier recours : pages transformées en images (le texte n'est plus sélectionnable)
    if m.pdftoppm and m.img2pdf:
        for i, (dpi, q) in enumerate(((110, 60), (90, 50), (72, 40), (60, 35))):
            pages = travail / f"raster-{i}"
            pages.mkdir()
            executer([m.pdftoppm, "-r", str(dpi), "-jpeg", "-jpegopt", f"quality={q}", str(src), str(pages / "p")], 900, travail)
            out = sortie / f"raster-{i}.pdf"
            executer([m.img2pdf] + [str(p) for p in sorted(pages.iterdir())] + ["-o", str(out)], 300, travail)
            essais.append(out)
            if out.stat().st_size <= cible:
                return Resultat(out, avant, "Pages transformées en images : le texte n'est plus sélectionnable")
    if not essais:
        raise ErreurConversion("Compression des PDF indisponible sur ce serveur.", 501)
    fichier, _ = meilleur(essais, cible)
    return Resultat(fichier, avant, "Taille demandée impossible à atteindre, voici le plus léger obtenu")


# ---------------------------------------------------------------- vidéo

def video(m: Moteurs, src: Path, cible: int, travail: Path, sortie: Path, avant: int) -> Resultat:
    duree = duree_media(m.ffprobe, src)
    if duree <= 0:
        raise ErreurConversion("Durée de la vidéo illisible.")
    info = flux_media(m.ffprobe, src)
    if not info["video"]:
        return audio(m, src, cible, travail, sortie, avant)
    total_kbps = cible * 8 * 0.95 / duree / 1000
    audio_kbps = 96 if total_kbps > 800 else (64 if total_kbps > 300 else 32)
    if not info["audio"]:
        audio_kbps = 0
    essais: list[Path] = []
    facteur = 1.0
    for tentative in range(2):
        video_kbps = int((total_kbps - audio_kbps) * facteur)
        if video_kbps < 60:
            mini = (60 + audio_kbps) * 1000 * duree / 8 / 0.95 / 1024 / 1024
            raise ErreurConversion(f"Taille trop petite pour une vidéo de cette durée (minimum : environ {mini:.0f} Mo).")
        hauteur = 1080 if video_kbps >= 2500 else (720 if video_kbps >= 1000 else (480 if video_kbps >= 400 else 360))
        filtre = f"scale=-2:'min({hauteur},ih)'"
        journal = travail / f"passe-{tentative}"
        out = sortie / f"essai-{tentative}.mp4"
        commun = [m.ffmpeg, "-hide_banner", "-nostdin", "-y", "-i", str(src), "-map", "0:v:0", "-vf", filtre,
                  "-c:v", "libx264", "-preset", "medium", "-b:v", f"{video_kbps}k", "-maxrate", f"{int(video_kbps * 1.5)}k",
                  "-bufsize", f"{video_kbps * 2}k", "-pix_fmt", "yuv420p", "-passlogfile", str(journal)]
        executer(commun + ["-pass", "1", "-an", "-f", "null", "-"], 7200, travail)
        piste_son = ["-map", "0:a:0", "-c:a", "aac", "-b:a", f"{audio_kbps}k"] if audio_kbps else []
        executer(commun + ["-pass", "2"] + piste_son + ["-map_metadata", "-1", "-movflags", "+faststart", str(out)], 7200, travail)
        essais.append(out)
        if out.stat().st_size <= cible:
            break
        facteur = 0.85 * cible / out.stat().st_size
    fichier, ok = meilleur(essais, cible)
    return Resultat(fichier, avant, "" if ok else "Taille demandée impossible à atteindre, voici le plus léger obtenu")


# ---------------------------------------------------------------- audio

def audio(m: Moteurs, src: Path, cible: int, travail: Path, sortie: Path, avant: int) -> Resultat:
    duree = duree_media(m.ffprobe, src)
    kbps = int(cible * 8 * 0.97 / duree / 1000)
    if kbps < 24:
        mini = 24 * 1000 * duree / 8 / 0.97 / 1024 / 1024
        raise ErreurConversion(f"Taille trop petite pour ce son (minimum : environ {mini:.1f} Mo).")
    kbps = min(kbps, 320)
    ext = normaliser(src.suffix)
    if ext == "mp3":
        out, codec = sortie / "resultat.mp3", ["-c:a", "libmp3lame"]
    else:
        out, codec = sortie / "resultat.m4a", ["-c:a", "aac"]
    executer([m.ffmpeg, "-hide_banner", "-nostdin", "-y", "-i", str(src), "-vn", "-map", "0:a:0"] + codec +
             ["-b:a", f"{kbps}k", "-map_metadata", "-1", str(out)], 3600, travail)
    note = "" if out.stat().st_size <= cible else "Taille demandée impossible à atteindre, voici le plus léger obtenu"
    return Resultat(out, avant, note)


# ---------------------------------------------------------------- Word, PowerPoint, EPUB…

def recompresser_image_interne(m: Moteurs, donnees: bytes, nom: str, largeur: int, qualite: int, travail: Path) -> bytes:
    ext = Path(nom).suffix.lower()
    tmp_in = travail / ("interne-in" + ext)
    tmp_out = travail / ("interne-out" + ext)
    tmp_in.write_bytes(donnees)
    coder = "jpeg" if ext in (".jpg", ".jpeg") else "png"
    args = magick_cmd(m) + [f"{coder}:{tmp_in}[0]", "-strip", "-resize", f"{largeur}x{largeur}>"]
    args += ["-quality", str(qualite)] if coder == "jpeg" else ["-define", "png:compression-level=9"]
    try:
        executer(args + [f"{coder}:{tmp_out}"], 120, travail)
        nouveau = tmp_out.read_bytes()
        return nouveau if len(nouveau) < len(donnees) else donnees
    except ErreurConversion:
        return donnees


def document_zip(m: Moteurs, src: Path, cible: int, travail: Path, sortie: Path, avant: int) -> Resultat:
    try:
        zin = zipfile.ZipFile(src)
    except zipfile.BadZipFile:
        raise ErreurConversion("Document abîmé ou protégé par mot de passe.")
    essais: list[Path] = []
    with zin:
        entrees = zin.infolist()
        for i, (largeur, qualite) in enumerate(((1920, 80), (1600, 70), (1280, 60), (1024, 50), (800, 40))):
            out = sortie / f"essai-{i}{src.suffix.lower()}"
            with zipfile.ZipFile(out, "w") as zout:
                for e in entrees:
                    donnees = zin.read(e.filename)
                    if Path(e.filename).suffix.lower() in IMAGES_INTERNES and len(donnees) > 30_000:
                        donnees = recompresser_image_interne(m, donnees, e.filename, largeur, qualite, travail)
                    # ODF et EPUB exigent « mimetype » en premier et non compressé
                    mode = zipfile.ZIP_STORED if e.filename == "mimetype" else zipfile.ZIP_DEFLATED
                    info = zipfile.ZipInfo(e.filename, date_time=e.date_time)
                    info.compress_type = mode
                    info.external_attr = e.external_attr
                    zout.writestr(info, donnees, compresslevel=9 if mode == zipfile.ZIP_DEFLATED else None)
            essais.append(out)
            if out.stat().st_size <= cible:
                break
    fichier, ok = meilleur(essais, cible)
    return Resultat(fichier, avant, "Images du document allégées" if ok else
                    "Taille demandée impossible à atteindre, voici le plus léger obtenu")


# ---------------------------------------------------------------- autres fichiers

def archive(src: Path, sortie: Path, avant: int, nom: str) -> Resultat:
    out = sortie / "resultat.zip"
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        z.write(src, nom)
    if out.stat().st_size >= avant:
        raise ErreurConversion("Ce type de fichier ne se compresse pas davantage.")
    return Resultat(out, avant, "Fichier rangé dans un ZIP compressé")
