"""Lancement des outils externes, sans shell, avec délai maximum."""

from __future__ import annotations

import json
import os
import re
import subprocess
from pathlib import Path


class ErreurConversion(Exception):
    """Erreur affichable telle quelle à l'utilisateur."""

    def __init__(self, message: str, code: int = 422) -> None:
        super().__init__(message)
        self.message = message
        self.code = code


def executer(cmd: list[str], delai: int = 600, dossier: Path | None = None, env: dict | None = None) -> str:
    """Lance une commande (liste d'arguments, jamais de shell). Lève ErreurConversion si elle échoue."""
    base = {
        "PATH": os.environ.get("PATH", "/usr/local/bin:/usr/bin:/bin"),
        "HOME": str(dossier) if dossier else os.environ.get("HOME", "/tmp"),
        "LANG": "C.UTF-8",
        "LC_ALL": "C.UTF-8",
        "TMPDIR": str(dossier) if dossier else os.environ.get("TMPDIR", "/tmp"),
        "QT_QPA_PLATFORM": "offscreen",
        "QTWEBENGINE_CHROMIUM_FLAGS": "--disable-gpu",
        "MAGICK_TEMPORARY_PATH": str(dossier) if dossier else "/tmp",
        "XDG_CONFIG_HOME": str(dossier) if dossier else "/tmp",
        "XDG_CACHE_HOME": str(dossier) if dossier else "/tmp",
        "CALIBRE_CONFIG_DIRECTORY": str(dossier / "calibre") if dossier else "/tmp/calibre",
        "CALIBRE_TEMP_DIR": str(dossier) if dossier else "/tmp",
        "QTWEBENGINE_DISABLE_SANDBOX": "1",
    }
    if os.environ.get("MAGICK_CONFIGURE_PATH"):
        base["MAGICK_CONFIGURE_PATH"] = os.environ["MAGICK_CONFIGURE_PATH"]
    if env:
        base.update(env)
    try:
        p = subprocess.run(
            cmd, cwd=str(dossier) if dossier else None, env=base, stdin=subprocess.DEVNULL,
            stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=delai, check=False,
        )
    except subprocess.TimeoutExpired:
        raise ErreurConversion("La conversion a pris trop de temps et a été arrêtée.", 504)
    except FileNotFoundError:
        raise ErreurConversion("Outil de conversion absent du serveur.", 501)
    sortie = (p.stdout or b"").decode("utf-8", "replace") + (p.stderr or b"").decode("utf-8", "replace")
    if p.returncode != 0:
        raise ErreurConversion("L'outil de conversion a échoué : " + resume(sortie), 422)
    return sortie


def resume(texte: str) -> str:
    """Dernière ligne utile d'une sortie d'outil, sans chemins du serveur."""
    lignes = [l.strip() for l in (texte or "").splitlines() if l.strip()]
    ligne = lignes[-1] if lignes else "erreur inconnue"
    ligne = re.sub(r"/[\w./ -]*/", "", ligne)
    return ligne[:200]


def duree_media(ffprobe: str, fichier: Path) -> float:
    sortie = executer([ffprobe, "-v", "error", "-show_entries", "format=duration", "-of", "json", str(fichier)], 60)
    try:
        return float(json.loads(sortie[sortie.index("{"):])["format"]["duration"])
    except Exception:
        raise ErreurConversion("Durée de la vidéo ou du son illisible.")


def flux_media(ffprobe: str, fichier: Path) -> dict:
    """Codecs vidéo et audio, alpha, dimensions."""
    sortie = executer([ffprobe, "-v", "error", "-show_entries", "stream=codec_type,codec_name,width,height",
                       "-of", "json", str(fichier)], 60)
    info = {"video": "", "audio": "", "largeur": 0, "hauteur": 0}
    try:
        for s in json.loads(sortie[sortie.index("{"):]).get("streams", []):
            if s.get("codec_type") == "video" and not info["video"]:
                info["video"] = s.get("codec_name", "")
                info["largeur"] = int(s.get("width") or 0)
                info["hauteur"] = int(s.get("height") or 0)
            elif s.get("codec_type") == "audio" and not info["audio"]:
                info["audio"] = s.get("codec_name", "")
    except Exception:
        pass
    return info


def unique(fichiers: list[Path]) -> Path:
    if not fichiers:
        raise ErreurConversion("L'outil n'a produit aucun fichier.")
    return sorted(fichiers, key=lambda f: f.stat().st_size, reverse=True)[0]
