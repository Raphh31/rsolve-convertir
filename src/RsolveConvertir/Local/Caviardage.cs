using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using RsolveConvertir.Core;
using RsolveConvertir.Infra;

namespace RsolveConvertir.Local
{
    /// <summary>
    /// Caviardage : des rectangles noirs sur ce qu'il faut cacher (IBAN, numéro de sécu…).
    /// Les pages touchées deviennent des images : l'information est effacée, pas seulement recouverte.
    /// Les zones sont données en proportions de la page (0 à 1), page comptée à partir de 0.
    /// </summary>
    public static class Caviardage
    {
        public static bool Gere(string chemin)
        {
            var f = Formats.FamilleDe(chemin);
            return f == Famille.Image || f == Famille.Raw || f == Famille.Pdf;
        }

        /// <summary>Images de chaque page, pour l'écran où l'on dessine les zones.</summary>
        public static List<string> Apercu(string src, string dossier)
        {
            if (Formats.FamilleDe(src) == Famille.Pdf)
                return Pdf.Rendre(src, dossier, "png", 110, 90).Select(p => p.Fichier).ToList();
            return new List<string> { Images.VersJpegOuPng(src, dossier, new Demande { Nettoyer = true, LargeurMax = 2400 }, 92) };
        }

        public static ResultatLocal Appliquer(string src, Dictionary<int, List<Rect>> zones, string tmp)
        {
            if (zones == null || zones.Values.All(z => z.Count == 0)) throw new ErreurRsolve("Aucune zone à cacher.");
            if (Formats.FamilleDe(src) == Famille.Pdf) return AppliquerPdf(src, zones, tmp);
            if (!Caviardage.Gere(src)) throw new ErreurRsolve("Le caviardage se fait sur les images et les PDF.");
            var image = Images.VersJpegOuPng(src, tmp, new Demande { Nettoyer = true }, 95);
            var jpeg = Formats.Ext(image) == "jpg";
            var sortie = Path.Combine(tmp, "resultat." + (jpeg ? "jpg" : "png"));
            Noircir(image, sortie, zones.TryGetValue(0, out var z) ? z : new List<Rect>(), jpeg);
            return new ResultatLocal(sortie);
        }

        static ResultatLocal AppliquerPdf(string src, Dictionary<int, List<Rect>> zones, string tmp)
        {
            var dossier = Path.Combine(tmp, "pages");
            Directory.CreateDirectory(dossier);
            var pages = Pdf.Rendre(src, dossier, "png", 200, 92);
            var sortie = Path.Combine(tmp, "resultat.pdf");
            var ouvertes = new List<XImage>();
            using (var origine = PdfReader.Open(src, PdfDocumentOpenMode.Import))
            using (var res = new PdfDocument())
            {
                for (int i = 0; i < origine.PageCount; i++)
                {
                    if (!zones.TryGetValue(i, out var z) || z.Count == 0)
                    {
                        res.AddPage(origine.Pages[i]); // page sans zone : gardée telle quelle (texte sélectionnable)
                        continue;
                    }
                    var p = pages[i];
                    var noircie = Path.Combine(dossier, "noircie-" + i + ".jpg");
                    Noircir(p.Fichier, noircie, z, true);
                    var page = res.AddPage();
                    page.Width = XUnit.FromPoint(p.LargeurPt);
                    page.Height = XUnit.FromPoint(p.HauteurPt);
                    var img = XImage.FromFile(noircie);
                    ouvertes.Add(img);
                    using (var g = XGraphics.FromPdfPage(page))
                        g.DrawImage(img, 0, 0, p.LargeurPt, p.HauteurPt);
                }
                res.Info.Creator = "";
                res.Save(sortie);
            }
            foreach (var i in ouvertes) i.Dispose();
            var n = zones.Count(z => z.Value.Count > 0);
            return new ResultatLocal(sortie, n + (n > 1 ? " pages caviardées, transformées en images" : " page caviardée, transformée en image"));
        }

        /// <summary>Dessine des rectangles noirs pleins sur l'image et l'enregistre (aplatie).</summary>
        public static void Noircir(string entree, string sortie, List<Rect> zones, bool jpeg)
        {
            Sta.Executer(() =>
            {
                BitmapSource image;
                using (var fs = File.OpenRead(entree))
                    image = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                int w = image.PixelWidth, h = image.PixelHeight;
                var visuel = new DrawingVisual();
                using (var dc = visuel.RenderOpen())
                {
                    dc.DrawImage(image, new Rect(0, 0, w, h));
                    foreach (var z in zones)
                    {
                        // Un peu de marge autour de la zone : rien ne dépasse
                        var r = new Rect(z.X * w - 2, z.Y * h - 2, z.Width * w + 4, z.Height * h + 4);
                        dc.DrawRectangle(Brushes.Black, null, r);
                    }
                }
                var rendu = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                rendu.Render(visuel);
                BitmapEncoder enc = jpeg ? (BitmapEncoder)new JpegBitmapEncoder { QualityLevel = 92 } : new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rendu));
                using (var fs = File.Create(sortie)) enc.Save(fs);
            }, "Impossible de caviarder");
        }
    }
}
