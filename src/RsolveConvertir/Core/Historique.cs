using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RsolveConvertir.Infra;

namespace RsolveConvertir.Core
{
    public class EntreeHistorique
    {
        // Propriétés (et non champs) : l'interface s'y lie
        public DateTime Date { get; set; }
        public string Nom { get; set; } = "";
        public string Action { get; set; } = "";
        public string Ou { get; set; } = "";
        public long Avant { get; set; }
        public long Apres { get; set; }
        public string Chemin { get; set; } = "";

        public string DateTexte => Date.ToString("dd/MM/yyyy HH:mm");
        public string Tailles => Format.Taille(Avant) + " → " + Format.Taille(Apres);
        public bool Ouvrable => !string.IsNullOrEmpty(Chemin) && (File.Exists(Chemin) || Directory.Exists(Chemin));
    }

    /// <summary>Historique local des conversions (jamais envoyé nulle part), désactivable et effaçable.</summary>
    public static class Historique
    {
        static string Fichier => Path.Combine(AppPaths.Donnees, "historique.txt");
        static readonly object Verrou = new object();
        public static event Action Change;

        public static void Ajouter(string source, Demande d, Resultat r)
        {
            if (!Reglages.Historique) return;
            string action;
            switch (d.Action)
            {
                case TypeAction.Compresser: action = "Compressé (max " + Format.NombreFr(d.TailleMaxMo ?? 0) + " Mo)"; break;
                case TypeAction.Nettoyer: action = "Métadonnées retirées"; break;
                case TypeAction.Filigrane: action = "Filigrane"; break;
                case TypeAction.Caviarder: action = "Caviardé"; break;
                case TypeAction.Ocr: action = d.OcrPdf ? "PDF cherchable (OCR)" : "Texte extrait (OCR)"; break;
                default:
                    // Plusieurs images assemblées : la « source » est le nom du PDF à créer
                    var de = File.Exists(source) ? Formats.Libelle(Formats.Ext(source)) : "Images";
                    action = de + " → " + Formats.Libelle(Formats.Ext(r.Chemin.Length > 0 ? r.Chemin : d.Vers));
                    break;
            }
            var ou = r.Ou + (string.IsNullOrEmpty(r.Destination) ? "" : ", " + r.Destination);
            var ligne = string.Join("\t", DateTime.Now.ToString("o", CultureInfo.InvariantCulture), Propre(Path.GetFileName(source)), Propre(action),
                Propre(ou), r.Avant, r.Apres, Propre(r.Chemin));
            lock (Verrou)
            {
                try { File.AppendAllText(Fichier, ligne + Environment.NewLine, Encoding.UTF8); } catch { }
            }
            try { Change?.Invoke(); } catch { }
        }

        static string Propre(string s) => (s ?? "").Replace("\t", " ").Replace("\r", " ").Replace("\n", " ");

        public static List<EntreeHistorique> Lire(int max = 500)
        {
            var res = new List<EntreeHistorique>();
            lock (Verrou)
            {
                try
                {
                    if (!File.Exists(Fichier)) return res;
                    foreach (var l in Enumerable.Reverse(File.ReadAllLines(Fichier, Encoding.UTF8)).Take(max))
                    {
                        var c = l.Split('\t');
                        if (c.Length < 7) continue;
                        DateTime.TryParse(c[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date);
                        long.TryParse(c[4], out var avant);
                        long.TryParse(c[5], out var apres);
                        res.Add(new EntreeHistorique { Date = date, Nom = c[1], Action = c[2], Ou = c[3], Avant = avant, Apres = apres, Chemin = c[6] });
                    }
                }
                catch { }
            }
            return res;
        }

        public static void Effacer()
        {
            lock (Verrou)
            {
                try { if (File.Exists(Fichier)) File.Delete(Fichier); } catch { }
            }
            try { Change?.Invoke(); } catch { }
        }
    }
}
