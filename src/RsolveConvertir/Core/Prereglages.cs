using System;
using System.Collections.Generic;
using System.Linq;

namespace RsolveConvertir.Core
{
    public class Prereglage
    {
        // Propriétés (et non champs) : l'interface s'y lie
        public string Nom { get; set; } = "";
        public string Description { get; set; } = "";
        public Func<Famille, bool> Accepte { get; set; } = _ => true;
        public Demande Demande { get; set; } = new Demande();
        public bool UnSeulPdf { get; set; }

        public override string ToString() => Nom;
    }

    /// <summary>Préréglages en un clic (et pour le dossier surveillé).</summary>
    public static class Prereglages
    {
        static bool EstImage(Famille f) => f == Famille.Image || f == Famille.Raw;

        static bool EstDocument(Famille f) => f == Famille.Texte || f == Famille.Tableur || f == Famille.Presentation
                                              || f == Famille.Balisage || f == Famille.Livre || EstImage(f);

        public static readonly List<Prereglage> Tous = new List<Prereglage>
        {
            new Prereglage
            {
                Nom = "Photo iPhone → JPG",
                Description = "HEIC, PNG, WebP… en JPG lisible partout, position GPS retirée",
                Accepte = EstImage,
                Demande = new Demande { Action = TypeAction.Convertir, Vers = "jpg", Qualite = 90 },
            },
            new Prereglage
            {
                Nom = "Pour un mail (10 Mo max)",
                Description = "Photos, PDF, vidéos et documents réduits sous 10 Mo",
                Accepte = f => f != Famille.Inconnue,
                Demande = new Demande { Action = TypeAction.Compresser, TailleMaxMo = 10 },
            },
            new Prereglage
            {
                Nom = "Scans → un seul PDF",
                Description = "Toutes les images déposées dans un PDF, une page par image",
                Accepte = EstImage,
                Demande = new Demande { Action = TypeAction.Convertir, Vers = "pdf" },
                UnSeulPdf = true,
            },
            new Prereglage
            {
                Nom = "Document → PDF",
                Description = "Word, Excel, PowerPoint, images, pages web, livres… en PDF",
                Accepte = EstDocument,
                Demande = new Demande { Action = TypeAction.Convertir, Vers = "pdf" },
            },
            new Prereglage
            {
                Nom = "Vidéo légère (25 Mo max)",
                Description = "Vidéo en MP4 sous 25 Mo pour l'envoyer facilement",
                Accepte = f => f == Famille.Video,
                Demande = new Demande { Action = TypeAction.Compresser, TailleMaxMo = 25 },
            },
            new Prereglage
            {
                Nom = "Extraire le son (MP3)",
                Description = "Le son d'une vidéo, ou un son converti, en MP3",
                Accepte = Formats.EstMedia,
                Demande = new Demande { Action = TypeAction.Convertir, Vers = "mp3" },
            },
            new Prereglage
            {
                Nom = "Retirer les métadonnées",
                Description = "GPS, modèle du téléphone, auteur… retirés, rien d'autre ne change",
                Accepte = f => f != Famille.Inconnue,
                Demande = new Demande { Action = TypeAction.Nettoyer },
            },
        };

        public static Prereglage Par(string nom) => Tous.FirstOrDefault(p => p.Nom == nom) ?? Tous[0];
    }
}
