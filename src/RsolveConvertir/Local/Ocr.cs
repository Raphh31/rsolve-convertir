using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ImageMagick;
using RsolveConvertir.Core;
using WinImg = Windows.Graphics.Imaging;
using WinOcr = Windows.Media.Ocr;

namespace RsolveConvertir.Local
{
    /// <summary>
    /// OCR sur le PC avec le moteur intégré à Windows (rien à installer, langues de Windows).
    /// Donne un fichier texte. Le PDF cherchable se fait sur Rsolve Lab (OCRmyPDF).
    /// </summary>
    public static class Ocr
    {
        static WinOcr.OcrEngine Moteur()
        {
            try { return WinOcr.OcrEngine.TryCreateFromUserProfileLanguages(); }
            catch { return null; }
        }

        static bool? _disponible;
        static string _langue = "";
        static readonly object Verrou = new object();

        /// <summary>
        /// Détection faite une fois, sur un fil à part : les objets Windows (WinRT) créés sur le fil de l'interface
        /// faisaient planter l'appli à la fermeture.
        /// </summary>
        static void Detecter()
        {
            lock (Verrou)
            {
                if (_disponible.HasValue) return;
                var fil = new System.Threading.Thread(() => // fil à lui, terminé proprement (voir Pdf.Rendre)
                {
                    try
                    {
                        var m = Moteur();
                        var langue = m?.RecognizerLanguage;
                        _langue = langue?.DisplayName ?? "";
                        _disponible = m != null && Pdf.RenduDisponible;
                        Pdf.Liberer(langue);
                        Pdf.Liberer(m);
                    }
                    catch { _disponible = false; }
                }) { IsBackground = true };
                fil.SetApartmentState(System.Threading.ApartmentState.STA);
                fil.Start();
                fil.Join(10000);
                if (!_disponible.HasValue) _disponible = false;
            }
        }

        public static bool Disponible { get { Detecter(); return _disponible == true; } }

        public static string Langue { get { Detecter(); return _langue; } }

        public static string Extraire(string src, string tmp, IProgress<double> progression)
        {
            var moteur = Moteur() ?? throw new ErreurRsolve(
                "Aucune langue de reconnaissance de texte dans Windows (Paramètres > Heure et langue > Langue > Français > Options).");
            var f = Formats.FamilleDe(src);
            List<string> pages;
            if (f == Famille.Pdf)
            {
                var dossier = Path.Combine(tmp, "pages");
                Directory.CreateDirectory(dossier);
                pages = Pdf.Rendre(src, dossier, "png", 200, 90, null, (n, total) => progression?.Report(n * 40.0 / total)).Select(p => p.Fichier).ToList();
            }
            else if (f == Famille.Image || f == Famille.Raw)
                pages = new List<string> { Images.VersJpegOuPng(src, tmp, new Demande { Nettoyer = true }, 95) };
            else throw new ErreurRsolve("L'OCR se fait sur les images et les PDF.");

            Pdf.Liberer(moteur);
            var sb = new StringBuilder();
            Sta.Executer(() =>
            {
                var m = Moteur();
                try
                {
                    for (int i = 0; i < pages.Count; i++)
                    {
                        if (pages.Count > 1) sb.AppendLine(i == 0 ? "--- Page 1 ---" : "\r\n--- Page " + (i + 1) + " ---");
                        sb.AppendLine(Reconnaitre(m, pages[i], tmp));
                        progression?.Report(40 + (i + 1) * 60.0 / pages.Count);
                    }
                }
                finally { Pdf.Liberer(m); }
            }, "Reconnaissance du texte");
            var texte = sb.ToString().Trim();
            if (texte.Replace("-", "").Replace("Page", "").Trim().Length == 0)
                throw new ErreurRsolve("Aucun texte reconnu dans ce fichier.");
            var sortie = Path.Combine(tmp, "resultat.txt");
            File.WriteAllText(sortie, texte + "\r\n", new UTF8Encoding(true));
            return sortie;
        }

        static string Reconnaitre(WinOcr.OcrEngine moteur, string image, string tmp)
        {
            // Le moteur de Windows refuse les images trop grandes : on les ramène sous sa limite
            var max = (int)Math.Min((long)WinOcr.OcrEngine.MaxImageDimension, 4000L);
            using (var img = new MagickImage(image))
            {
                if (img.Width > max || img.Height > max)
                {
                    img.Resize(new MagickGeometry((uint)max, (uint)max));
                    image = Path.Combine(tmp, Guid.NewGuid().ToString("N") + ".png");
                    img.Write(image, MagickFormat.Png);
                }
            }
            using (var fs = File.OpenRead(image))
            {
                var flux = fs.AsRandomAccessStream();
                var decodeur = WinImg.BitmapDecoder.CreateAsync(flux).AsTask().GetAwaiter().GetResult();
                var bmp = decodeur.GetSoftwareBitmapAsync(WinImg.BitmapPixelFormat.Bgra8, WinImg.BitmapAlphaMode.Premultiplied).AsTask().GetAwaiter().GetResult();
                WinOcr.OcrResult resultat = null;
                try
                {
                    resultat = moteur.RecognizeAsync(bmp).AsTask().GetAwaiter().GetResult();
                    return string.Join("\r\n", resultat.Lines.Select(l => l.Text));
                }
                finally
                {
                    Pdf.Liberer(resultat);
                    Pdf.Liberer(bmp);
                    Pdf.Liberer(decodeur);
                }
            }
        }
    }
}
