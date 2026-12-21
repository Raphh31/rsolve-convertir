using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using RsolveConvertir.Infra;
using RsolveConvertir.Local;

namespace RsolveConvertir.Core
{
    public enum Lieu { Pc, Lab, Aucun }

    /// <summary>Décide où chaque fichier est traité (PC ou Rsolve Lab), lance le travail et range le résultat.</summary>
    public static class Aiguillage
    {
        public static readonly CapacitesLocales Capacites = new CapacitesLocales();

        public static void Detecter()
        {
            Images.DetecterFormats(Capacites);
            Capacites.RenduPdf = Pdf.RenduDisponible;
            Bureautique.Detecter(Capacites);
        }

        static Lieu Choisir(bool pc, bool lab)
        {
            switch (Reglages.Mode)
            {
                case ModeLab.PcUniquement: return pc ? Lieu.Pc : Lieu.Aucun;
                case ModeLab.LabDabord: return lab ? Lieu.Lab : (pc ? Lieu.Pc : Lieu.Aucun);
                default: return pc ? Lieu.Pc : (lab ? Lieu.Lab : Lieu.Aucun);
            }
        }

        public static Lieu OuConvertir(string ext, string vers)
        {
            var e = Formats.Normaliser(ext);
            var v = Formats.Normaliser(vers);
            return Choisir(Formats.SortiesLocales(e, Capacites).Contains(v), Lab.Instance.Peut(e, v));
        }

        /// <summary>Formats proposés pour un fichier : ceux du PC, plus ceux du lab s'il est utilisable.</summary>
        public static List<string> SortiesPossibles(string ext)
        {
            var res = Formats.SortiesLocales(ext, Capacites);
            if (Reglages.Mode != ModeLab.PcUniquement) res.AddRange(Lab.Instance.Sorties(ext));
            var ordre = new List<string>(Formats.SortiesImages.Concat(Formats.SortiesVideos)
                .Concat(new[] { "docx", "odt", "rtf", "txt", "html", "md", "epub", "mobi", "azw3", "fb2", "xlsx", "ods", "csv", "json", "pptx", "odp", "zip" }));
            return res.Distinct().OrderBy(s => ordre.IndexOf(s) < 0 ? 999 : ordre.IndexOf(s)).ToList();
        }

        static bool LabUtilisable => Reglages.Mode != ModeLab.PcUniquement && Lab.Instance.Joignable;

        // ---------------------------------------------------------------- traitement d'un fichier

        public static Resultat Traiter(string source, Demande d, IProgress<double> progression, Action<string> etape, CancellationToken annulation)
        {
            if (!File.Exists(source)) throw new ErreurRsolve("Fichier introuvable.");
            if (Formats.EstInterdit(source)) throw new ErreurRsolve("Les programmes et scripts ne sont pas convertis.");
            var tmp = AppPaths.NouveauDossierTemp();
            try
            {
                var avant = new FileInfo(source).Length;
                ResultatLocal r;
                var ou = "PC";
                switch (d.Action)
                {
                    case TypeAction.Compresser:
                        var cible = d.TailleMaxOctets ?? throw new ErreurRsolve("Indique la taille maximale en Mo.");
                        if (avant <= cible)
                            return new Resultat { Chemin = source, Avant = avant, Apres = avant, Note = "Déjà sous la taille demandée, rien à faire", Ou = "PC" };
                        r = Compresser(source, cible, tmp, progression, etape, annulation, ref ou);
                        break;
                    case TypeAction.Nettoyer:
                        if (!Metadonnees.Gere(source)) throw new ErreurRsolve("Ce type de fichier n'a pas de métadonnées que l'appli sait retirer.");
                        if (Formats.EstMedia(Formats.FamilleDe(source))) AssurerFfmpeg(progression, etape, annulation);
                        r = new ResultatLocal(Metadonnees.Nettoyer(source, tmp, annulation));
                        break;
                    case TypeAction.Filigrane:
                        r = Filigrane.Appliquer(source, d.TexteFiligrane, tmp, d, progression);
                        break;
                    case TypeAction.Ocr:
                        r = Ocr(source, d, tmp, progression, etape, annulation, ref ou);
                        break;
                    case TypeAction.Caviarder:
                        throw new ErreurRsolve("Le caviardage se fait depuis l'écran de dessin des zones.");
                    default:
                        r = Convertir(source, d, tmp, progression, etape, annulation, ref ou);
                        break;
                }
                annulation.ThrowIfCancellationRequested();
                return Livrer(source, r, d, ou, avant, annulation);
            }
            finally
            {
                AppPaths.Supprimer(tmp);
            }
        }

        static ResultatLocal Convertir(string source, Demande d, string tmp, IProgress<double> progression, Action<string> etape,
            CancellationToken annulation, ref string ou)
        {
            var ext = Formats.Ext(source);
            var vers = Formats.Normaliser(d.Vers);
            var lieu = OuConvertir(ext, vers);
            if (lieu == Lieu.Aucun)
            {
                if (Reglages.Mode == ModeLab.PcUniquement && Lab.Instance.Peut(ext, vers))
                    throw new ErreurRsolve("Cette conversion passe par Rsolve Lab, désactivé dans les réglages (mode « PC uniquement »).");
                if (!Lab.Instance.Joignable)
                    throw new ErreurRsolve(Formats.Libelle(ext) + " vers " + Formats.Libelle(vers) + " passe par Rsolve Lab, qui n'est pas joignable (Réglages).");
                throw new ErreurRsolve("Conversion " + Formats.Libelle(ext) + " vers " + Formats.Libelle(vers) + " impossible.");
            }

            if (lieu == Lieu.Lab)
            {
                ou = "Rsolve Lab";
                etape?.Invoke("Envoi à Rsolve Lab");
                var p = new Dictionary<string, string> { ["vers"] = vers, ["nettoyer"] = d.Nettoyer ? "true" : "false" };
                if (d.Qualite > 0) p["qualite"] = d.Qualite.ToString();
                if (d.LargeurMax > 0) p["largeur_max"] = d.LargeurMax.ToString();
                if (d.Debut > 0) p["debut"] = Format.Nombre(d.Debut.Value);
                if (d.Duree > 0) p["duree"] = Format.Nombre(d.Duree.Value);
                if (d.TailleMaxMo > 0) p["taille_max_mo"] = Format.Nombre(d.TailleMaxMo.Value);
                var res = Lab.Instance.Envoyer("/api/convertir", source, p, tmp, progression, annulation);
                return DezipperPagesSiBesoin(res, ext, tmp);
            }

            etape?.Invoke("Conversion sur le PC");
            var f = Formats.FamilleDe(ext);
            ResultatLocal r;
            if (f == Famille.Image || f == Famille.Raw)
                r = new ResultatLocal(vers == "pdf" ? Pdf.ImagesVersPdf(new[] { source }, tmp, d) : Images.Convertir(source, vers, d, tmp));
            else if (f == Famille.Pdf && (vers == "png" || vers == "jpg"))
            {
                var dossier = Path.Combine(tmp, "pages");
                Directory.CreateDirectory(dossier);
                var pages = Pdf.Rendre(source, dossier, vers, 150, 88, null, (n, total) => progression?.Report(n * 100.0 / total));
                r = pages.Count == 1 ? new ResultatLocal(pages[0].Fichier) : new ResultatLocal(dossier, pages.Count + " pages");
            }
            else if (Formats.EstMedia(f))
            {
                AssurerFfmpeg(progression, etape, annulation);
                etape?.Invoke("Conversion sur le PC");
                r = Media.Convertir(source, vers, d, tmp, progression, annulation);
            }
            else if (f == Famille.Archive)
                r = new ResultatLocal(Archives.VersZip(source, tmp, annulation));
            else if ((f == Famille.Donnees || ext == "csv" || ext == "xlsx") && (vers == "csv" || vers == "json" || vers == "xlsx")
                     && !(ext == "xlsx" && vers == "xlsx"))
                r = new ResultatLocal(Donnees.Convertir(source, vers, tmp));
            else
            {
                etape?.Invoke("Conversion avec Office");
                r = new ResultatLocal(Bureautique.Convertir(source, vers, tmp));
            }

            // Taille maximale demandée en plus de la conversion
            if (d.TailleMaxOctets.HasValue && File.Exists(r.Fichier) && new FileInfo(r.Fichier).Length > d.TailleMaxOctets.Value)
            {
                etape?.Invoke("Compression");
                var tmp2 = Path.Combine(tmp, "compression");
                Directory.CreateDirectory(tmp2);
                var ouC = ou;
                var c = Compresser(r.Fichier, d.TailleMaxOctets.Value, tmp2, progression, etape, annulation, ref ouC);
                if (ouC != ou) ou = ou + " + " + ouC;
                c.Note = string.Join(". ", new[] { r.Note, c.Note }.Where(x => !string.IsNullOrEmpty(x)));
                r = c;
            }

            // Office et PDF écrivent l'auteur et le logiciel dans le fichier : on les retire
            if (d.Nettoyer && File.Exists(r.Fichier))
            {
                var e = Formats.Ext(r.Fichier);
                if (e == "pdf" || Metadonnees.ZipBureautique(e))
                {
                    var tmp3 = Path.Combine(tmp, "propre");
                    Directory.CreateDirectory(tmp3);
                    try { r.Fichier = Metadonnees.Nettoyer(r.Fichier, tmp3, annulation); }
                    catch (Exception ex) { Journal.Erreur("Nettoyage après conversion", ex); }
                }
            }
            return r;
        }

        /// <summary>Un PDF de plusieurs pages converti en images par le lab revient en ZIP : on le range en dossier.</summary>
        static ResultatLocal DezipperPagesSiBesoin(ResultatLocal r, string ext, string tmp)
        {
            if (ext != "pdf" || Formats.Ext(r.Fichier) != "zip") return r;
            var dossier = Path.Combine(tmp, "pages");
            Archives.Extraire(r.Fichier, dossier, CancellationToken.None);
            return new ResultatLocal(dossier, r.Note);
        }

        static ResultatLocal Compresser(string source, long cible, string tmp, IProgress<double> progression, Action<string> etape,
            CancellationToken annulation, ref string ou)
        {
            var f = Formats.FamilleDe(source);
            if (f == Famille.Image || f == Famille.Raw)
            {
                etape?.Invoke("Compression sur le PC");
                return Images.Compresser(source, cible, tmp);
            }
            if (Formats.EstMedia(f))
            {
                AssurerFfmpeg(progression, etape, annulation);
                etape?.Invoke("Compression sur le PC");
                return Media.Compresser(source, cible, tmp, progression, annulation);
            }
            if (f == Famille.Pdf)
            {
                // Le lab garde le texte sélectionnable (Ghostscript) : on le préfère quand il répond
                if (LabUtilisable)
                {
                    ou = "Rsolve Lab";
                    etape?.Invoke("Envoi à Rsolve Lab");
                    var p = new Dictionary<string, string> { ["taille_max_mo"] = Format.Nombre(cible / 1048576.0) };
                    return Lab.Instance.Envoyer("/api/compresser", source, p, tmp, progression, annulation);
                }
                etape?.Invoke("Compression sur le PC");
                return Pdf.CompresserEnImages(source, cible, tmp);
            }
            if (Bureautique.Recompressible(source))
            {
                etape?.Invoke("Compression des photos du document");
                var r = Bureautique.Compresser(source, cible, tmp);
                if (r.ObjectifAtteint) return r;
            }
            return Archives.Compresser(source, Path.GetFileName(source), cible, tmp);
        }

        static ResultatLocal Ocr(string source, Demande d, string tmp, IProgress<double> progression, Action<string> etape,
            CancellationToken annulation, ref string ou)
        {
            var f = Formats.FamilleDe(source);
            if (f != Famille.Image && f != Famille.Raw && f != Famille.Pdf) throw new ErreurRsolve("L'OCR se fait sur les images et les PDF.");
            var labOcr = LabUtilisable && Lab.Instance.OcrDisponible;
            if (d.OcrPdf)
            {
                if (!labOcr) throw new ErreurRsolve("Le PDF cherchable se fait sur Rsolve Lab, qui n'est pas joignable (Réglages).");
                ou = "Rsolve Lab";
                etape?.Invoke("Reconnaissance du texte sur Rsolve Lab");
                return Lab.Instance.Envoyer("/api/ocr", source, new Dictionary<string, string> { ["sortie"] = "pdf" }, tmp, progression, annulation);
            }
            // Texte brut : sur le PC (moteur de Windows), sinon sur le lab
            if (Local.Ocr.Disponible || !labOcr)
            {
                etape?.Invoke("Reconnaissance du texte sur le PC");
                return new ResultatLocal(Local.Ocr.Extraire(source, tmp, progression));
            }
            ou = "Rsolve Lab";
            etape?.Invoke("Reconnaissance du texte sur Rsolve Lab");
            return Lab.Instance.Envoyer("/api/ocr", source, new Dictionary<string, string> { ["sortie"] = "txt" }, tmp, progression, annulation);
        }

        /// <summary>Caviardage avec les zones dessinées par l'utilisateur (proportions de page, page à partir de 0).</summary>
        public static Resultat Caviarder(string source, Dictionary<int, List<System.Windows.Rect>> zones, Demande d, CancellationToken annulation)
        {
            var tmp = AppPaths.NouveauDossierTemp();
            try
            {
                var dd = d.Copie();
                dd.Action = TypeAction.Caviarder;
                var r = Caviardage.Appliquer(source, zones, tmp);
                return Livrer(source, r, dd, "PC", new FileInfo(source).Length, annulation);
            }
            finally
            {
                AppPaths.Supprimer(tmp);
            }
        }

        static void AssurerFfmpeg(IProgress<double> progression, Action<string> etape, CancellationToken annulation)
        {
            if (Media.Disponible) return;
            etape?.Invoke("Téléchargement de ffmpeg (une seule fois)");
            Media.Telecharger(progression, annulation);
            progression?.Report(0);
        }

        // ---------------------------------------------------------------- livraison

        static Resultat Livrer(string source, ResultatLocal r, Demande d, string ou, long avant, CancellationToken annulation)
        {
            var res = new Resultat { Ou = ou, Note = r.Note, Avant = avant, ObjectifAtteint = r.ObjectifAtteint };
            if (Directory.Exists(r.Fichier))
            {
                if (d.Destination == Destination.Paperless) throw new ErreurRsolve("Plusieurs pages : choisis un dossier plutôt que Paperless.");
                res.Chemin = Livraison.RangerDossier(r.Fichier, source, d, " - pages");
                res.EstDossier = true;
                res.Apres = Directory.GetFiles(res.Chemin).Sum(x => new FileInfo(x).Length);
            }
            else
            {
                res.Apres = new FileInfo(r.Fichier).Length;
                if (d.Destination == Destination.Paperless)
                {
                    var nom = Path.Combine(Path.GetDirectoryName(r.Fichier),
                        AppPaths.NomSur(Path.GetFileNameWithoutExtension(source) + Livraison.Suffixe(d.Action)) + "." + Formats.Ext(r.Fichier));
                    if (!string.Equals(nom, r.Fichier, StringComparison.OrdinalIgnoreCase)) File.Move(r.Fichier, nom);
                    Livraison.EnvoyerPaperless(nom, Path.GetFileNameWithoutExtension(source), annulation);
                    res.Destination = "Paperless";
                    res.Chemin = "";
                }
                else
                {
                    res.Chemin = Livraison.Ranger(r.Fichier, source, d);
                    res.Destination = d.Destination == Destination.Samba ? "Partage du lab" : "";
                }
            }
            Historique.Ajouter(source, d, res);
            return res;
        }

        /// <summary>Plusieurs images vers un seul PDF (scans, captures…).</summary>
        public static Resultat ImagesEnUnPdf(IList<string> images, Demande d, CancellationToken annulation)
        {
            var tmp = AppPaths.NouveauDossierTemp();
            try
            {
                var pdf = Pdf.ImagesVersPdf(images, tmp, d);
                var avant = images.Sum(i => new FileInfo(i).Length);
                var nomSource = Path.Combine(Path.GetDirectoryName(images[0]),
                    Path.GetFileNameWithoutExtension(images[0]) + (images.Count > 1 ? " (+" + (images.Count - 1) + ")" : "") + ".pdf");
                var dd = d.Copie();
                dd.Action = TypeAction.Convertir;
                if (dd.TailleMaxOctets.HasValue && new FileInfo(pdf).Length > dd.TailleMaxOctets.Value)
                {
                    var tmp2 = Path.Combine(tmp, "compression");
                    Directory.CreateDirectory(tmp2);
                    var ou = "PC";
                    var c = Compresser(pdf, dd.TailleMaxOctets.Value, tmp2, null, null, annulation, ref ou);
                    return Livrer(nomSource, c, dd, ou, avant, annulation);
                }
                return Livrer(nomSource, new ResultatLocal(pdf), dd, "PC", avant, annulation);
            }
            finally
            {
                AppPaths.Supprimer(tmp);
            }
        }
    }
}
