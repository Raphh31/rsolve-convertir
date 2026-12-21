"""Tests de l'API sur de vrais fichiers. Les conversions dont le moteur manque sont sautées.

Lancer : cd serveur && RSOLVE_CLE=... python -m pytest -q tests
"""

import io
import json
import os
import shutil
import subprocess
import zipfile
from pathlib import Path

import pytest

os.environ.setdefault("RSOLVE_CLE", "cle-de-test-0123456789abcdef")
os.environ.setdefault("RSOLVE_TAILLE_MAX_MO", "200")

from fastapi.testclient import TestClient  # noqa: E402

from app.main import app, moteurs  # noqa: E402

CLE = {"X-Api-Key": os.environ["RSOLVE_CLE"]}


@pytest.fixture(scope="session")
def client():
    with TestClient(app) as c:
        yield c


@pytest.fixture(scope="session")
def fichiers(tmp_path_factory):
    d = tmp_path_factory.mktemp("fixtures")
    f = {}
    try:
        from PIL import Image, ImageDraw
        img = Image.new("RGB", (1600, 1200))
        dr = ImageDraw.Draw(img)
        for x in range(0, 1600, 8):
            dr.line([(x, 0), (1600 - x, 1200)], fill=((x * 7) % 255, (x * 3) % 255, (x * 11) % 255), width=5)
        exif = Image.Exif()
        exif[0x010F] = "Apple"           # Make
        exif[0x0110] = "iPhone 15 Pro"   # Model
        exif[0x0112] = 6                 # Orientation : photo prise en portrait
        img.save(d / "photo.jpg", quality=95, exif=exif)
        rgba = Image.new("RGBA", (400, 300), (20, 184, 166, 0))
        ImageDraw.Draw(rgba).ellipse([50, 50, 350, 250], fill=(15, 42, 68, 255))
        rgba.save(d / "logo.png")
        f["jpg"], f["png"] = d / "photo.jpg", d / "logo.png"
    except ImportError:
        pass
    (d / "note.md").write_text("# Titre\n\nDu **texte** en Markdown avec une liste :\n\n- un\n- deux\n", encoding="utf-8")
    f["md"] = d / "note.md"
    (d / "page.html").write_text("<html><body><h1>Bonjour</h1><p>Paragraphe <img src='/etc/passwd'></p></body></html>")
    f["html"] = d / "page.html"
    (d / "liste.json").write_text(json.dumps([{"nom": "Raphaël", "ville": "Portet"}, {"nom": "Lisa", "age": 30}]), encoding="utf-8")
    f["json"] = d / "liste.json"
    (d / "table.csv").write_text("nom;ville\nRaphaël;Portet\nDavid;Toulouse\n", encoding="utf-8")
    f["csv"] = d / "table.csv"
    if moteurs.pandoc:
        subprocess.run(["pandoc", str(f["md"]), "-o", str(d / "doc.docx")], check=True)
        f["docx"] = d / "doc.docx"
    if moteurs.soffice and "docx" in f:
        subprocess.run(["soffice", f"-env:UserInstallation=file://{d}/lo", "--headless", "--convert-to", "pdf",
                        "--outdir", str(d), str(f["docx"])], check=True, capture_output=True, timeout=180)
        f["pdf"] = d / "doc.pdf"
    if moteurs.ffmpeg:
        subprocess.run(["ffmpeg", "-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=30",
                        "-f", "lavfi", "-i", "sine=frequency=440", "-t", "6", "-c:v", "mpeg4", "-q:v", "2",
                        "-c:a", "pcm_s16le", "-metadata", "location=+43.5+1.3/", str(d / "clip.mov")], check=True)
        subprocess.run(["ffmpeg", "-v", "error", "-y", "-f", "lavfi", "-i", "sine=frequency=330", "-t", "20",
                        "-c:a", "libmp3lame", "-b:a", "192k", str(d / "son.mp3")], check=True)
        f["mov"], f["mp3"] = d / "clip.mov", d / "son.mp3"
    return f


def envoyer(client, route, fichier: Path, **params):
    params.setdefault("nom", fichier.name)
    return client.post(route, params=params, content=fichier.read_bytes(), headers=CLE)


# ---------------------------------------------------------------- sécurité

def test_ping_sans_cle(client):
    assert client.get("/api/ping").json()["ok"] is True


def test_cle_obligatoire(client, fichiers):
    r = client.post("/api/convertir", params={"nom": "a.md", "vers": "html"}, content=b"# a")
    assert r.status_code == 401
    r = client.post("/api/convertir", params={"nom": "a.md", "vers": "html"}, content=b"# a",
                    headers={"X-Api-Key": "mauvaise"})
    assert r.status_code == 401


def test_bearer_accepte(client):
    r = client.get("/api/sante", headers={"Authorization": "Bearer " + CLE["X-Api-Key"]})
    assert r.status_code == 200


def test_executable_refuse(client):
    r = client.post("/api/convertir", params={"nom": "virus.exe", "vers": "pdf"}, content=b"MZ", headers=CLE)
    assert r.status_code == 415


def test_nom_avec_chemin(client):
    r = client.post("/api/convertir", params={"nom": "../../etc/passwd.md", "vers": "html"}, content=b"# t", headers=CLE)
    if moteurs.pandoc:
        assert r.status_code == 200
        assert "passwd.html" in r.headers["content-disposition"]
        assert ".." not in r.headers["content-disposition"]


def test_fichier_vide(client):
    r = client.post("/api/convertir", params={"nom": "a.md", "vers": "html"}, content=b"", headers=CLE)
    assert r.status_code == 400


def test_conversion_impossible(client):
    r = client.post("/api/convertir", params={"nom": "a.md", "vers": "mp4"}, content=b"# a", headers=CLE)
    assert r.status_code == 415
    assert "erreur" in r.json()


def test_dossier_de_travail_vide_apres(client, fichiers):
    from app.main import DOSSIER
    if "md" in fichiers and moteurs.pandoc:
        envoyer(client, "/api/convertir", fichiers["md"], vers="html")
    assert list(DOSSIER.iterdir()) == []


def test_formats(client):
    m = client.get("/api/formats", headers=CLE).json()
    assert isinstance(m, dict)
    if moteurs.magick:
        assert "pdf" in m["jpg"]


# ---------------------------------------------------------------- images

def test_jpg_vers_png_tourne_et_sans_exif(client, fichiers):
    if "jpg" not in fichiers or not moteurs.magick:
        pytest.skip("Pillow ou ImageMagick absent")
    r = envoyer(client, "/api/convertir", fichiers["jpg"], vers="png")
    assert r.status_code == 200, r.text
    from PIL import Image
    im = Image.open(io.BytesIO(r.content))
    assert im.format == "PNG"
    assert im.size == (1200, 1600)  # orientation appliquée
    assert b"iPhone" not in r.content


def test_png_transparent_vers_jpg_fond_blanc(client, fichiers):
    if "png" not in fichiers or not moteurs.magick:
        pytest.skip()
    r = envoyer(client, "/api/convertir", fichiers["png"], vers="jpg", qualite=80)
    assert r.status_code == 200
    from PIL import Image
    im = Image.open(io.BytesIO(r.content))
    assert im.format == "JPEG" and im.getpixel((5, 5))[0] > 240


def test_image_vers_pdf(client, fichiers):
    if "jpg" not in fichiers or not moteurs.magick:
        pytest.skip()
    r = envoyer(client, "/api/convertir", fichiers["jpg"], vers="pdf")
    assert r.status_code == 200 and r.content.startswith(b"%PDF")
    assert b"iPhone" not in r.content


def test_image_vers_ico(client, fichiers):
    if "png" not in fichiers or not moteurs.magick:
        pytest.skip()
    r = envoyer(client, "/api/convertir", fichiers["png"], vers="ico")
    assert r.status_code == 200 and r.content[:4] == b"\x00\x00\x01\x00"


def test_image_largeur_max(client, fichiers):
    if "jpg" not in fichiers or not moteurs.magick:
        pytest.skip()
    r = envoyer(client, "/api/convertir", fichiers["jpg"], vers="webp", largeur_max=400)
    from PIL import Image
    assert max(Image.open(io.BytesIO(r.content)).size) == 400


def test_compression_image(client, fichiers):
    if "jpg" not in fichiers or not moteurs.magick:
        pytest.skip()
    cible = 0.15
    r = envoyer(client, "/api/compresser", fichiers["jpg"], taille_max_mo=cible)
    assert r.status_code == 200, r.text
    assert len(r.content) <= cible * 1048576
    assert r.headers["x-rsolve-objectif-atteint"] == "oui"


def test_nettoyer_image(client, fichiers):
    if "jpg" not in fichiers or not moteurs.magick:
        pytest.skip()
    r = envoyer(client, "/api/nettoyer", fichiers["jpg"])
    assert r.status_code == 200 and b"iPhone" not in r.content


# ---------------------------------------------------------------- documents

def test_markdown_vers_docx(client, fichiers):
    if not moteurs.pandoc:
        pytest.skip()
    r = envoyer(client, "/api/convertir", fichiers["md"], vers="docx")
    assert r.status_code == 200 and r.content[:2] == b"PK"


def test_html_sandbox_ne_lit_pas_le_serveur(client, fichiers):
    if not moteurs.pandoc:
        pytest.skip()
    r = envoyer(client, "/api/convertir", fichiers["html"], vers="docx")
    if r.status_code == 200:
        z = zipfile.ZipFile(io.BytesIO(r.content))
        tout = b"".join(z.read(n) for n in z.namelist())
        assert b"root:x:0:0" not in tout


def test_markdown_vers_pdf(client, fichiers):
    if not (moteurs.pandoc and moteurs.soffice):
        pytest.skip()
    r = envoyer(client, "/api/convertir", fichiers["md"], vers="pdf")
    assert r.status_code == 200 and r.content.startswith(b"%PDF")


def test_word_vers_pdf_et_odt(client, fichiers):
    if "docx" not in fichiers or not moteurs.soffice:
        pytest.skip()
    r = envoyer(client, "/api/convertir", fichiers["docx"], vers="pdf")
    assert r.status_code == 200 and r.content.startswith(b"%PDF")
    r = envoyer(client, "/api/convertir", fichiers["docx"], vers="odt")
    assert r.status_code == 200 and r.content[:2] == b"PK"


def test_pdf_vers_images_et_texte(client, fichiers):
    if "pdf" not in fichiers or not moteurs.pdftoppm:
        pytest.skip()
    r = envoyer(client, "/api/convertir", fichiers["pdf"], vers="png")
    assert r.status_code == 200 and r.content[:4] == b"\x89PNG"
    if moteurs.pdftotext:
        r = envoyer(client, "/api/convertir", fichiers["pdf"], vers="txt")
        assert "Titre" in r.content.decode("utf-8")


def test_pdf_vers_word(client, fichiers):
    if "pdf" not in fichiers or not moteurs.soffice:
        pytest.skip()
    r = envoyer(client, "/api/convertir", fichiers["pdf"], vers="docx")
    assert r.status_code == 200 and r.content[:2] == b"PK"


def test_csv_point_virgule_vers_xlsx_et_json(client, fichiers):
    if not moteurs.soffice:
        pytest.skip()
    r = envoyer(client, "/api/convertir", fichiers["csv"], vers="xlsx")
    assert r.status_code == 200 and r.content[:2] == b"PK"
    r = envoyer(client, "/api/convertir", fichiers["csv"], vers="json")
    assert r.status_code == 200
    assert json.loads(r.content)[0] == {"nom": "Raphaël", "ville": "Portet"}


def test_json_vers_csv(client, fichiers):
    r = envoyer(client, "/api/convertir", fichiers["json"], vers="csv")
    assert r.status_code == 200
    lignes = r.content.decode("utf-8").splitlines()
    assert lignes[0] == "nom,ville,age" and lignes[1] == "Raphaël,Portet,"


def test_nettoyer_word(client, fichiers):
    if "docx" not in fichiers:
        pytest.skip()
    r = envoyer(client, "/api/nettoyer", fichiers["docx"])
    assert r.status_code == 200
    z = zipfile.ZipFile(io.BytesIO(r.content))
    assert b"creator" not in z.read("docProps/core.xml")


def test_compression_word(client, fichiers, tmp_path):
    if "jpg" not in fichiers or not (moteurs.pandoc and moteurs.magick):
        pytest.skip()
    md = tmp_path / "avec-image.md"
    shutil.copy(fichiers["jpg"], tmp_path / "photo.jpg")
    md.write_text("# Rapport\n\n![photo](photo.jpg)\n", encoding="utf-8")
    docx = tmp_path / "rapport.docx"
    subprocess.run(["pandoc", str(md), "-o", str(docx), "--resource-path", str(tmp_path)], check=True)
    cible = docx.stat().st_size * 0.5 / 1048576
    r = envoyer(client, "/api/compresser", docx, taille_max_mo=cible)
    assert r.status_code == 200, r.text
    assert len(r.content) <= cible * 1048576
    assert zipfile.ZipFile(io.BytesIO(r.content)).testzip() is None


# ---------------------------------------------------------------- vidéo et audio

def test_mov_vers_mp4_sans_metadonnees(client, fichiers):
    if "mov" not in fichiers:
        pytest.skip()
    r = envoyer(client, "/api/convertir", fichiers["mov"], vers="mp4")
    assert r.status_code == 200, r.text
    assert b"ftyp" in r.content[:32]
    assert b"+43.5" not in r.content


def test_extraire_le_son_et_couper(client, fichiers):
    if "mov" not in fichiers:
        pytest.skip()
    r = envoyer(client, "/api/convertir", fichiers["mov"], vers="mp3", debut=1, duree=2)
    assert r.status_code == 200 and (r.content[:3] == b"ID3" or r.content[0] == 0xFF)


def test_video_vers_gif(client, fichiers):
    if "mov" not in fichiers:
        pytest.skip()
    r = envoyer(client, "/api/convertir", fichiers["mov"], vers="gif", duree=2)
    assert r.status_code == 200 and r.content[:3] == b"GIF"


def test_compression_video(client, fichiers):
    if "mov" not in fichiers:
        pytest.skip()
    avant = fichiers["mov"].stat().st_size
    cible = 0.4
    assert avant > cible * 1048576
    r = envoyer(client, "/api/compresser", fichiers["mov"], taille_max_mo=cible)
    assert r.status_code == 200, r.text
    assert len(r.content) <= cible * 1048576
    assert r.headers["content-disposition"].endswith('clip.mp4"')


def test_compression_audio(client, fichiers):
    if "mp3" not in fichiers:
        pytest.skip()
    cible = 0.2
    r = envoyer(client, "/api/compresser", fichiers["mp3"], taille_max_mo=cible)
    assert r.status_code == 200, r.text
    assert len(r.content) <= cible * 1048576


def test_compression_trop_petite_explique(client, fichiers):
    if "mov" not in fichiers:
        pytest.skip()
    r = envoyer(client, "/api/compresser", fichiers["mov"], taille_max_mo=0.001)
    assert r.status_code == 422 and "minimum" in r.json()["erreur"]


def test_convertir_puis_compresser(client, fichiers):
    if "png" not in fichiers or not moteurs.magick:
        pytest.skip()
    r = envoyer(client, "/api/convertir", fichiers["jpg"], vers="jpg" if False else "webp", taille_max_mo=0.05)
    assert r.status_code == 200
    assert len(r.content) <= 0.05 * 1048576


# ---------------------------------------------------------------- moteurs présents seulement dans le conteneur

def test_compression_pdf(client, fichiers, tmp_path):
    if "jpg" not in fichiers or not (moteurs.gs and moteurs.img2pdf):
        pytest.skip("Ghostscript absent")
    lourd = tmp_path / "scan.pdf"
    subprocess.run(["img2pdf", str(fichiers["jpg"]), str(fichiers["jpg"]), "-o", str(lourd)], check=True)
    cible = lourd.stat().st_size * 0.3 / 1048576
    r = envoyer(client, "/api/compresser", lourd, taille_max_mo=cible)
    assert r.status_code == 200, r.text
    assert r.content.startswith(b"%PDF") and len(r.content) <= cible * 1048576


def test_nettoyer_pdf(client, fichiers):
    if "pdf" not in fichiers or not (moteurs.exiftool and moteurs.qpdf):
        pytest.skip("exiftool ou qpdf absent")
    r = envoyer(client, "/api/nettoyer", fichiers["pdf"])
    assert r.status_code == 200 and r.content.startswith(b"%PDF")
    assert b"/Producer (LibreOffice" not in r.content and b"LibreOffice" not in r.content


def test_livre_epub_vers_mobi_et_pdf(client, fichiers, tmp_path):
    if not (moteurs.calibre and moteurs.pandoc):
        pytest.skip("Calibre absent")
    epub = tmp_path / "livre.epub"
    subprocess.run(["pandoc", str(fichiers["md"]), "-o", str(epub), "--metadata", "title=Livre"], check=True)
    r = envoyer(client, "/api/convertir", epub, vers="mobi")
    assert r.status_code == 200, r.text
    assert b"BOOKMOBI" in r.content[:100]
    r = envoyer(client, "/api/convertir", epub, vers="pdf")
    assert r.status_code == 200, r.text
    assert r.content.startswith(b"%PDF")


def test_heic_et_avif(client, fichiers, tmp_path):
    if "jpg" not in fichiers or not moteurs.magick or "avif" not in moteurs.im_ecrit:
        pytest.skip("Écriture AVIF absente")
    r = envoyer(client, "/api/convertir", fichiers["jpg"], vers="avif")
    assert r.status_code == 200, r.text
    avif = tmp_path / "photo.avif"
    avif.write_bytes(r.content)
    r = envoyer(client, "/api/convertir", avif, vers="jpg")
    assert r.status_code == 200 and r.content[:2] == b"\xff\xd8"
    if moteurs.heif_convert and shutil.which("heif-enc"):
        heic = tmp_path / "iphone.heic"
        if subprocess.run(["heif-enc", str(fichiers["jpg"]), "-o", str(heic)], capture_output=True).returncode == 0:
            r = envoyer(client, "/api/convertir", heic, vers="jpg")
            assert r.status_code == 200 and r.content[:2] == b"\xff\xd8"


def test_word_vers_epub(client, fichiers):
    if "docx" not in fichiers or not moteurs.soffice:
        pytest.skip()
    r = envoyer(client, "/api/convertir", fichiers["docx"], vers="epub")
    assert r.status_code == 200 and r.content[:2] == b"PK"


# ---------------------------------------------------------------- OCR

@pytest.fixture(scope="session")
def scan(tmp_path_factory):
    from PIL import Image, ImageDraw, ImageFont
    d = tmp_path_factory.mktemp("ocr")
    img = Image.new("RGB", (1800, 500), "white")
    try:
        police = ImageFont.load_default(size=90)
    except TypeError:
        pytest.skip("Pillow trop ancien pour une police lisible")
    ImageDraw.Draw(img).text((60, 180), "Bonjour Rsolve Lab 2026", fill="black", font=police)
    chemin = d / "scan.png"
    img.save(chemin, dpi=(200, 200))
    return chemin


def test_ocr_texte(client, scan):
    if not moteurs.ocrmypdf:
        pytest.skip("OCRmyPDF absent")
    r = envoyer(client, "/api/ocr", scan, sortie="txt")
    assert r.status_code == 200, r.text
    assert "rsolve" in r.content.decode("utf-8").lower()


def test_ocr_pdf_cherchable(client, scan, tmp_path):
    if not moteurs.ocrmypdf:
        pytest.skip("OCRmyPDF absent")
    r = envoyer(client, "/api/ocr", scan, sortie="pdf")
    assert r.status_code == 200, r.text
    assert r.content.startswith(b"%PDF")
    pdf = tmp_path / "cherchable.pdf"
    pdf.write_bytes(r.content)
    texte = subprocess.run(["pdftotext", str(pdf), "-"], capture_output=True).stdout.decode("utf-8").lower()
    assert "rsolve" in texte


def test_ocr_refuse_autre_chose(client, fichiers):
    r = envoyer(client, "/api/ocr", fichiers["md"])
    assert r.status_code in (415, 501)
