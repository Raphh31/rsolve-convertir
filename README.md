# Rsolve Convertir

> Votre informatique, résolue.

Convertir, compresser et nettoyer ses fichiers **sans les envoyer sur un site d'Internet**.
Tout se fait sur le PC, ou sur **Rsolve Lab** (le homelab) pour ce que le PC ne sait pas faire seul.

Deux morceaux dans ce repo :

| | Où | Quoi |
|---|---|---|
| **Appli Windows** | `src/RsolveConvertir` | Un seul `.exe` (WPF, .NET Framework 4.8, x64), pas besoin des droits admin |
| **Serveur** | `serveur/` | Rsolve Convertir Serveur : API Docker pour Rsolve Lab (LibreOffice, Calibre, Pandoc, Ghostscript…) |

![Rsolve Convertir](docs/captures/convertir.png)

## Ce que fait l'appli

**Convertir** (choisis le format en pastilles, un point orange = passe par Rsolve Lab)

| Type | Formats | Où |
|---|---|---|
| Images | HEIC (iPhone), WebP, AVIF, JPG, PNG, GIF, TIFF, BMP, ICO, RAW (DNG, CR2, NEF, ARW…), PSD, SVG | PC |
| PDF | images → PDF, PDF → images (PNG/JPG), PDF → Word | PC (Word sur le PC ou lab pour PDF → Word) |
| Vidéo et son | MOV, MKV, AVI, WebM → MP4, MKV, WebM, GIF, MP3, M4A, WAV, FLAC, OGG, Opus ; garder un passage | PC (ffmpeg téléchargé une fois) |
| Bureautique | Word, Excel, PowerPoint, ODT/ODS/ODP, RTF, TXT ↔ PDF et entre eux | PC si Office est installé, sinon lab |
| Données | CSV ↔ Excel ↔ JSON | PC |
| Pages et textes | Markdown, HTML, RST → Word, ODT, PDF, EPUB | lab |
| Livres | EPUB, MOBI, AZW3, FB2 ↔ PDF, Word | lab |
| Archives | RAR, 7z, TAR, GZ → ZIP | PC |

**Compresser jusqu'à une taille en Mo**, pour tous les types : qualité puis dimensions pour les photos,
MP4 en deux passes calculé pour tomber juste pour les vidéos, Ghostscript sur le lab pour les PDF (le texte reste sélectionnable),
photos allégées à l'intérieur des Word/PowerPoint/EPUB, ZIP en dernier recours.

**Nettoyer les métadonnées** : GPS, modèle du téléphone, dates, logiciel, auteur et entreprise des documents.
Les JPEG et PNG sont nettoyés **sans recompression** (aucune perte), l'orientation de la photo est gardée.

**Filigrane sur justificatifs** : « Copie pour l'agence X, le 21/12/2026 » en diagonale sur toute la page,
résultat aplati (le filigrane ne peut pas être retiré).

**Caviarder** : on dessine des rectangles sur ce qu'il faut cacher (IBAN, numéro de sécu…). Les pages touchées
deviennent des images, l'information est vraiment effacée ; les autres pages d'un PDF restent intactes.

**Texte (OCR)** : le texte d'une photo ou d'un scan en fichier texte, sur le PC (reconnaissance de texte de Windows),
ou un **PDF cherchable** sur Rsolve Lab (OCRmyPDF, français et anglais).

**Clic droit** « Convertir avec Rsolve » dans l'Explorateur : option dans Réglages, désactivée par défaut.

**Outils PDF** : fusionner, garder certaines pages, une page par fichier, pivoter, mot de passe (AES 256) ajouter/retirer.

**Archives** : extraire ZIP/RAR/7z/TAR/GZ (protégé contre les ZIP piégés), créer un ZIP chiffré AES 256.

**Où ranger** : à côté de l'original, dans un dossier, sur le partage Samba du lab, ou directement dans **Paperless-ngx**.

**Dossier surveillé** : tout fichier posé dans le dossier est traité avec un préréglage, résultats dans « Convertis »,
originaux rangés dans « Originaux ». L'appli reste dans la zone de notification.

**Raccourci iPhone** : depuis la feuille de partage, envoyer une photo ou un PDF au lab et récupérer le résultat
(voir [docs/raccourci-iphone.md](docs/raccourci-iphone.md)).

## Règles de sécurité

- L'original n'est **jamais modifié** : le résultat a toujours son propre nom (`photo.jpg`, `photo (2).jpg`, `photo (compressé).jpg`).
- Les fichiers ne partent **qu'à une adresse privée** (192.168.x, 10.x, 172.16-31.x, Tailscale 100.64-127.x, IPv6 locales).
  Un nom qui pointe vers Internet est refusé, sans option pour forcer. En HTTP, la connexion se fait directement vers l'IP vérifiée.
- Clé API et jeton Paperless chiffrés avec DPAPI (session Windows de l'utilisateur).
- ffmpeg est téléchargé depuis les builds officiels publiés sur GitHub, empreinte SHA-256 vérifiée, puis revérifiée avant usage.
- Mise à jour de l'appli : dépôt attendu uniquement, SHA-256 et identité de l'exe vérifiés (le repo doit être public).
- Aucune télémétrie. Historique local, désactivable et effaçable. Fichiers temporaires effacés après chaque conversion.
- Côté serveur : clé obligatoire, fichiers effacés dès la réponse envoyée, conteneur en lecture seule sans aucun droit,
  ImageMagick bridé, Pandoc sans accès aux fichiers du serveur, aucun nom de fichier dans les journaux.

<p>
  <img src="docs/captures/dossier-surveille.png" width="49%"/>
  <img src="docs/captures/reglages.png" width="49%"/>
</p>

## Installer

- **Appli** : télécharger `RsolveConvertir.exe` dans la dernière [release](../../releases), le lancer.
- **Serveur** : voir [docs/deploiement-homelab.md](docs/deploiement-homelab.md).

## Développement

```
dotnet build src/RsolveConvertir/RsolveConvertir.csproj -c Release
dotnet run --project tests/RsolveConvertir.Tests -c Release     # tests des moteurs sur de vrais fichiers
cd serveur && docker build --target tests .                       # tests du serveur avec tous les moteurs
```

Les deux sont lancés par GitHub Actions à chaque push. La compilation Windows vérifie aussi que l'exe seul démarre
(`--auto-test`) et prend des captures de chaque écran (`--capture`), publiées sur la branche `captures`. L'exe embarque ses bibliothèques (Magick.NET, PDFsharp 6.2 sous licence MIT,
SharpCompress, SharpZipLib) : un seul fichier à copier. Charte graphique : [brand/DA-Rsolve.md](brand/DA-Rsolve.md).
