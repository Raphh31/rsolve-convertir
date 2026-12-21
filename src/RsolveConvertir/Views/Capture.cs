using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageMagick;
using RsolveConvertir.Core;
using RsolveConvertir.Infra;

namespace RsolveConvertir.Views
{
    /// <summary>
    /// Captures d'écran de chaque page, prises par la compilation automatique (option --capture dossier).
    /// Sert à vérifier l'interface sans ouvrir l'appli à la main.
    /// </summary>
    public static class Capture
    {
        public static void Demarrer(Application app, string dossier)
        {
            Directory.CreateDirectory(dossier);
            var w = new MainWindow
            {
                Width = 1280,
                Height = 820,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 0,
                Top = 0,
                ShowInTaskbar = false,
            };
            app.MainWindow = w;
            w.Show();
            Suite(app, w, dossier);
        }

        static async void Suite(Application app, MainWindow w, string dossier)
        {
            try
            {
                await Task.Delay(1500);
                var exemples = Path.Combine(dossier, "exemples");
                Directory.CreateDirectory(exemples);
                var photo = Image(exemples, "IMG_2048.jpg", "plasma:", 1200, 900);
                var capture = Image(exemples, "Capture d'écran 2026-12-21.png", "gradient:#0F2A44-#14B8A6", 1400, 800);
                var scan = Image(exemples, "Scan carte vitale.jpg", "plasma:fractal", 1000, 700);
                var pdf = Local.Pdf.ImagesVersPdf(new[] { scan, capture }, exemples, new Demande());
                var contrat = Path.Combine(exemples, "Contrat de location.pdf");
                File.Move(pdf, contrat);
                var csv = Path.Combine(exemples, "Inventaire.csv");
                File.WriteAllText(csv, "objet;prix\nRTX;300\n");

                w.AjouterCapture(new[] { photo, capture, scan, contrat });
                await Task.Delay(2500);
                var f = w.FichiersCapture;
                f[0].Etat = EtatFichier.Termine;
                f[0].Message = "2,1 Mo → 640 Ko · Fait sur ce PC";
                f[0].Resultat = photo;
                f[1].Etat = EtatFichier.EnCours;
                f[1].Indetermine = false;
                f[1].Progression = 62;
                f[1].Message = "Conversion sur le PC";
                f[3].Etat = EtatFichier.Erreur;
                f[3].Message = "Ce PDF est protégé par un mot de passe. Retire-le d'abord (onglet PDF).";
                w.ListeFormats.SelectedIndex = 0;
                await Task.Delay(400);
                Prendre(w, dossier, "1-convertir.png");

                w.ActionCompresser.IsChecked = true;
                await Task.Delay(300);
                Prendre(w, dossier, "2-compresser.png");
                w.ActionFiligrane.IsChecked = true;
                await Task.Delay(300);
                Prendre(w, dossier, "3-filigrane.png");
                var options = Environment.GetEnvironmentVariable("RSOLVE_CAPTURE") ?? "";
                if (!options.Contains("sans-ocr"))
                {
                    w.ActionOcr.IsChecked = true;
                    await Task.Delay(300);
                    Prendre(w, dossier, "3b-ocr.png");
                }
                w.ActionCaviarder.IsChecked = true;
                await Task.Delay(300);
                Prendre(w, dossier, "3c-caviarder.png");

                if (!options.Contains("sans-fenetre")) {
                var apercu = Path.Combine(dossier, "apercu");
                Directory.CreateDirectory(apercu);
                // Comme dans l'appli : le moteur PDF de Windows est appelé hors du fil de l'interface
                var source = options.Contains("apercu-image") ? scan : contrat;
                var pages = await Task.Run(() => Local.Caviardage.Apercu(source, apercu));
                if (!options.Contains("sans-affichage")) {
                var cav = new FenetreCaviardage("Contrat de location.pdf", pages) { Width = 1000, Height = 720, Left = 0, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false };
                cav.Show();
                cav.AjouterZone(0, new Rect(0.12, 0.18, 0.5, 0.08));
                cav.AjouterZone(0, new Rect(0.2, 0.55, 0.35, 0.05));
                await Task.Delay(800);
                Prendre(cav, dossier, "3d-fenetre-caviardage.png");
                cav.Close();
                }
                }
                w.ActionConvertir.IsChecked = true;

                w.FichiersCapture.Clear();
                w.AjouterCapture(new string[0]);
                await Task.Delay(300);
                Prendre(w, dossier, "0-accueil.png");

                w.PdfsCapture.Add(new FichierVM(contrat));
                w.PdfsCapture.Add(new FichierVM(contrat));
                w.NavPdf.IsChecked = true;
                await Task.Delay(300);
                Prendre(w, dossier, "4-pdf.png");

                w.ArchivesCapture.Add(new FichierVM(exemples));
                w.ArchivesCapture.Add(new FichierVM(csv));
                w.NavArchives.IsChecked = true;
                await Task.Delay(300);
                Prendre(w, dossier, "5-archives.png");

                w.NavSurveille.IsChecked = true;
                await Task.Delay(300);
                Prendre(w, dossier, "6-dossier-surveille.png");

                Historique.Ajouter(photo, new Demande { Action = TypeAction.Convertir, Vers = "jpg" },
                    new Resultat { Chemin = photo, Avant = 2200000, Apres = 650000, Ou = "PC" });
                Historique.Ajouter(contrat, new Demande { Action = TypeAction.Compresser, TailleMaxMo = 5 },
                    new Resultat { Chemin = contrat, Avant = 12400000, Apres = 4100000, Ou = "Rsolve Lab", Destination = "Paperless" });
                w.NavHistorique.IsChecked = true;
                await Task.Delay(300);
                Prendre(w, dossier, "7-historique.png");

                w.NavReglages.IsChecked = true;
                await Task.Delay(300);
                Prendre(w, dossier, "8-reglages.png");

                File.WriteAllText(Path.Combine(dossier, "resultat.txt"), "ok");
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(Path.Combine(dossier, "resultat.txt"), ex.ToString()); } catch { }
                app.Shutdown(1);
            }
        }

        static string Image(string dossier, string nom, string motif, uint l, uint h)
        {
            var chemin = Path.Combine(dossier, nom);
            using (var img = new MagickImage(motif, l, h))
                img.Write(chemin, nom.EndsWith(".png") ? MagickFormat.Png : MagickFormat.Jpeg);
            return chemin;
        }

        static void Prendre(Window w, string dossier, string nom)
        {
            w.UpdateLayout();
            var contenu = (FrameworkElement)w.Content;
            var largeur = (int)Math.Ceiling(contenu.ActualWidth);
            var hauteur = (int)Math.Ceiling(contenu.ActualHeight);
            var rendu = new RenderTargetBitmap(largeur, hauteur, 96, 96, PixelFormats.Pbgra32);
            rendu.Render(contenu);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rendu));
            using (var fs = File.Create(Path.Combine(dossier, nom))) enc.Save(fs);
        }
    }
}
