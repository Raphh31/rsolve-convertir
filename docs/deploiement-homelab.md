# Rsolve Convertir Serveur sur Rsolve Lab

Le serveur tourne dans Docker, sur la VM Debian + Docker du lab (VLAN serveurs).
Il ne garde aucun fichier : chaque fichier reçu est converti dans un dossier de travail à usage unique, renvoyé, puis effacé.

## Ce qu'il faut

- La VM Debian 13 avec Docker et le plugin compose (`docker compose version`)
- 4 Go de disque libre pour l'image (LibreOffice, Calibre, ffmpeg…)
- 3 Go de RAM au maximum pendant une grosse conversion (limité dans `docker-compose.yml`)

## 1. Récupérer le dossier `serveur`

Le repo est privé : le plus simple est de cloner avec un jeton GitHub en lecture seule.

```bash
# Sur github.com : Settings > Developer settings > Fine-grained tokens
# Accès au seul repo rsolve-convertir, permission Contents : Read-only
git clone https://github.com/Raphh31/rsolve-convertir.git ~/rsolve-convertir
# (git demande l'identifiant : Raphh31, puis le jeton comme mot de passe)
cd ~/rsolve-convertir/serveur
```

Si tu passes le repo en public (ce qu'il faut aussi pour la mise à jour automatique de l'appli), le jeton n'est plus nécessaire.

## 2. La clé API

```bash
cp .env.exemple .env
openssl rand -base64 32        # copie le résultat
nano .env                      # colle-le après RSOLVE_CLE=
chmod 600 .env
```

C'est cette clé que tu mettras dans l'appli (Réglages > Rsolve Lab) et dans le raccourci iPhone.

## 3. Lancer

```bash
docker compose up -d --build   # la première construction prend 5 à 10 minutes
docker compose ps              # doit afficher "healthy" au bout d'une minute
curl http://127.0.0.1:8790/api/ping
```

Réponse attendue : `{"ok":true,"service":"rsolve-convertir","version":"1.0.0"}`

Test complet avec la clé :

```bash
printf '# Essai\n\nBonjour.\n' > /tmp/essai.md
curl -o /tmp/essai.pdf -X POST --data-binary @/tmp/essai.md \
  -H "X-Api-Key: $(grep RSOLVE_CLE .env | cut -d= -f2-)" \
  "http://127.0.0.1:8790/api/convertir?nom=essai.md&vers=pdf"
file /tmp/essai.pdf             # PDF document
```

La documentation de l'API est sur `http://<ip-de-la-vm>:8790/docs` (à couper avec `RSOLVE_DOCS=0` si tu veux).

## 4. pfSense et Tailscale

- **Depuis le PC (VLAN postes)** : autoriser TCP 8790 de `192.168.30.0/24` vers l'IP de la VM, et rien d'autre.
- **Depuis l'iPhone** : passer par Tailscale (subnet router déjà en place). Le port 8790 n'est **jamais** ouvert sur Internet.
- Dans l'appli, l'adresse du serveur est par exemple `http://192.168.20.x:8790`, ou l'adresse Tailscale.

Le trafic est en HTTP simple dans le réseau local, chiffré par WireGuard quand il passe par Tailscale.
Si tu mets le serveur derrière ton reverse proxy en HTTPS (`https://convertir.rsolve.lan`), l'appli marche pareil,
à condition que le certificat soit reconnu par Windows.

## 5. Mettre à jour

```bash
cd ~/rsolve-convertir && git pull
cd serveur && docker compose up -d --build
docker image prune -f
```

## Réglages (`.env`)

| Variable | Défaut | Rôle |
|---|---|---|
| `RSOLVE_CLE` | (obligatoire) | Clé API, 24 caractères minimum |
| `RSOLVE_TAILLE_MAX_MO` | 2048 | Taille max d'un fichier reçu |
| `RSOLVE_TRAVAUX` | 2 | Conversions en même temps (les vidéos sont gourmandes) |
| `RSOLVE_DOCS` | 1 | Page `/docs` de l'API |

## Ce qui protège le serveur

- Clé obligatoire (en-tête `X-Api-Key`), 10 mauvais essais = blocage de l'adresse 15 minutes
- Conteneur en lecture seule, utilisateur sans droits, `cap_drop: ALL`, `no-new-privileges`, mémoire, CPU et processus limités
- ImageMagick bridé (pas de PostScript, PDF, SVG, adresses web, ni programmes externes), format forcé d'après l'extension
- Pandoc lit le document en mode bac à sable, puis toute image ou adresse externe est retirée avant l'écriture
  (un HTML piégé ne peut pas faire embarquer un fichier du serveur)
- Exécutables et scripts refusés, noms de fichiers nettoyés, aucun nom de fichier dans les journaux
- Dossier de travail effacé après chaque réponse, et vidé au redémarrage

## Les routes

| Route | Rôle |
|---|---|
| `GET /api/ping` | Le serveur répond (sans clé) |
| `GET /api/sante` | Moteurs présents, limites |
| `GET /api/formats` | Conversions possibles : extension → formats de sortie |
| `POST /api/convertir?nom=photo.heic&vers=jpg` | Convertit le fichier envoyé dans le corps. Options : `qualite`, `largeur_max`, `nettoyer`, `debut`, `duree`, `taille_max_mo` |
| `POST /api/compresser?nom=scan.pdf&taille_max_mo=5` | Réduit le fichier jusqu'à la taille demandée |
| `POST /api/nettoyer?nom=photo.jpg` | Retire les métadonnées sans changer le format |
| `POST /api/ocr?nom=scan.pdf&sortie=pdf` | Reconnaît le texte : `pdf` = PDF cherchable, `txt` = texte brut (images ou PDF) |

Le fichier part brut dans le corps de la requête (pas de formulaire), la réponse est le fichier converti.
En cas d'erreur : `{"erreur": "message lisible"}`.
