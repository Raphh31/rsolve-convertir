# Raccourci iPhone « Convertir avec Rsolve »

Depuis la feuille de partage (Photos, Fichiers, Mail…), tu envoies une photo ou un document à Rsolve Lab
et tu récupères le résultat. Rien ne passe par un site d'Internet : l'iPhone parle au lab via Tailscale.

Il faut : Tailscale connecté sur l'iPhone, l'adresse du serveur (ex. `http://100.x.x.x:8790`) et la clé API.

## Créer le raccourci (app Raccourcis)

1. **+** en haut à droite, nomme-le **Convertir avec Rsolve**.
2. Touche **ⓘ** en bas, active **Afficher dans la feuille de partage**.
   Types acceptés : **Images**, **Fichiers**, **PDF**, **Médias** (décoche le reste).
   « Si aucune entrée » : **Demander des fichiers**.
3. Ajoute ces actions, dans l'ordre :

| # | Action | Réglage |
|---|---|---|
| 1 | **Choisir dans le menu** | Invite : `Convertir en`. Options : `JPG`, `PDF`, `MP4`, `Moins de 10 Mo` |
| 2 | Dans chaque option, **Texte** | `jpg`, `pdf`, `mp4`, ou `compresser` pour la dernière |
| 3 | Après le menu, **Définir la variable** | Nom : `Choix`, valeur : **Résultat du menu** |
| 4 | **Obtenir les détails des fichiers** | Détail : **Nom** de **Entrée du raccourci** → variable `Nom` |
| 5 | **Obtenir les détails des fichiers** | Détail : **Extension de fichier** de **Entrée du raccourci** → variable `Ext` |
| 6 | **Texte** | `[Nom].[Ext]` (en insérant les variables) |
| 7 | **Encoder en URL** | le texte précédent → variable `NomURL` |
| 8 | **Si** `Choix` **est** `compresser` | |
| 9 | ↳ **Texte** | `http://100.x.x.x:8790/api/compresser?taille_max_mo=10&nom=[NomURL]` |
| 10 | **Sinon** ↳ **Texte** | `http://100.x.x.x:8790/api/convertir?vers=[Choix]&nom=[NomURL]` |
| 11 | **Fin si** → **Définir la variable** | `Adresse` = **Résultat Si** |
| 12 | **Obtenir le contenu de l'URL** | URL : `Adresse`. Méthode : **POST**. En-têtes : `X-Api-Key` = ta clé. Corps de la requête : **Fichier**, fichier : **Entrée du raccourci** |
| 13 | **Enregistrer le fichier** (ou **Partager**) | **Contenu de l'URL**. Décoche « Demander où enregistrer » pour aller toujours dans le même dossier |

## Utiliser

Dans Photos : sélectionne une photo HEIC, **Partager**, **Convertir avec Rsolve**, **JPG**.
Le JPG arrive dans Fichiers, sans la position GPS (le serveur retire les métadonnées par défaut).

## Si ça ne marche pas

- **« La connexion réseau a été perdue » / délai dépassé** : Tailscale n'est pas connecté, ou pfSense bloque le port 8790.
- **`{"erreur": "Clé API absente ou incorrecte."}`** : l'en-tête doit s'appeler exactement `X-Api-Key`.
- **`Format .xxx non pris en charge`** : l'extension n'est pas reconnue ; vérifie l'action 5.
- La clé est rangée dans le raccourci : si tu partages le raccourci, retire-la avant.
