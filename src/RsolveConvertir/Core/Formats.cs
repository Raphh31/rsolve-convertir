using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RsolveConvertir.Core
{
    public enum Famille { Inconnue, Image, Raw, Pdf, Texte, Tableur, Presentation, Balisage, Livre, Video, Audio, Donnees, Archive }

    /// <summary>Familles de formats et ce que le PC sait faire seul.</summary>
    public static class Formats
    {
        static readonly Dictionary<string, Famille> Familles = new Dictionary<string, Famille>(StringComparer.OrdinalIgnoreCase);

        static Formats()
        {
            void Ajouter(Famille f, string liste) { foreach (var e in liste.Split(' ')) Familles[e] = f; }
            Ajouter(Famille.Image, "jpg jpeg jfif png webp gif bmp tif tiff heic heif avif ico psd svg tga jxl");
            Ajouter(Famille.Raw, "dng cr2 cr3 nef arw orf rw2 raf srw pef");
            Ajouter(Famille.Pdf, "pdf");
            Ajouter(Famille.Texte, "doc docx odt rtf txt wpd pages");
            Ajouter(Famille.Tableur, "xls xlsx ods csv");
            Ajouter(Famille.Presentation, "ppt pptx odp pps ppsx key");
            Ajouter(Famille.Balisage, "md markdown html htm rst org");
            Ajouter(Famille.Livre, "epub mobi azw azw3 fb2 lit pdb cbz");
            Ajouter(Famille.Video, "mp4 mov mkv avi webm wmv flv m4v 3gp mpg mpeg ts mts m2ts");
            Ajouter(Famille.Audio, "mp3 m4a aac wav flac ogg opus wma aiff aif amr m4b");
            Ajouter(Famille.Donnees, "json");
            Ajouter(Famille.Archive, "zip rar 7z tar gz tgz bz2 xz");
        }

        public static string Ext(string cheminOuExt)
        {
            var e = cheminOuExt ?? "";
            if (e.IndexOf('.') >= 0 || e.IndexOf('\\') >= 0 || e.IndexOf('/') >= 0) e = Path.GetExtension(e);
            return Normaliser(e);
        }

        public static string Normaliser(string ext)
        {
            var e = (ext ?? "").Trim().TrimStart('.').ToLowerInvariant();
            switch (e)
            {
                case "jpeg": case "jfif": return "jpg";
                case "tif": return "tiff";
                case "htm": return "html";
                case "markdown": return "md";
                case "aif": return "aiff";
                case "heif": return "heic";
                case "tgz": return "gz";
                default: return e;
            }
        }

        public static Famille FamilleDe(string cheminOuExt)
        {
            var e = (cheminOuExt ?? "");
            if (e.IndexOf('.') >= 0 || e.IndexOf('\\') >= 0) e = Path.GetExtension(e);
            e = e.Trim().TrimStart('.');
            return Familles.TryGetValue(e, out var f) ? f : Famille.Inconnue;
        }

        public static bool EstMedia(Famille f) => f == Famille.Video || f == Famille.Audio;

        public static readonly string[] SortiesImages = { "jpg", "png", "webp", "avif", "gif", "tiff", "bmp", "ico", "pdf" };
        public static readonly string[] SortiesVideos = { "mp4", "mkv", "webm", "mov", "gif", "mp3", "m4a", "wav", "flac", "ogg", "opus" };
        public static readonly string[] SortiesAudios = { "mp3", "m4a", "wav", "flac", "ogg", "opus" };

        /// <summary>Formats de sortie que le PC sait produire seul pour cette extension.</summary>
        public static List<string> SortiesLocales(string ext, CapacitesLocales cap)
        {
            var e = Normaliser(ext);
            var f = FamilleDe(e);
            var res = new List<string>();
            switch (f)
            {
                case Famille.Image:
                case Famille.Raw:
                    if (cap.LitImage(e)) res.AddRange(SortiesImages.Where(s => s == "pdf" || cap.EcritImage(s)));
                    break;
                case Famille.Pdf:
                    if (cap.RenduPdf) res.AddRange(new[] { "png", "jpg" });
                    if (cap.Word) res.Add("docx");
                    break;
                case Famille.Texte:
                    if (cap.Word && e != "pages" && e != "wpd") res.AddRange(new[] { "pdf", "docx", "odt", "rtf", "txt", "html" });
                    break;
                case Famille.Tableur:
                    // CSV, JSON et XLSX simples : faits par l'appli elle-même
                    if (e == "csv" || e == "xlsx") res.AddRange(new[] { "csv", "xlsx", "json" });
                    if (cap.Excel) res.AddRange(new[] { "pdf", "xlsx", "ods", "csv", "html" });
                    break;
                case Famille.Presentation:
                    if (cap.PowerPoint && e != "key") res.AddRange(new[] { "pdf", "pptx", "odp" });
                    break;
                case Famille.Video:
                    res.AddRange(SortiesVideos);
                    break;
                case Famille.Audio:
                    res.AddRange(SortiesAudios);
                    break;
                case Famille.Donnees:
                    res.AddRange(new[] { "csv", "xlsx" });
                    break;
                case Famille.Archive:
                    res.Add("zip");
                    break;
            }
            return res.Distinct().Where(s => s != e).ToList();
        }

        public static string Libelle(string ext)
        {
            switch (Normaliser(ext))
            {
                case "docx": return "Word";
                case "xlsx": return "Excel";
                case "pptx": return "PowerPoint";
                case "odt": return "ODT";
                case "ods": return "ODS";
                case "odp": return "ODP";
                case "txt": return "Texte";
                case "md": return "Markdown";
                case "azw3": return "Kindle";
                default: return Normaliser(ext).ToUpperInvariant();
            }
        }

        public static string NomFamille(Famille f)
        {
            switch (f)
            {
                case Famille.Image: return "Image";
                case Famille.Raw: return "Photo RAW";
                case Famille.Pdf: return "PDF";
                case Famille.Texte: return "Document";
                case Famille.Tableur: return "Tableur";
                case Famille.Presentation: return "Présentation";
                case Famille.Balisage: return "Page / Markdown";
                case Famille.Livre: return "Livre";
                case Famille.Video: return "Vidéo";
                case Famille.Audio: return "Son";
                case Famille.Donnees: return "Données";
                case Famille.Archive: return "Archive";
                default: return "Fichier";
            }
        }

        static readonly HashSet<string> Interdites = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "exe", "dll", "bat", "cmd", "ps1", "vbs", "js", "jar", "msi", "scr", "com", "lnk", "sys" };

        public static bool EstInterdit(string chemin) => Interdites.Contains(Ext(chemin));
    }

    /// <summary>Ce que ce PC sait faire sans le lab : moteur d'images, rendu PDF de Windows, Office installé…</summary>
    public class CapacitesLocales
    {
        public HashSet<string> ImagesLues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> ImagesEcrites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public bool RenduPdf;
        public bool Word, Excel, PowerPoint;

        static readonly Dictionary<string, string> Coders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            { { "jpg", "jpeg" }, { "tiff", "tiff" }, { "svg", "svg" } };

        static string Coder(string ext) => Coders.TryGetValue(ext, out var c) ? c : ext;

        public bool LitImage(string ext) => ImagesLues.Contains(Coder(ext));
        public bool EcritImage(string ext) => ImagesEcrites.Contains(Coder(ext));
    }
}
