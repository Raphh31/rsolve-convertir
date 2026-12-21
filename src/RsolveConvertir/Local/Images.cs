using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;
using ImageMagick;
using RsolveConvertir.Core;

namespace RsolveConvertir.Local
{
    /// <summary>Images : moteur Magick.NET embarqué (HEIC, WebP, AVIF, RAW, PSD, SVG…).</summary>
    public static class Images
    {
        public static void DetecterFormats(CapacitesLocales cap)
        {
            try
            {
                foreach (var f in MagickNET.SupportedFormats)
                {
                    var nom = f.Format.ToString().ToLowerInvariant();
                    if (f.SupportsReading) cap.ImagesLues.Add(nom);
                    if (f.SupportsWriting) cap.ImagesEcrites.Add(nom);
                }
            }
            catch (Exception ex)
            {
                Infra.Journal.Erreur("Formats d'images", ex);
            }
        }

        static MagickFormat FormatDe(string ext)
        {
            switch (Formats.Normaliser(ext))
            {
                case "jpg": return MagickFormat.Jpeg;
                case "png": return MagickFormat.Png;
                case "webp": return MagickFormat.WebP;
                case "avif": return MagickFormat.Avif;
                case "gif": return MagickFormat.Gif;
                case "tiff": return MagickFormat.Tiff;
                case "bmp": return MagickFormat.Bmp;
                case "ico": return MagickFormat.Ico;
                case "heic": return MagickFormat.Heic;
                default: return MagickFormat.Unknown;
            }
        }

        static bool MultiImages(string ext) => ext == "gif" || ext == "webp" || ext == "tiff";

        /// <summary>Lit la première image d'un fichier, format forcé d'après l'extension pour les formats courants.</summary>
        public static MagickImage Lire(string chemin)
        {
            var reglages = new MagickReadSettings { FrameIndex = 0, FrameCount = 1 };
            var f = FormatDe(Formats.Ext(chemin));
            if (f != MagickFormat.Unknown) reglages.Format = f;
            if (Formats.Ext(chemin) == "svg") reglages.Density = new Density(150);
            return new MagickImage(chemin, reglages);
        }

        public static string Convertir(string src, string vers, Demande d, string tmp)
        {
            var ext = Formats.Ext(src);
            vers = Formats.Normaliser(vers);
            if (vers == "pdf") return Pdf.ImagesVersPdf(new[] { src }, tmp, d);

            var sortie = Path.Combine(tmp, "resultat." + vers);
            var format = FormatDe(vers);

            // GIF/WebP/TIFF animés ou multipages vers un format qui les garde : toutes les images
            if (MultiImages(ext) && MultiImages(vers))
            {
                using (var col = new MagickImageCollection(src))
                {
                    if (col.Count > 1)
                    {
                        col.Coalesce();
                        foreach (var img in col)
                        {
                            if (d.Nettoyer) img.Strip();
                            if (d.LargeurMax > 0) img.Resize(Geometrie(d.LargeurMax.Value));
                            if (d.Qualite > 0) img.Quality = (uint)d.Qualite.Value;
                        }
                        col.Write(sortie, format);
                        return sortie;
                    }
                }
            }

            using (var img = Lire(src))
            {
                Preparer(img, d);
                if (vers == "jpg" || vers == "bmp") RetirerTransparence(img);
                if (vers == "ico")
                {
                    if (img.Width > 256 || img.Height > 256) img.Resize(new MagickGeometry(256, 256));
                    img.Settings.SetDefine(MagickFormat.Ico, "auto-resize", "256,128,64,48,32,16");
                }
                if (vers == "jpg" || vers == "webp" || vers == "avif")
                    img.Quality = (uint)(d.Qualite ?? (vers == "avif" ? 60 : 85));
                img.Write(sortie, format);
            }
            return sortie;
        }

        static MagickGeometry Geometrie(int largeurMax) => new MagickGeometry((uint)largeurMax, (uint)largeurMax) { Greater = true };

        public static void Preparer(MagickImage img, Demande d)
        {
            img.AutoOrient();
            if (d.Nettoyer) img.Strip();
            if (d.LargeurMax > 0) img.Resize(Geometrie(d.LargeurMax.Value));
        }

        public static void RetirerTransparence(MagickImage img)
        {
            if (!img.HasAlpha) return;
            img.BackgroundColor = MagickColors.White;
            img.Alpha(AlphaAction.Remove);
            img.Alpha(AlphaAction.Off);
        }

        /// <summary>Compresse une image jusqu'à la taille voulue : qualité d'abord, puis dimensions.</summary>
        public static ResultatLocal Compresser(string src, long cible, string tmp)
        {
            var ext = Formats.Ext(src);
            using (var origine = Lire(src))
            {
                origine.AutoOrient();
                origine.Strip();
                var garderWebp = ext == "webp" || !origine.IsOpaque;
                var vers = garderWebp ? "webp" : "jpg";
                if (!garderWebp) RetirerTransparence(origine);
                var essais = new List<string>();
                var plan = new List<Tuple<double, int>>();
                foreach (var q in new[] { 85, 75, 65, 55, 45 }) plan.Add(Tuple.Create(1.0, q));
                foreach (var e in new[] { 0.8, 0.65, 0.5, 0.4, 0.3, 0.2 }) foreach (var q in new[] { 70, 50 }) plan.Add(Tuple.Create(e, q));
                int i = 0;
                foreach (var etape in plan)
                {
                    using (var img = (MagickImage)origine.Clone())
                    {
                        if (etape.Item1 < 1) img.Resize(new Percentage(etape.Item1 * 100));
                        img.Quality = (uint)etape.Item2;
                        var chemin = Path.Combine(tmp, "essai-" + (i++).ToString("00") + "." + vers);
                        if (vers == "jpg") img.Settings.SetDefine(MagickFormat.Jpeg, "sampling-factor", "4:2:0");
                        img.Write(chemin, vers == "jpg" ? MagickFormat.Jpeg : MagickFormat.WebP);
                        essais.Add(chemin);
                        if (new FileInfo(chemin).Length <= cible) break;
                    }
                }
                return ResultatLocal.Meilleur(essais, cible);
            }
        }

        /// <summary>Miniature pour l'affichage (gelée, utilisable depuis n'importe quel fil).</summary>
        public static BitmapSource Miniature(string chemin, int taille)
        {
            try
            {
                using (var img = Lire(chemin))
                {
                    img.AutoOrient();
                    img.Thumbnail(new MagickGeometry((uint)taille, (uint)taille));
                    using (var ms = new MemoryStream())
                    {
                        img.Write(ms, MagickFormat.Png);
                        ms.Position = 0;
                        var bmp = new BitmapImage();
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.StreamSource = ms;
                        bmp.EndInit();
                        bmp.Freeze();
                        return bmp;
                    }
                }
            }
            catch { return null; }
        }

        /// <summary>Image (n'importe quel format lu) vers PNG ou JPEG, pour les PDF et le filigrane.</summary>
        public static string VersJpegOuPng(string src, string tmp, Demande d, int qualite = 90)
        {
            using (var img = Lire(src))
            {
                Preparer(img, d);
                var jpeg = img.IsOpaque && Formats.Ext(src) != "png";
                RetirerTransparence(img);
                var sortie = Path.Combine(tmp, Guid.NewGuid().ToString("N") + (jpeg ? ".jpg" : ".png"));
                if (jpeg) img.Quality = (uint)qualite;
                // PNG en RGB 8 bits : le moteur PDF ne lit pas les PNG en niveaux de gris ou à palette
                img.Write(sortie, jpeg ? MagickFormat.Jpeg : MagickFormat.Png24);
                return sortie;
            }
        }
    }
}
