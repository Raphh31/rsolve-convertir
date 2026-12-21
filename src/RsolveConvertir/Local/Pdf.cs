using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ImageMagick;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using RsolveConvertir.Core;
using RsolveConvertir.Infra;
using WinPdf = Windows.Data.Pdf;
using WinFlux = Windows.Storage.Streams;

namespace RsolveConvertir.Local
{
    /// <summary>
    /// PDF : PDFsharp pour assembler, découper, pivoter, protéger ; le moteur PDF de Windows pour transformer les pages en images.
    /// </summary>
    public static class Pdf
    {
        /// <summary>Windows 10 ou 11 (lu dans le registre : la version donnée par .NET dépend du manifeste de l'exe).</summary>
        public static bool RenduDisponible
        {
            get
            {
                try
                {
                    using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                        return k?.GetValue("CurrentMajorVersionNumber") is int v && v >= 10;
                }
                catch { return Environment.OSVersion.Version.Major >= 10; }
            }
        }

        // ---------------------------------------------------------------- ouverture

        static PdfDocument Ouvrir(string chemin, PdfDocumentOpenMode mode, string motDePasse = null)
        {
            try
            {
                return string.IsNullOrEmpty(motDePasse) ? PdfReader.Open(chemin, mode) : PdfReader.Open(chemin, motDePasse, mode);
            }
            catch (Exception ex) when (ex.Message.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                throw new ErreurRsolve(string.IsNullOrEmpty(motDePasse)
                    ? "Ce PDF est protégé par un mot de passe. Retire-le d'abord (onglet PDF)."
                    : "Mot de passe incorrect.", ex);
            }
            catch (Exception ex)
            {
                throw new ErreurRsolve("PDF illisible ou abîmé.", ex);
            }
        }

        public static int NombrePages(string chemin)
        {
            using (var d = Ouvrir(chemin, PdfDocumentOpenMode.Import)) return d.PageCount;
        }

        // ---------------------------------------------------------------- images vers PDF

        /// <summary>Une page A4 par image, image centrée et agrandie au maximum (orientation selon l'image).</summary>
        public static string ImagesVersPdf(IEnumerable<string> images, string tmp, Demande d)
        {
            var sortie = Path.Combine(tmp, "resultat.pdf");
            var ouvertes = new List<XImage>();
            using (var doc = new PdfDocument())
            {
                foreach (var src in images)
                {
                    var fichier = Images.VersJpegOuPng(src, tmp, d);
                    var img = XImage.FromFile(fichier);
                    ouvertes.Add(img);
                    var page = doc.AddPage();
                    var paysage = img.PixelWidth > img.PixelHeight;
                    page.Width = XUnit.FromPoint(paysage ? 842 : 595);
                    page.Height = XUnit.FromPoint(paysage ? 595 : 842);
                    PlacerImage(page, img, 0);
                }
                doc.Info.Creator = "";
                doc.Save(sortie);
            }
            foreach (var i in ouvertes) i.Dispose();
            return sortie;
        }

        static void PlacerImage(PdfPage page, XImage img, double marge)
        {
            double pw = page.Width.Point - 2 * marge, ph = page.Height.Point - 2 * marge;
            double ratio = Math.Min(pw / img.PixelWidth, ph / img.PixelHeight);
            double w = img.PixelWidth * ratio, h = img.PixelHeight * ratio;
            using (var g = XGraphics.FromPdfPage(page))
                g.DrawImage(img, marge + (pw - w) / 2, marge + (ph - h) / 2, w, h);
        }

        // ---------------------------------------------------------------- pages vers images (moteur PDF de Windows)

        public class PageRendue
        {
            public int Numero;
            public string Fichier;
            public double LargeurPt;
            public double HauteurPt;
        }

        /// <summary>Transforme chaque page en image (PNG ou JPEG). Le rendu est fait par Windows lui-même.</summary>
        public static List<PageRendue> Rendre(string pdf, string dossier, string ext, int dpi, int qualiteJpeg,
            string motDePasse = null, Action<int, int> progression = null)
        {
            if (!RenduDisponible) throw new ErreurRsolve("Le rendu des PDF demande Windows 10 ou 11.");
            // Sur un fil à lui, qui se termine proprement : les objets Windows créés sur les fils partagés
            // de .NET faisaient planter l'appli à sa fermeture
            List<PageRendue> res = null;
            Sta.Executer(() => res = RendreSurCeFil(pdf, dossier, ext, dpi, qualiteJpeg, motDePasse, progression), "Rendu du PDF");
            return res;
        }

        static List<PageRendue> RendreSurCeFil(string pdf, string dossier, string ext, int dpi, int qualiteJpeg,
            string motDePasse, Action<int, int> progression)
        {
            var pages = new List<PageRendue>();
            using (var fs = new FileStream(pdf, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                WinPdf.PdfDocument doc;
                try
                {
                    var flux = fs.AsRandomAccessStream();
                    doc = (string.IsNullOrEmpty(motDePasse)
                        ? WinPdf.PdfDocument.LoadFromStreamAsync(flux)
                        : WinPdf.PdfDocument.LoadFromStreamAsync(flux, motDePasse)).AsTask().GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    throw new ErreurRsolve("PDF illisible, abîmé ou protégé par un mot de passe.", ex);
                }
                try
                {
                for (uint i = 0; i < doc.PageCount; i++)
                {
                    var page = doc.GetPage(i);
                    var mem = new WinFlux.InMemoryRandomAccessStream();
                    try
                    {
                        var largeurPx = (uint)Math.Max(1, Math.Round(page.Size.Width * dpi / 96.0));
                        var options = new WinPdf.PdfPageRenderOptions { DestinationWidth = largeurPx };
                        page.RenderToStreamAsync(mem, options).AsTask().GetAwaiter().GetResult();
                        var fichier = Path.Combine(dossier, "page-" + (i + 1).ToString("000") + "." + ext);
                        using (var s = mem.AsStream())
                        {
                            s.Position = 0;
                            using (var img = new MagickImage(s))
                            {
                                Images.RetirerTransparence(img);
                                if (ext == "jpg")
                                {
                                    img.Quality = (uint)qualiteJpeg;
                                    img.Write(fichier, MagickFormat.Jpeg);
                                }
                                else img.Write(fichier, MagickFormat.Png24);
                            }
                        }
                        pages.Add(new PageRendue
                        {
                            Numero = (int)i + 1,
                            Fichier = fichier,
                            LargeurPt = page.Size.Width * 72.0 / 96.0,
                            HauteurPt = page.Size.Height * 72.0 / 96.0,
                        });
                        progression?.Invoke((int)i + 1, (int)doc.PageCount);
                    }
                    finally
                    {
                        Liberer(mem);
                        Liberer(page);
                    }
                }
                }
                finally { Liberer(doc); }
            }
            if (pages.Count == 0) throw new ErreurRsolve("Ce PDF ne contient aucune page.");
            return pages;
        }

        /// <summary>
        /// Libère tout de suite un objet Windows (WinRT). Laissés au ramasse-miettes, ils étaient détruits
        /// à la fermeture de l'appli, trop tard, et la faisaient planter.
        /// </summary>
        public static void Liberer(object o)
        {
            try { (o as IDisposable)?.Dispose(); } catch { }
            try { if (o != null && System.Runtime.InteropServices.Marshal.IsComObject(o)) System.Runtime.InteropServices.Marshal.FinalReleaseComObject(o); } catch { }
        }

        /// <summary>Recrée un PDF à partir d'images de pages, à la taille d'origine des pages.</summary>
        public static string PagesVersPdf(List<PageRendue> pages, string sortie)
        {
            var ouvertes = new List<XImage>();
            using (var doc = new PdfDocument())
            {
                foreach (var p in pages)
                {
                    var page = doc.AddPage();
                    page.Width = XUnit.FromPoint(p.LargeurPt);
                    page.Height = XUnit.FromPoint(p.HauteurPt);
                    var img = XImage.FromFile(p.Fichier);
                    ouvertes.Add(img);
                    using (var g = XGraphics.FromPdfPage(page))
                        g.DrawImage(img, 0, 0, p.LargeurPt, p.HauteurPt);
                }
                doc.Info.Creator = "";
                doc.Save(sortie);
            }
            foreach (var i in ouvertes) i.Dispose();
            return sortie;
        }

        // ---------------------------------------------------------------- outils PDF

        public static string Fusionner(IList<string> pdfs, string sortie)
        {
            using (var res = new PdfDocument())
            {
                foreach (var chemin in pdfs)
                    using (var src = Ouvrir(chemin, PdfDocumentOpenMode.Import))
                        for (int i = 0; i < src.PageCount; i++) res.AddPage(src.Pages[i]);
                res.Save(sortie);
            }
            return sortie;
        }

        /// <summary>Lit « 1-3, 5, 8-10 » (pages comptées à partir de 1).</summary>
        public static List<int> LirePages(string texte, int total)
        {
            var res = new List<int>();
            foreach (var morceau in (texte ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var m = Regex.Match(morceau.Trim(), @"^(\d+)(?:-(\d*))?$");
                if (!m.Success) throw new ErreurRsolve("Pages mal écrites : « " + morceau + " ». Exemple : 1-3, 5, 8-");
                var debut = int.Parse(m.Groups[1].Value);
                var fin = !m.Groups[2].Success ? debut : (m.Groups[2].Value.Length == 0 ? total : int.Parse(m.Groups[2].Value));
                if (debut < 1 || fin > total || debut > fin)
                    throw new ErreurRsolve("Pages hors du document (" + total + " pages) : « " + morceau + " ».");
                for (int p = debut; p <= fin; p++) res.Add(p);
            }
            if (res.Count == 0) throw new ErreurRsolve("Indique les pages à garder, par exemple : 1-3, 5");
            return res;
        }

        public static string Extraire(string pdf, string pages, string sortie)
        {
            using (var src = Ouvrir(pdf, PdfDocumentOpenMode.Import))
            using (var res = new PdfDocument())
            {
                foreach (var p in LirePages(pages, src.PageCount)) res.AddPage(src.Pages[p - 1]);
                res.Save(sortie);
            }
            return sortie;
        }

        /// <summary>Une page par fichier, dans un dossier.</summary>
        public static string Decouper(string pdf, string dossierSortie)
        {
            Directory.CreateDirectory(dossierSortie);
            using (var src = Ouvrir(pdf, PdfDocumentOpenMode.Import))
            {
                var nom = Path.GetFileNameWithoutExtension(pdf);
                for (int i = 0; i < src.PageCount; i++)
                    using (var res = new PdfDocument())
                    {
                        res.AddPage(src.Pages[i]);
                        res.Save(Path.Combine(dossierSortie, AppPaths.NomSur(nom) + " - page " + (i + 1).ToString("000") + ".pdf"));
                    }
            }
            return dossierSortie;
        }

        public static string Pivoter(string pdf, int degres, string pages, string sortie)
        {
            File.Copy(pdf, sortie, true);
            using (var doc = Ouvrir(sortie, PdfDocumentOpenMode.Modify))
            {
                var liste = string.IsNullOrWhiteSpace(pages) ? Enumerable.Range(1, doc.PageCount).ToList() : LirePages(pages, doc.PageCount);
                foreach (var p in liste)
                {
                    var page = doc.Pages[p - 1];
                    page.Rotate = ((page.Rotate + degres) % 360 + 360) % 360;
                }
                doc.Save(sortie);
            }
            return sortie;
        }

        public static string AjouterMotDePasse(string pdf, string motDePasse, string sortie)
        {
            if (string.IsNullOrEmpty(motDePasse) || motDePasse.Length < 4)
                throw new ErreurRsolve("Choisis un mot de passe d'au moins 4 caractères.");
            File.Copy(pdf, sortie, true);
            using (var doc = Ouvrir(sortie, PdfDocumentOpenMode.Modify))
            {
                doc.SecuritySettings.UserPassword = motDePasse;
                doc.SecuritySettings.OwnerPassword = motDePasse;
                doc.SecurityHandler.SetEncryptionToV5(); // AES 256 bits
                doc.Save(sortie);
            }
            return sortie;
        }

        public static string RetirerMotDePasse(string pdf, string motDePasse, string sortie)
        {
            using (var src = Ouvrir(pdf, PdfDocumentOpenMode.Import, motDePasse))
            using (var res = new PdfDocument())
            {
                for (int i = 0; i < src.PageCount; i++) res.AddPage(src.Pages[i]);
                res.Save(sortie);
            }
            return sortie;
        }

        /// <summary>Retire auteur, logiciel, dates et métadonnées XMP. Le fichier est réécrit en entier : rien de l'ancien ne reste.</summary>
        public static string Nettoyer(string pdf, string sortie)
        {
            File.Copy(pdf, sortie, true);
            using (var doc = Ouvrir(sortie, PdfDocumentOpenMode.Modify))
            {
                doc.Info.Elements.Clear();
                doc.Internals.Catalog.Elements.Remove("/Metadata");
                doc.Save(sortie);
            }
            return sortie;
        }

        /// <summary>
        /// Compression sur le PC sans Ghostscript : les pages deviennent des images de plus en plus légères.
        /// Le texte n'est plus sélectionnable : Rsolve Lab fait mieux quand il est joignable.
        /// </summary>
        public static ResultatLocal CompresserEnImages(string pdf, long cible, string tmp)
        {
            var essais = new List<string>();
            var reglages = new[] { Tuple.Create(110, 60), Tuple.Create(90, 50), Tuple.Create(72, 40), Tuple.Create(60, 35), Tuple.Create(50, 30) };
            int n = 0;
            foreach (var r in reglages)
            {
                var dossier = Path.Combine(tmp, "rendu-" + n);
                Directory.CreateDirectory(dossier);
                var pages = Rendre(pdf, dossier, "jpg", r.Item1, r.Item2);
                var sortie = PagesVersPdf(pages, Path.Combine(tmp, "essai-" + (n++) + ".pdf"));
                essais.Add(sortie);
                if (new FileInfo(sortie).Length <= cible) break;
            }
            var res = ResultatLocal.Meilleur(essais, cible);
            res.Note = (res.ObjectifAtteint ? "" : res.Note + ". ") +
                       "Pages transformées en images sur le PC : le texte n'est plus sélectionnable (Rsolve Lab fait mieux)";
            return res;
        }
    }
}
