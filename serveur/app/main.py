"""Rsolve Convertir Serveur : API de conversion pour Rsolve Lab.

Les fichiers arrivent, sont convertis dans un dossier de travail à usage unique,
repartent, et le dossier est effacé aussitôt. Rien n'est gardé sur le serveur.
"""

from __future__ import annotations

import asyncio
import hmac
import logging
import mimetypes
import os
import re
import shutil
import tempfile
import time
import unicodedata
import zipfile
from collections import defaultdict, deque
from contextlib import asynccontextmanager
from pathlib import Path
from urllib.parse import quote

from fastapi import FastAPI, Query, Request
from fastapi.responses import FileResponse, JSONResponse
from starlette.background import BackgroundTask
from starlette.concurrency import run_in_threadpool

from . import compression, conversions, ocr as moteur_ocr
from .formats import INTERDITES, Moteurs, famille, normaliser
from .outils import ErreurConversion, executer

VERSION = "1.0.0"

CLE = os.environ.get("RSOLVE_CLE", "")
TAILLE_MAX = int(os.environ.get("RSOLVE_TAILLE_MAX_MO", "2048")) * 1024 * 1024
TRAVAUX = max(1, int(os.environ.get("RSOLVE_TRAVAUX", "2")))
DOSSIER = Path(os.environ.get("RSOLVE_DOSSIER_TRAVAIL", Path(tempfile.gettempdir()) / "rsolve"))
DOCS = os.environ.get("RSOLVE_DOCS", "1") == "1"

log = logging.getLogger("rsolve")
logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(message)s")

if len(CLE) < 24:
    raise SystemExit("RSOLVE_CLE manquante ou trop courte (24 caractères minimum). Voir .env.exemple.")



@asynccontextmanager
async def cycle_de_vie(_app):
    demarrage()
    yield


app = FastAPI(
    lifespan=cycle_de_vie,
    title="Rsolve Convertir Serveur",
    version=VERSION,
    description="Conversion de fichiers sur Rsolve Lab. Clé à passer dans l'en-tête X-Api-Key.",
    docs_url="/docs" if DOCS else None,
    redoc_url=None,
    openapi_url="/openapi.json" if DOCS else None,
)
moteurs = Moteurs()
file_attente = asyncio.Semaphore(TRAVAUX)
echecs: dict[str, deque] = defaultdict(deque)


def demarrage() -> None:
    DOSSIER.mkdir(parents=True, exist_ok=True)
    os.chmod(DOSSIER, 0o700)
    # Restes d'un arrêt brutal : on efface tout ce qui traîne
    for d in DOSSIER.iterdir():
        shutil.rmtree(d, ignore_errors=True)
    log.info("Rsolve Convertir Serveur %s prêt, moteurs : %s", VERSION,
             ", ".join(k for k, v in moteurs.liste().items() if v) or "aucun")


# ---------------------------------------------------------------- sécurité

def ip_client(request: Request) -> str:
    return request.client.host if request.client else "?"


def verifier_cle(request: Request) -> JSONResponse | None:
    ip = ip_client(request)
    maintenant = time.monotonic()
    file = echecs[ip]
    while file and maintenant - file[0] > 900:
        file.popleft()
    if len(file) >= 10:
        return erreur("Trop d'essais avec une mauvaise clé, réessaie dans 15 minutes.", 429)
    fournie = request.headers.get("x-api-key", "")
    auth = request.headers.get("authorization", "")
    if not fournie and auth.lower().startswith("bearer "):
        fournie = auth[7:].strip()
    if fournie and hmac.compare_digest(fournie.encode(), CLE.encode()):
        return None
    file.append(maintenant)
    return erreur("Clé API absente ou incorrecte.", 401)


def erreur(message: str, code: int) -> JSONResponse:
    return JSONResponse({"erreur": message}, status_code=code)


def nettoyer_nom(nom: str) -> str:
    """Nom de fichier sûr : sans dossier, sans caractères spéciaux, 120 caractères max."""
    nom = unicodedata.normalize("NFC", os.path.basename((nom or "").replace("\\", "/")))
    nom = re.sub(r"[^\w .()\-]", "_", nom).strip(" .")
    if not nom:
        nom = "fichier"
    racine, ext = os.path.splitext(nom)
    return racine[:110] + ext[:10].lower()


async def recevoir(request: Request, nom: str) -> tuple[Path, Path] | JSONResponse:
    """Écrit le corps de la requête dans un dossier de travail neuf. Renvoie (dossier, fichier)."""
    ext = normaliser(Path(nom).suffix)
    if not ext:
        return erreur("Le nom du fichier doit avoir une extension (ex. photo.heic).", 400)
    if ext in INTERDITES or not famille(Path(nom).suffix):
        return erreur(f"Format .{ext} non pris en charge.", 415)
    taille_annoncee = request.headers.get("content-length")
    if taille_annoncee and taille_annoncee.isdigit() and int(taille_annoncee) > TAILLE_MAX:
        return erreur(f"Fichier trop gros (maximum {TAILLE_MAX // 1024 // 1024} Mo).", 413)
    travail = Path(tempfile.mkdtemp(prefix="t-", dir=DOSSIER))
    fichier = travail / ("entree" + Path(nom).suffix.lower())
    recu = 0
    try:
        with open(fichier, "wb") as f:
            async for morceau in request.stream():
                recu += len(morceau)
                if recu > TAILLE_MAX:
                    shutil.rmtree(travail, ignore_errors=True)
                    return erreur(f"Fichier trop gros (maximum {TAILLE_MAX // 1024 // 1024} Mo).", 413)
                f.write(morceau)
    except Exception:
        shutil.rmtree(travail, ignore_errors=True)
        return erreur("Envoi du fichier interrompu.", 400)
    if recu == 0:
        shutil.rmtree(travail, ignore_errors=True)
        return erreur("Fichier vide : envoie le fichier dans le corps de la requête.", 400)
    return travail, fichier


def reponse(fichier: Path, nom_sortie: str, travail: Path, entetes: dict) -> FileResponse:
    type_mime = mimetypes.guess_type(nom_sortie)[0] or "application/octet-stream"
    # Textes encodés en UTF-8 pour URL : les en-têtes HTTP n'acceptent pas les accents
    entetes = {k: quote(v, safe=" ,.:;()'-") for k, v in entetes.items()}
    return FileResponse(fichier, media_type=type_mime, filename=nom_sortie, headers=entetes,
                        background=BackgroundTask(shutil.rmtree, travail, True))


def nom_resultat(nom: str, produit: Path) -> str:
    racine = Path(nom).stem
    ext = produit.suffix.lower()
    if ext == ".zip" and normaliser(Path(nom).suffix) == "pdf":
        return f"{racine}-pages.zip"
    return racine + ext


async def traiter(request: Request, nom: str, travailleur) -> FileResponse | JSONResponse:
    refus = verifier_cle(request)
    if refus:
        return refus
    nom = nettoyer_nom(nom)
    recu = await recevoir(request, nom)
    if isinstance(recu, JSONResponse):
        return recu
    travail, fichier = recu
    debut = time.monotonic()
    try:
        async with file_attente:
            produit, entetes = await run_in_threadpool(travailleur, fichier, travail)
        log.info("%s %s -> %s, %.1f Mo, %.1f s", request.url.path, fichier.suffix, produit.suffix,
                 fichier.stat().st_size / 1048576, time.monotonic() - debut)
        entetes["X-Rsolve-Taille-Avant"] = str(fichier.stat().st_size)
        entetes["X-Rsolve-Taille-Apres"] = str(produit.stat().st_size)
        return reponse(produit, nom_resultat(nom, produit), travail, entetes)
    except ErreurConversion as e:
        shutil.rmtree(travail, ignore_errors=True)
        log.info("%s %s refusé : %s", request.url.path, fichier.suffix, e.message)
        return erreur(e.message, e.code)
    except Exception:
        shutil.rmtree(travail, ignore_errors=True)
        log.exception("Erreur inattendue")
        return erreur("Erreur inattendue pendant la conversion.", 500)


# ---------------------------------------------------------------- routes

@app.get("/", include_in_schema=False)
def accueil() -> dict:
    return {"service": "Rsolve Convertir Serveur", "version": VERSION}


@app.get("/api/ping", summary="Le serveur répond-il ? (sans clé)")
def ping() -> dict:
    return {"ok": True, "service": "rsolve-convertir", "version": VERSION}


@app.get("/api/sante", summary="Moteurs disponibles et limites")
def sante(request: Request):
    refus = verifier_cle(request)
    if refus:
        return refus
    return {"version": VERSION, "moteurs": moteurs.liste(), "taille_max_mo": TAILLE_MAX // 1024 // 1024,
            "travaux_simultanes": TRAVAUX}


@app.get("/api/formats", summary="Conversions possibles : extension d'entrée -> formats de sortie")
def formats(request: Request):
    refus = verifier_cle(request)
    if refus:
        return refus
    return moteurs.matrice()


@app.post("/api/convertir", summary="Convertit le fichier envoyé dans le corps de la requête")
async def convertir(
    request: Request,
    nom: str = Query(..., description="Nom du fichier d'origine, avec son extension"),
    vers: str = Query(..., description="Extension voulue : jpg, pdf, mp4, docx…"),
    qualite: int | None = Query(None, ge=1, le=100),
    largeur_max: int | None = Query(None, ge=16, le=20000),
    nettoyer: bool = Query(True, description="Retire les métadonnées (GPS, appareil, auteur)"),
    debut: float | None = Query(None, ge=0, description="Vidéo/audio : début en secondes"),
    duree: float | None = Query(None, gt=0, description="Vidéo/audio : durée en secondes"),
    taille_max_mo: float | None = Query(None, gt=0, description="Compresse ensuite jusqu'à cette taille"),
):
    opt = conversions.Options(qualite, largeur_max, nettoyer, debut, duree)

    def travailleur(fichier: Path, travail: Path):
        produit, note = conversions.convertir(moteurs, fichier, vers, travail, opt)
        entetes = {"X-Rsolve-Note": note} if note else {}
        if taille_max_mo and produit.suffix.lower() != ".zip":
            res = compression.compresser(moteurs, produit, int(taille_max_mo * 1024 * 1024), travail,
                                         Path(nom).stem + produit.suffix)
            produit = res.fichier
            entetes["X-Rsolve-Objectif-Atteint"] = "oui" if res.atteint(int(taille_max_mo * 1048576)) else "non"
            if res.note:
                entetes["X-Rsolve-Note"] = res.note
        return produit, entetes

    return await traiter(request, nom, travailleur)


@app.post("/api/compresser", summary="Réduit le fichier jusqu'à la taille demandée")
async def compresser(
    request: Request,
    nom: str = Query(...),
    taille_max_mo: float = Query(..., gt=0, le=100000),
):
    cible = int(taille_max_mo * 1024 * 1024)

    def travailleur(fichier: Path, travail: Path):
        res = compression.compresser(moteurs, fichier, cible, travail, nettoyer_nom(nom))
        entetes = {"X-Rsolve-Objectif-Atteint": "oui" if res.atteint(cible) else "non"}
        if res.note:
            entetes["X-Rsolve-Note"] = res.note
        return res.fichier, entetes

    return await traiter(request, nom, travailleur)


@app.post("/api/ocr", summary="Reconnaît le texte d'un scan : PDF cherchable ou fichier texte")
async def ocr(
    request: Request,
    nom: str = Query(...),
    sortie: str = Query("pdf", pattern="^(pdf|txt)$", description="pdf : PDF cherchable, txt : texte brut"),
):
    def travailleur(fichier: Path, travail: Path):
        return moteur_ocr.ocr(moteurs, fichier, travail, sortie), {}

    return await traiter(request, nom, travailleur)


@app.post("/api/nettoyer", summary="Retire les métadonnées sans changer le format")
async def nettoyer(request: Request, nom: str = Query(...)):
    def travailleur(fichier: Path, travail: Path):
        return nettoyer_metadonnees(fichier, travail), {}

    return await traiter(request, nom, travailleur)


def nettoyer_metadonnees(fichier: Path, travail: Path) -> Path:
    ext = normaliser(fichier.suffix)
    f = famille(fichier.suffix)
    sortie = travail / "propre"
    sortie.mkdir()
    out = sortie / ("resultat" + fichier.suffix.lower())
    if f in ("image", "raw") and ext not in ("svg",):
        if moteurs.exiftool and ext in ("jpg", "png", "webp", "tiff", "heic", "avif"):
            shutil.copy(fichier, out)
            # Tout est retiré sauf l'orientation (sinon la photo s'affiche couchée) et le profil couleur
            executer([moteurs.exiftool, "-q", "-all=", "-tagsfromfile", "@", "-Orientation", "-ICC_Profile",
                      "-overwrite_original", str(out)], 120, travail)
            return out
        executer([moteurs.magick, conversions.entree_im(fichier, ext), "-auto-orient", "-strip", str(out)], 300, travail)
        return out
    if f == "pdf":
        if not (moteurs.exiftool and moteurs.qpdf):
            raise ErreurConversion("Nettoyage des PDF indisponible sur ce serveur.", 501)
        inter = travail / "inter.pdf"
        shutil.copy(fichier, inter)
        executer([moteurs.exiftool, "-q", "-all:all=", "-overwrite_original", str(inter)], 120, travail)
        # qpdf réécrit le fichier : l'ancienne version des infos, gardée par exiftool, disparaît
        executer([moteurs.qpdf, str(inter), str(out)], 300, travail)
        return out
    if f in ("video", "audio"):
        executer([moteurs.ffmpeg, "-hide_banner", "-nostdin", "-y", "-i", str(fichier), "-map", "0", "-c", "copy",
                  "-map_metadata", "-1", "-map_chapters", "-1", "-fflags", "+bitexact", str(out)], 3600, travail)
        return out
    if ext in ("docx", "xlsx", "pptx", "odt", "ods", "odp"):
        nettoyer_bureautique(fichier, out)
        return out
    raise ErreurConversion("Ce type de fichier n'a pas de métadonnées à retirer ici.", 415)


VIDE_CORE = ('<?xml version="1.0" encoding="UTF-8" standalone="yes"?>\n'
             '<cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" '
             'xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:dcterms="http://purl.org/dc/terms/" '
             'xmlns:dcmitype="http://purl.org/dc/dcmitype/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"/>')


def nettoyer_bureautique(fichier: Path, out: Path) -> None:
    """Word/Excel/PowerPoint : auteur, entreprise, dates vidées. ODF : meta.xml vidé."""
    with zipfile.ZipFile(fichier) as zin, zipfile.ZipFile(out, "w") as zout:
        for e in zin.infolist():
            data = zin.read(e.filename)
            if e.filename == "docProps/core.xml":
                data = VIDE_CORE.encode()
            elif e.filename == "docProps/app.xml":
                texte = data.decode("utf-8", "replace")
                texte = re.sub(r"<(Company|Manager|Template)>[^<]*</\1>", r"<\1></\1>", texte)
                data = texte.encode()
            elif e.filename == "meta.xml":
                texte = data.decode("utf-8", "replace")
                texte = re.sub(r"<office:meta>.*</office:meta>", "<office:meta/>", texte, flags=re.S)
                data = texte.encode()
            mode = zipfile.ZIP_STORED if e.filename == "mimetype" else zipfile.ZIP_DEFLATED
            info = zipfile.ZipInfo(e.filename, date_time=(1980, 1, 1, 0, 0, 0))
            info.compress_type = mode
            zout.writestr(info, data)
