using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using RsolveConvertir.Infra;

namespace RsolveConvertir
{
    public static class Program
    {
        public static bool DemarrageDiscret;
        public static string DossierCapture;
        public static bool AvecFichiers;
        static Mutex _instance;

        [STAThread]
        public static int Main(string[] args)
        {
            // Avant tout le reste : les bibliothèques sont rangées dans l'exe
            Embarque.Activer();

            // Vérification de l'exe seul, sans fenêtre (utilisée par la compilation automatique)
            if (args.Contains("--auto-test")) return AutoTest.Lancer();

            // Fichiers passés par le clic droit de l'Explorateur : déposés pour la fenêtre (celle-ci ou celle déjà ouverte)
            AvecFichiers = !args.Contains("--capture") && args.Any(a => !a.StartsWith("--"));
            if (!args.Contains("--capture"))
                Fenetres.EnvoyerFichiers(args.Where(a => !a.StartsWith("--") && (System.IO.File.Exists(a) || System.IO.Directory.Exists(a))));

            _instance = new Mutex(true, @"Local\Rsolve.Convertir", out var premiere);
            if (!premiere && args.Contains("--apres-maj"))
            {
                // Après une mise à jour, l'ancienne version finit de se fermer
                try { premiere = _instance.WaitOne(15000); }
                catch (AbandonedMutexException) { premiere = true; }
            }
            if (!premiere)
            {
                Fenetres.ActiverInstanceExistante();
                return 0;
            }

            DemarrageDiscret = args.Any(a => string.Equals(a, "--discret", StringComparison.OrdinalIgnoreCase));
            var iCapture = Array.IndexOf(args, "--capture");
            if (iCapture >= 0 && iCapture + 1 < args.Length) DossierCapture = args[iCapture + 1];
            Preparer();

            var app = new App();
            app.InitializeComponent();
            return app.Run();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Preparer()
        {
            AppPaths.NettoyerTemporaires();
            Moteur.Initialiser();
        }
    }

    /// <summary>
    /// Contrôle de l'exe livré : bibliothèques embarquées, moteur d'images natif, PDF, ZIP.
    /// Code de retour 0 si tout marche.
    /// </summary>
    static class AutoTest
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int Lancer()
        {
            var tmp = AppPaths.NouveauDossierTemp();
            var journal = System.IO.Path.Combine(tmp, "..", "auto-test.log");
            try
            {
                Moteur.Initialiser();
                var jpg = System.IO.Path.Combine(tmp, "test.jpg");
                using (var img = new ImageMagick.MagickImage("plasma:", 320, 240)) img.Write(jpg);
                var d = new Core.Demande();
                var png = Local.Images.Convertir(jpg, "png", d, tmp);
                var webp = Local.Images.Convertir(jpg, "webp", d, tmp);
                var pdf = Local.Pdf.ImagesVersPdf(new[] { jpg, png }, tmp, d);
                if (Local.Pdf.NombrePages(pdf) != 2) throw new Exception("PDF : nombre de pages inattendu");
                var zip = Local.Archives.CreerZip(new[] { png, webp }, System.IO.Path.Combine(tmp, "t.zip"), "mdp-test", CancellationToken.None);
                Local.Archives.Extraire(zip, System.IO.Path.Combine(tmp, "x"), CancellationToken.None, "mdp-test");
                var caps = new Core.CapacitesLocales();
                Local.Images.DetecterFormats(caps);
                if (!caps.LitImage("heic")) throw new Exception("HEIC non lisible");
                System.IO.File.WriteAllText(journal, "ok " + caps.ImagesLues.Count + " formats");
                return 0;
            }
            catch (Exception ex)
            {
                try { System.IO.File.WriteAllText(journal, ex.ToString()); } catch { }
                return 1;
            }
            finally
            {
                AppPaths.Supprimer(tmp);
            }
        }
    }

    /// <summary>Séparé de Program pour que le moteur d'images ne soit chargé qu'après Embarque.Activer().</summary>
    static class Moteur
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Initialiser()
        {
            try
            {
                var dossier = Embarque.PreparerNatifs();
                ImageMagick.MagickNET.SetNativeLibraryDirectory(dossier);
                ImageMagick.MagickNET.SetTempDirectory(AppPaths.Temporaires);
            }
            catch (Exception ex)
            {
                Journal.Erreur("Préparation du moteur d'images", ex);
            }
        }
    }
}
