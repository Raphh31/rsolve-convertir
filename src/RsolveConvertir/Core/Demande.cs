using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RsolveConvertir.Core
{
    public enum TypeAction { Convertir, Compresser, Nettoyer, Filigrane, Caviarder, Ocr }

    public enum Destination { ACote, Dossier, Samba, Paperless }

    /// <summary>Ce que l'utilisateur demande pour un fichier.</summary>
    public class Demande
    {
        public TypeAction Action = TypeAction.Convertir;
        public string Vers = "";
        public int? Qualite;
        public int? LargeurMax;
        public double? TailleMaxMo;
        public bool Nettoyer = true;
        public double? Debut;
        public double? Duree;
        public string TexteFiligrane = "";
        public bool OcrPdf;
        public Destination Destination = Destination.ACote;
        public string DossierChoisi = "";

        public long? TailleMaxOctets => TailleMaxMo > 0 ? (long?)(TailleMaxMo.Value * 1024 * 1024) : null;

        public Demande Copie() => (Demande)MemberwiseClone();
    }

    /// <summary>Résultat produit dans un dossier de travail, avant livraison.</summary>
    public class ResultatLocal
    {
        public string Fichier;
        public string Note = "";
        public bool ObjectifAtteint = true;

        public ResultatLocal(string fichier, string note = "", bool atteint = true)
        {
            Fichier = fichier;
            Note = note ?? "";
            ObjectifAtteint = atteint;
        }

        public static ResultatLocal Meilleur(List<string> essais, long cible)
        {
            var existants = essais.Where(File.Exists).ToList();
            if (existants.Count == 0) throw new ErreurRsolve("La compression n'a rien produit.");
            var ok = existants.Where(e => new FileInfo(e).Length <= cible).ToList();
            if (ok.Count > 0) return new ResultatLocal(ok.OrderByDescending(e => new FileInfo(e).Length).First());
            return new ResultatLocal(existants.OrderBy(e => new FileInfo(e).Length).First(),
                "Taille demandée impossible à atteindre, voici le plus léger obtenu", false);
        }
    }

    /// <summary>Ce qui a été livré à l'utilisateur.</summary>
    public class Resultat
    {
        public string Chemin = "";
        public string Ou = "PC";
        public string Note = "";
        public long Avant;
        public long Apres;
        public bool ObjectifAtteint = true;
        public bool EstDossier;
        public string Destination = "";
    }

    /// <summary>Erreur dont le message peut être montré tel quel.</summary>
    public class ErreurRsolve : Exception
    {
        public ErreurRsolve(string message) : base(message) { }
        public ErreurRsolve(string message, Exception inner) : base(message, inner) { }
    }
}
