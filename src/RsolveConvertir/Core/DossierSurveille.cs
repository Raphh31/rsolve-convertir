using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using RsolveConvertir.Infra;

namespace RsolveConvertir.Core
{
    /// <summary>
    /// Dossier surveillé : tout fichier posé dans le dossier est traité avec le préréglage choisi.
    /// Résultats dans « Convertis », originaux rangés (jamais supprimés) dans « Originaux ».
    /// </summary>
    public static class DossierSurveille
    {
        static FileSystemWatcher _veilleur;
        static readonly BlockingCollection<string> File_ = new BlockingCollection<string>();
        static readonly HashSet<string> EnCours = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static Thread _travailleur;
        static CancellationTokenSource _arret;

        public static event Action<string, string, bool> Notifier; // titre, texte, erreur
        public static event Action Change;

        public static bool Actif => _veilleur != null;

        public static string Dossier
        {
            get
            {
                var d = Reglages.Lire("surveille.dossier");
                return string.IsNullOrWhiteSpace(d)
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Rsolve Convertir", "À convertir")
                    : d;
            }
            set => Reglages.Ecrire("surveille.dossier", value);
        }

        public static string NomPrereglage
        {
            get => Reglages.Lire("surveille.prereglage", Prereglages.Tous[0].Nom);
            set => Reglages.Ecrire("surveille.prereglage", value);
        }

        public static bool ActifAuDemarrage
        {
            get => Reglages.LireBool("surveille.actif", false);
            set => Reglages.EcrireBool("surveille.actif", value);
        }

        public static string DossierConvertis => Path.Combine(Dossier, "Convertis");
        public static string DossierOriginaux => Path.Combine(Dossier, "Originaux");
        public static string DossierNonConvertis => Path.Combine(Dossier, "Non convertis");

        public static void Demarrer()
        {
            Arreter();
            Directory.CreateDirectory(Dossier);
            Directory.CreateDirectory(DossierConvertis);
            Directory.CreateDirectory(DossierOriginaux);
            _arret = new CancellationTokenSource();
            _veilleur = new FileSystemWatcher(Dossier) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size };
            _veilleur.Created += (s, e) => Ajouter(e.FullPath);
            _veilleur.Renamed += (s, e) => Ajouter(e.FullPath);
            _veilleur.EnableRaisingEvents = true;
            var arret = _arret.Token;
            _travailleur = new Thread(() => Boucle(arret)) { IsBackground = true, Name = "Rsolve.Surveillance" };
            _travailleur.Start();
            foreach (var f in Directory.GetFiles(Dossier)) Ajouter(f);
            Change?.Invoke();
        }

        public static void Arreter()
        {
            try { _veilleur?.Dispose(); } catch { }
            _veilleur = null;
            try { _arret?.Cancel(); } catch { }
            Change?.Invoke();
        }

        static bool Ignorer(string chemin)
        {
            var nom = Path.GetFileName(chemin);
            if (nom.StartsWith("~$") || nom.StartsWith(".")) return true;
            var ext = Path.GetExtension(nom).ToLowerInvariant();
            return ext == ".tmp" || ext == ".crdownload" || ext == ".part" || ext == ".partial" || ext == ".ini" || nom.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase);
        }

        static void Ajouter(string chemin)
        {
            if (Ignorer(chemin) || Directory.Exists(chemin)) return;
            lock (EnCours)
            {
                if (!EnCours.Add(chemin)) return;
            }
            File_.Add(chemin);
        }

        /// <summary>Attend que la copie du fichier soit terminée (taille stable, fichier libre).</summary>
        static bool AttendreFichierPret(string chemin, CancellationToken arret)
        {
            long taille = -1;
            for (int i = 0; i < 600 && !arret.IsCancellationRequested; i++)
            {
                if (!File.Exists(chemin)) return false;
                try
                {
                    var t = new FileInfo(chemin).Length;
                    if (t == taille && t > 0)
                    {
                        using (File.Open(chemin, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                        return true;
                    }
                    taille = t;
                }
                catch (IOException) { }
                Thread.Sleep(1500);
            }
            return false;
        }

        static void Boucle(CancellationToken arret)
        {
            var lot = new List<string>();
            while (!arret.IsCancellationRequested)
            {
                string chemin;
                try
                {
                    if (!File_.TryTake(out chemin, 3000, arret))
                    {
                        // File vide : on traite le lot d'images en attente (préréglage « un seul PDF »)
                        if (lot.Count > 0) { TraiterLotPdf(lot, arret); lot.Clear(); }
                        continue;
                    }
                }
                catch (OperationCanceledException) { return; }
                try
                {
                    if (!AttendreFichierPret(chemin, arret)) continue;
                    var pr = Prereglages.Par(NomPrereglage);
                    var famille = Formats.FamilleDe(chemin);
                    if (!pr.Accepte(famille) || Formats.EstInterdit(chemin))
                    {
                        Ranger(chemin, DossierNonConvertis);
                        Notifier?.Invoke("Fichier ignoré", Path.GetFileName(chemin) + " ne va pas avec « " + pr.Nom + " ».", true);
                        continue;
                    }
                    if (pr.UnSeulPdf) { lot.Add(chemin); continue; }
                    var d = pr.Demande.Copie();
                    d.Destination = Destination.Dossier;
                    d.DossierChoisi = DossierConvertis;
                    d.Nettoyer = true;
                    if (d.Action == TypeAction.Convertir && Formats.Ext(chemin) == Formats.Normaliser(d.Vers))
                    {
                        Ranger(chemin, DossierOriginaux);
                        continue;
                    }
                    var r = Aiguillage.Traiter(chemin, d, null, null, arret);
                    Ranger(chemin, DossierOriginaux);
                    Notifier?.Invoke("Converti", Path.GetFileName(chemin) + " → " + Path.GetFileName(r.Chemin), false);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    Journal.Erreur("Dossier surveillé", ex);
                    try { Ranger(chemin, DossierNonConvertis); } catch { }
                    Notifier?.Invoke("Échec", Path.GetFileName(chemin) + " : " + (ex is ErreurRsolve ? ex.Message : "erreur inattendue"), true);
                }
                finally
                {
                    lock (EnCours) EnCours.Remove(chemin);
                }
            }
        }

        static void TraiterLotPdf(List<string> images, CancellationToken arret)
        {
            try
            {
                var d = new Demande { Action = TypeAction.Convertir, Vers = "pdf", Destination = Destination.Dossier, DossierChoisi = DossierConvertis };
                var r = Aiguillage.ImagesEnUnPdf(images, d, arret);
                foreach (var i in images) Ranger(i, DossierOriginaux);
                Notifier?.Invoke("PDF créé", images.Count + " image(s) → " + Path.GetFileName(r.Chemin), false);
            }
            catch (Exception ex)
            {
                Journal.Erreur("Dossier surveillé (PDF)", ex);
                foreach (var i in images) try { Ranger(i, DossierNonConvertis); } catch { }
                Notifier?.Invoke("Échec", ex is ErreurRsolve ? ex.Message : "Erreur inattendue pendant la création du PDF", true);
            }
        }

        static void Ranger(string fichier, string dossier)
        {
            if (!File.Exists(fichier)) return;
            Directory.CreateDirectory(dossier);
            var dest = AppPaths.CheminLibre(dossier, Path.GetFileNameWithoutExtension(fichier), Path.GetExtension(fichier));
            File.Move(fichier, dest);
        }
    }
}
