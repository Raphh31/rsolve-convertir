using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RsolveConvertir.Core;
using RsolveConvertir.Infra;

namespace RsolveConvertir.Local
{
    /// <summary>
    /// Filigrane sur les justificatifs (pièce d'identité, fiche de paie…) : un texte répété en diagonale
    /// sur toute la page. Le résultat est aplati (image), le filigrane ne peut pas être retiré.
    /// </summary>
    public static class Filigrane
    {
        public static string TexteParDefaut()
            => "Copie pour [destinataire], le " + DateTime.Today.ToString("dd/MM/yyyy");

        public static ResultatLocal Appliquer(string src, string texte, string tmp, Demande d, IProgress<double> progression)
        {
            if (string.IsNullOrWhiteSpace(texte) || texte.Contains("[destinataire]"))
                throw new ErreurRsolve("Écris le texte du filigrane (remplace [destinataire] par le nom de la personne ou de l'organisme).");
            var f = Formats.FamilleDe(src);
            if (f == Famille.Pdf)
            {
                var dossier = Path.Combine(tmp, "pages");
                Directory.CreateDirectory(dossier);
                var pages = Pdf.Rendre(src, dossier, "png", 150, 90, null, (n, total) => progression?.Report(n * 70.0 / total));
                foreach (var p in pages)
                {
                    var jpg = Path.ChangeExtension(p.Fichier, ".jpg");
                    Dessiner(p.Fichier, jpg, texte, true);
                    p.Fichier = jpg;
                }
                var sortie = Pdf.PagesVersPdf(pages, Path.Combine(tmp, "resultat.pdf"));
                return new ResultatLocal(sortie, "PDF aplati : le filigrane fait partie de l'image des pages");
            }
            if (f == Famille.Image || f == Famille.Raw)
            {
                var source = Images.VersJpegOuPng(src, tmp, new Demande { Nettoyer = true }, 95);
                var jpeg = Formats.Ext(source) == "jpg";
                var sortie = Path.Combine(tmp, "resultat." + (jpeg ? "jpg" : "png"));
                Dessiner(source, sortie, texte, jpeg);
                return new ResultatLocal(sortie);
            }
            throw new ErreurRsolve("Le filigrane se met sur les images et les PDF.");
        }

        /// <summary>Le dessin WPF doit se faire sur un fil STA.</summary>
        static void Dessiner(string entree, string sortie, string texte, bool jpeg)
        {
            Exception erreur = null;
            var fil = new Thread(() =>
            {
                try { DessinerSta(entree, sortie, texte, jpeg); }
                catch (Exception ex) { erreur = ex; }
            });
            fil.SetApartmentState(ApartmentState.STA);
            fil.IsBackground = true;
            fil.Start();
            fil.Join();
            if (erreur != null) throw new ErreurRsolve("Impossible de poser le filigrane : " + erreur.Message, erreur);
        }

        static void DessinerSta(string entree, string sortie, string texte, bool jpeg)
        {
            BitmapSource image;
            using (var fs = File.OpenRead(entree))
            {
                var dec = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                image = dec.Frames[0];
            }
            int w = image.PixelWidth, h = image.PixelHeight;
            var diagonale = Math.Sqrt(w * (double)w + h * (double)h);
            var taille = Math.Max(14, diagonale / 38);
            var police = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var ft = new FormattedText(texte, CultureInfo.GetCultureInfo("fr-FR"), FlowDirection.LeftToRight, police, taille, Brushes.Black, 1.0);
            var pasX = ft.Width + taille * 3;
            var pasY = ft.Height * 4.2;

            var visuel = new DrawingVisual();
            using (var dc = visuel.RenderOpen())
            {
                dc.DrawImage(image, new Rect(0, 0, w, h));
                dc.PushTransform(new RotateTransform(-30, w / 2.0, h / 2.0));
                var encre = new SolidColorBrush(Color.FromArgb(78, 15, 42, 68));     // Nuit Rsolve, transparent
                var contour = new Pen(new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)), Math.Max(1, taille / 18));
                encre.Freeze();
                contour.Freeze();
                int rang = 0;
                for (double y = -diagonale; y < h + diagonale; y += pasY, rang++)
                {
                    var decalage = (rang % 2) * pasX / 2;
                    for (double x = -diagonale + decalage; x < w + diagonale; x += pasX)
                    {
                        var geo = ft.BuildGeometry(new Point(x, y));
                        dc.DrawGeometry(encre, contour, geo);
                    }
                }
                dc.Pop();
            }
            var rendu = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rendu.Render(visuel);
            BitmapEncoder enc = jpeg ? (BitmapEncoder)new JpegBitmapEncoder { QualityLevel = 90 } : new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rendu));
            using (var fs = File.Create(sortie)) enc.Save(fs);
        }
    }
}
