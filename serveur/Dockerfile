# Rsolve Convertir Serveur : image Debian 13 avec les moteurs de conversion
FROM debian:trixie-slim AS base

ENV DEBIAN_FRONTEND=noninteractive \
    PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1

RUN apt-get update && apt-get install -y --no-install-recommends \
        python3 python3-venv tini \
        libreoffice-writer-nogui libreoffice-calc-nogui libreoffice-impress-nogui libreoffice-draw-nogui \
        fonts-dejavu-core fonts-liberation2 fonts-crosextra-carlito fonts-crosextra-caladea \
        imagemagick libheif-plugin-libde265 libheif-plugin-dav1d libheif-plugin-aomenc libheif-examples \
        librsvg2-bin libraw-bin \
        ffmpeg pandoc calibre ghostscript poppler-utils img2pdf libimage-exiftool-perl qpdf \
        ocrmypdf tesseract-ocr-fra tesseract-ocr-eng \
    && rm -rf /var/lib/apt/lists/*

# Règles ImageMagick strictes : pas de PostScript/PDF/SVG/URL, pas de programme externe, mémoire limitée
COPY policy.xml /tmp/policy.xml
RUN for d in /etc/ImageMagick-6 /etc/ImageMagick-7; do if [ -d "$d" ]; then cp /tmp/policy.xml "$d/policy.xml"; fi; done \
    && rm /tmp/policy.xml

RUN useradd --system --uid 10001 --home-dir /nonexistent --shell /usr/sbin/nologin rsolve \
    && mkdir -p /opt/rsolve /travail && chown rsolve:rsolve /travail && chmod 700 /travail

WORKDIR /opt/rsolve
COPY requirements.txt .
RUN python3 -m venv /opt/rsolve/venv && /opt/rsolve/venv/bin/pip install --no-cache-dir -r requirements.txt
COPY app ./app

ENV RSOLVE_DOSSIER_TRAVAIL=/travail \
    PATH=/opt/rsolve/venv/bin:$PATH

# ---------------------------------------------------------------- tests (docker build --target tests .)
FROM base AS tests
RUN /opt/rsolve/venv/bin/pip install --no-cache-dir pytest httpx pillow
COPY tests ./tests
USER rsolve
ENV HOME=/tmp RSOLVE_CLE=cle-de-test-uniquement-0123456789 RSOLVE_DOSSIER_TRAVAIL=/tmp/rsolve-tests
RUN python -m pytest -q -rs tests

# ---------------------------------------------------------------- image finale
FROM base AS final
USER rsolve
EXPOSE 8790
HEALTHCHECK --interval=60s --timeout=5s --start-period=20s \
    CMD python -c "import urllib.request; urllib.request.urlopen('http://127.0.0.1:8790/api/ping', timeout=4)" || exit 1
ENTRYPOINT ["/usr/bin/tini", "--"]
CMD ["uvicorn", "app.main:app", "--host", "0.0.0.0", "--port", "8790", "--no-server-header", "--no-access-log", "--timeout-keep-alive", "30"]
