using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using ImageMagick;
using RsolveConvertir.Core;
using RsolveConvertir.Infra;
using RsolveConvertir.Local;

namespace RsolveConvertir.Tests
{
    /// <summary>Vérifications des moteurs sur de vrais fichiers. Code de sortie = nombre d'échecs.</summary>
    public static class Tests
    {
        static int _ok, _ko, _sautes;
        static string _dossier;

        static void Verifier(string nom, bool condition, string detail = "")
        {
            if (condition) { _ok++; Console.WriteLine("  ok    " + nom); }
            else { _ko++; Console.WriteLine("  ÉCHEC " + nom + (detail.Length > 0 ? " : " + detail : "")); }
        }

        static void Bloc(string titre, Action action, bool facultatif = false)
        {
            Console.WriteLine("\n== " + titre);
            try { action(); }
            catch (Exception ex)
            {
                if (facultatif)
                {
                    _sautes++;
                    Console.WriteLine("  sauté (" + ex.GetType().Name + " : " + ex.Message + ")");
                }
                else
                {
                    _ko++;
                    Console.WriteLine("  ÉCHEC (exception) " + ex);
                }
            }
        }

        static string Chemin(string nom) => Path.Combine(_dossier, nom);

        [STAThread]
        public static int Main()
        {
            // Une seule version de chaque bibliothèque à côté de l'exe : on la donne quelle que soit la version demandée
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                var nom = new System.Reflection.AssemblyName(e.Name).Name;
                var f = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, nom + ".dll");
                return File.Exists(f) ? System.Reflection.Assembly.LoadFrom(f) : null;
            };
            return Lancer();
        }

        static int Lancer()
        {
            Console.OutputEncoding = Encoding.UTF8;
            _dossier = Path.Combine(Path.GetTempPath(), "rsolve-tests-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(_dossier);
            Console.WriteLine("Magick.NET " + MagickNET.Version);

            Bloc("Formats", TestFormats);
            Bloc("Garde-fou réseau privé", TestReseau);
            Bloc("Arguments de ligne de commande", TestProteger);
            Bloc("Données CSV / JSON / XLSX", TestDonnees);
            Bloc("Images", TestImages);
            Bloc("Métadonnées JPEG / PNG sans perte", TestMetadonnees);
            Bloc("PDF (PDFsharp)", TestPdf);
            Bloc("PDF en images (moteur de Windows)", TestRenduPdf, facultatif: true);
            Bloc("Filigrane", TestFiligrane);
            Bloc("Caviardage", TestCaviardage);
            Bloc("OCR (moteur de Windows)", TestOcr, facultatif: true);
            Bloc("Clic droit de l'Explorateur", TestMenu);
            Bloc("Archives", TestArchives);
            Bloc("Documents Word allégés", TestDocx);
            Bloc("Aiguillage de bout en bout (sur le PC)", TestAiguillage);
            Bloc("Divers", TestDivers);
            Bloc("ffmpeg : téléchargement vérifié et vidéo", TestMedia, facultatif: true);

            Console.WriteLine("\n" + _ok + " vérifications réussies, " + _ko + " échecs, " + _sautes + " bloc(s) sauté(s).");
            try { Directory.Delete(_dossier, true); } catch { }
            return _ko;
        }

        // ---------------------------------------------------------------- logique pure

        static void TestFormats()
        {
            Verifier("jpeg → jpg", Formats.Normaliser(".JPEG") == "jpg");
            Verifier("famille HEIC", Formats.FamilleDe("C:\\photos\\IMG_0001.HEIC") == Famille.Image);
            Verifier("famille RAW", Formats.FamilleDe("x.cr2") == Famille.Raw);
            Verifier("famille vidéo", Formats.FamilleDe("film.MOV") == Famille.Video);
            Verifier("exe interdit", Formats.EstInterdit("setup.exe"));
            var cap = new CapacitesLocales();
            foreach (var f in new[] { "jpeg", "png", "webp", "heic", "gif", "tiff", "bmp", "ico" }) { cap.ImagesLues.Add(f); cap.ImagesEcrites.Add(f); }
            cap.ImagesEcrites.Remove("heic");
            var s = Formats.SortiesLocales("heic", cap);
            Verifier("HEIC → JPG proposé", s.Contains("jpg") && s.Contains("pdf") && !s.Contains("heic"));
            Verifier("Word sans Office : rien en local", Formats.SortiesLocales("docx", cap).Count == 0);
            cap.Word = true;
            Verifier("Word avec Office : PDF en local", Formats.SortiesLocales("docx", cap).Contains("pdf"));
            Verifier("CSV → XLSX en local", Formats.SortiesLocales("csv", cap).Contains("xlsx"));
            Verifier("ODS sans Excel : rien en local", Formats.SortiesLocales("ods", cap).Count == 0);
            Verifier("vidéo → MP3", Formats.SortiesLocales("mov", cap).Contains("mp3"));
            Verifier("RAR → ZIP", Formats.SortiesLocales("rar", cap).SequenceEqual(new[] { "zip" }));
        }

        static void TestReseau()
        {
            Verifier("192.168.1.50 privée", ReseauPrive.EstPrivee(IPAddress.Parse("192.168.1.50")));
            Verifier("10.0.0.1 privée", ReseauPrive.EstPrivee(IPAddress.Parse("10.0.0.1")));
            Verifier("172.20.1.1 privée", ReseauPrive.EstPrivee(IPAddress.Parse("172.20.1.1")));
            Verifier("172.32.0.1 publique", !ReseauPrive.EstPrivee(IPAddress.Parse("172.32.0.1")));
            Verifier("Tailscale 100.101.1.2 privée", ReseauPrive.EstPrivee(IPAddress.Parse("100.101.1.2")));
            Verifier("100.128.0.1 publique", !ReseauPrive.EstPrivee(IPAddress.Parse("100.128.0.1")));
            Verifier("8.8.8.8 publique", !ReseauPrive.EstPrivee(IPAddress.Parse("8.8.8.8")));
            Verifier("Tailscale IPv6 privée", ReseauPrive.EstPrivee(IPAddress.Parse("fd7a:115c:a1e0::1")));
            Verifier("IPv6 publique", !ReseauPrive.EstPrivee(IPAddress.Parse("2001:4860:4860::8888")));
            Verifier("IPv4 dans IPv6", !ReseauPrive.EstPrivee(IPAddress.Parse("::ffff:8.8.8.8")));
            Verifier("adresse lab acceptée", ReseauPrive.Verifier("http://192.168.1.50:8790", out _, out var ip) == null && ip.ToString() == "192.168.1.50");
            Verifier("sans http:// acceptée", ReseauPrive.Verifier("192.168.1.50:8790", out var u, out _) == null && u.Port == 8790);
            Verifier("adresse Internet refusée", ReseauPrive.Verifier("http://8.8.8.8", out _, out _) != null);
            Verifier("ftp refusé", ReseauPrive.Verifier("ftp://192.168.1.5", out _, out _) != null);
            Verifier("identifiant dans l'adresse refusé", ReseauPrive.Verifier("http://a:b@192.168.1.5", out _, out _) != null);
            Verifier("partage privé accepté", ReseauPrive.VerifierChemin(@"\\192.168.1.50\partage") == null);
            Verifier("partage public refusé", ReseauPrive.VerifierChemin(@"\\8.8.8.8\partage") != null);
            Verifier("disque local accepté", ReseauPrive.VerifierChemin(@"D:\Convertis") == null);
        }

        static void TestProteger()
        {
            Verifier("simple", Proc.Proteger("abc") == "abc");
            Verifier("espace", Proc.Proteger("a b") == "\"a b\"");
            Verifier("guillemet", Proc.Proteger("a\"b") == "\"a\\\"b\"");
            Verifier("barre finale", Proc.Proteger(@"C:\mon dossier\") == "\"C:\\mon dossier\\\\\"");
            Verifier("vide", Proc.Proteger("") == "\"\"");
        }

        static void TestDonnees()
        {
            var t = Donnees.LireCsv("\uFEFFnom;ville;note\r\nRaphaël;Portet;12,5\r\n\"Dupont; Jean\";\"Tou\"\"louse\";=1+1\r\n");
            Verifier("CSV : en-têtes", t.Entetes.SequenceEqual(new[] { "nom", "ville", "note" }));
            Verifier("CSV : guillemets", t.Lignes[1][0] == "Dupont; Jean" && t.Lignes[1][1] == "Tou\"louse");
            Verifier("CSV : séparateur virgule deviné", Donnees.DevinerSeparateur("a,b,c\n1,2,3") == ',');
            Verifier("CSV : formule neutralisée", Donnees.ProtegerCsv("=1+1") == "'=1+1" && Donnees.ProtegerCsv("-12") == "-12");
            Verifier("nombre 12,5", Donnees.EstNombre("12,5"));
            Verifier("code postal gardé en texte", !Donnees.EstNombre("01234"));
            Verifier("colonnes A, Z, AA, ZZ, AAA", Donnees.NomColonne(0) == "A" && Donnees.NomColonne(25) == "Z" && Donnees.NomColonne(26) == "AA"
                                                    && Donnees.NomColonne(701) == "ZZ" && Donnees.NomColonne(702) == "AAA");
            var xlsx = Chemin("table.xlsx");
            Donnees.EcrireXlsx(t, xlsx);
            var relu = Donnees.LireXlsx(xlsx);
            Verifier("XLSX : aller-retour", relu.Entetes.SequenceEqual(t.Entetes) && relu.Lignes.Count == 2 && relu.Lignes[0][0] == "Raphaël"
                                           && relu.Lignes[0][2] == "12.5" && relu.Lignes[1][1] == "Tou\"louse");
            var json = Chemin("table.json");
            Donnees.EcrireJson(t, json);
            var j = Donnees.LireJson(File.ReadAllText(json));
            Verifier("JSON : aller-retour", j.Entetes.SequenceEqual(t.Entetes) && j.Lignes[1][0] == "Dupont; Jean");
            var j2 = Donnees.LireJson("{\"items\":[{\"a\":1,\"b\":true},{\"a\":2,\"c\":{\"x\":1}}]}");
            Verifier("JSON imbriqué", j2.Entetes.SequenceEqual(new[] { "a", "b", "c" }) && j2.Lignes[0][1] == "vrai" && j2.Lignes[1][2].Contains("\"x\""));
            var csv = Chemin("table.csv");
            Donnees.EcrireCsv(t, csv);
            var octets = File.ReadAllBytes(csv);
            Verifier("CSV : BOM UTF-8 pour Excel", octets[0] == 0xEF && octets[1] == 0xBB && octets[2] == 0xBF);
        }

        static string Photo(string nom, uint largeur = 1600, uint hauteur = 1200, bool exif = true)
        {
            var chemin = Chemin(nom);
            using (var img = new MagickImage("plasma:", largeur, hauteur))
            {
                if (exif)
                {
                    var p = new ExifProfile();
                    p.SetValue(ExifTag.Make, "Apple");
                    p.SetValue(ExifTag.Model, "iPhone 15 Pro");
                    p.SetValue(ExifTag.Orientation, (ushort)6);
                    p.SetValue(ExifTag.GPSLatitudeRef, "N");
                    img.SetProfile(p);
                    img.Orientation = Orientation.RightTop; // = EXIF 6, réécrit par le moteur à l'enregistrement
                }
                img.Quality = 92;
                img.Write(chemin);
            }
            return chemin;
        }

        static void TestImages()
        {
            Verifier("moteur : HEIC lisible", MagickNET.SupportedFormats.Any(f => f.Format == MagickFormat.Heic && f.SupportsReading));
            Verifier("moteur : WebP écrit", MagickNET.SupportedFormats.Any(f => f.Format == MagickFormat.WebP && f.SupportsWriting));
            Verifier("moteur : RAW (DNG) lisible", MagickNET.SupportedFormats.Any(f => f.Format == MagickFormat.Dng && f.SupportsReading));
            var cap = new CapacitesLocales();
            Images.DetecterFormats(cap);
            Console.WriteLine("  (" + cap.ImagesLues.Count + " formats lus, AVIF écrit : " + cap.EcritImage("avif") + ")");

            var jpg = Photo("photo.jpg");
            var tmp = Path.Combine(_dossier, "img");
            Directory.CreateDirectory(tmp);
            var d = new Demande { Nettoyer = true };
            var png = Images.Convertir(jpg, "png", d, tmp);
            using (var r = new MagickImage(png))
            {
                Verifier("JPG → PNG tourné (orientation 6)", r.Width == 1200 && r.Height == 1600, r.Width + "x" + r.Height);
                Verifier("JPG → PNG sans EXIF", r.GetExifProfile() == null);
            }
            var webp = Images.Convertir(jpg, "webp", new Demande { Nettoyer = true, LargeurMax = 400, Qualite = 70 }, tmp);
            using (var r = new MagickImage(webp)) Verifier("WebP réduit à 400 px", Math.Max(r.Width, r.Height) == 400);
            var ico = Images.Convertir(png, "ico", d, tmp);
            Verifier("ICO valide", File.ReadAllBytes(ico).Take(4).SequenceEqual(new byte[] { 0, 0, 1, 0 }));
            var pdf = Images.Convertir(jpg, "pdf", d, tmp);
            Verifier("image → PDF", Pdf.NombrePages(pdf) == 1);
            var gris = Chemin("scan-gris.png");
            using (var img = new MagickImage("gradient:white-black", 300, 400)) { img.ColorType = ColorType.Grayscale; img.Write(gris, MagickFormat.Png); }
            Verifier("PNG en niveaux de gris → PDF", Pdf.NombrePages(Images.Convertir(gris, "pdf", d, Path.Combine(_dossier, "img"))) == 1);
            if (cap.EcritImage("avif"))
            {
                var avif = Images.Convertir(jpg, "avif", d, tmp);
                using (var r = new MagickImage(avif)) Verifier("AVIF écrit puis relu", r.Width > 0);
            }
            var cible = 150 * 1024;
            var c = Images.Compresser(jpg, cible, tmp);
            Verifier("compression sous 150 Ko", c.ObjectifAtteint && new FileInfo(c.Fichier).Length <= cible, new FileInfo(c.Fichier).Length + " o");
            Verifier("miniature", Images.Miniature(jpg, 88) != null);
        }

        static void TestMetadonnees()
        {
            var jpg = Photo("exif.jpg", 800, 600);
            var avant = File.ReadAllBytes(jpg);
            Verifier("la photo de test contient bien « Apple »", Encoding.ASCII.GetString(avant).Contains("Apple"));
            var apres = Metadonnees.NettoyerJpeg(avant);
            var texte = Encoding.ASCII.GetString(apres);
            Verifier("JPEG : marque et modèle retirés", !texte.Contains("Apple") && !texte.Contains("iPhone"));
            Verifier("JPEG : orientation gardée", Metadonnees.LireOrientation(apres) == 6);
            Verifier("JPEG : aucune recompression", Fin(avant, 0xDA).SequenceEqual(Fin(apres, 0xDA)));
            using (var r = new MagickImage(apres)) Verifier("JPEG : toujours lisible", r.Width == 800 && r.Height == 600);
            var sansOrientation = Photo("simple.jpg", 300, 200, exif: false);
            var propre = Metadonnees.NettoyerJpeg(File.ReadAllBytes(sansOrientation));
            Verifier("JPEG sans EXIF : orientation 1", Metadonnees.LireOrientation(propre) == 1);

            var png = Chemin("texte.png");
            using (var img = new MagickImage("plasma:", 200, 200))
            {
                img.Comment = "Auteur secret";
                img.SetAttribute("png:exclude-chunk", "none");
                img.Write(png);
            }
            var pAvant = File.ReadAllBytes(png);
            var pApres = Metadonnees.NettoyerPng(pAvant);
            Verifier("PNG : commentaire retiré", !Encoding.ASCII.GetString(pApres).Contains("Auteur secret"));
            using (var r = new MagickImage(pApres)) Verifier("PNG : toujours lisible", r.Width == 200);
        }

        /// <summary>Octets à partir du marqueur JPEG donné (ici le début des données de l'image).</summary>
        static byte[] Fin(byte[] d, byte marqueur)
        {
            for (int i = 2; i + 1 < d.Length; i++)
                if (d[i] == 0xFF && d[i + 1] == marqueur) return d.Skip(i).ToArray();
            return new byte[0];
        }

        static void TestPdf()
        {
            var tmp = Path.Combine(_dossier, "pdf");
            Directory.CreateDirectory(tmp);
            var p1 = Pdf.ImagesVersPdf(new[] { Photo("a.jpg", 800, 1100, false), Photo("b.jpg", 1100, 800, false) }, tmp, new Demande());
            var doc1 = Path.Combine(tmp, "doc1.pdf");
            File.Move(p1, doc1);
            Verifier("2 images → 2 pages", Pdf.NombrePages(doc1) == 2);
            var doc2 = Pdf.Fusionner(new[] { doc1, doc1 }, Path.Combine(tmp, "fusion.pdf"));
            Verifier("fusion → 4 pages", Pdf.NombrePages(doc2) == 4);
            var ext = Pdf.Extraire(doc2, "1, 3-", Path.Combine(tmp, "extrait.pdf"));
            Verifier("pages 1, 3- → 3 pages", Pdf.NombrePages(ext) == 3);
            Verifier("pages lues", Pdf.LirePages("1-3, 5, 8-", 10).SequenceEqual(new[] { 1, 2, 3, 5, 8, 9, 10 }));
            var erreur = false;
            try { Pdf.LirePages("12", 10); } catch (ErreurRsolve) { erreur = true; }
            Verifier("page hors document refusée", erreur);
            var piv = Pdf.Pivoter(doc1, 90, null, Path.Combine(tmp, "pivote.pdf"));
            using (var d = PdfSharp.Pdf.IO.PdfReader.Open(piv, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import))
                Verifier("rotation 90°", d.Pages[0].Rotate == 90);
            var prot = Pdf.AjouterMotDePasse(doc1, "secret123", Path.Combine(tmp, "protege.pdf"));
            var refuse = false;
            try { Pdf.NombrePages(prot); } catch (ErreurRsolve) { refuse = true; }
            Verifier("PDF protégé : illisible sans mot de passe", refuse);
            var mauvais = false;
            try { Pdf.RetirerMotDePasse(prot, "faux", Path.Combine(tmp, "x.pdf")); } catch (ErreurRsolve) { mauvais = true; }
            Verifier("mauvais mot de passe refusé", mauvais);
            var libre = Pdf.RetirerMotDePasse(prot, "secret123", Path.Combine(tmp, "libre.pdf"));
            Verifier("mot de passe retiré", Pdf.NombrePages(libre) == 2);
            var signe = Path.Combine(tmp, "auteur.pdf");
            File.Copy(doc1, signe);
            using (var d = PdfSharp.Pdf.IO.PdfReader.Open(signe, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Modify))
            {
                d.Info.Author = "Jean Secret";
                d.Save(signe);
            }
            Verifier("le PDF de test a un auteur", Encoding.ASCII.GetString(File.ReadAllBytes(signe)).Contains("Jean Secret"));
            var net = Pdf.Nettoyer(signe, Path.Combine(tmp, "net.pdf"));
            Verifier("PDF : auteur retiré", !Encoding.ASCII.GetString(File.ReadAllBytes(net)).Contains("Jean Secret"));
            var dec = Pdf.Decouper(doc2, Path.Combine(tmp, "pages"));
            Verifier("découpage : 4 fichiers", Directory.GetFiles(dec, "*.pdf").Length == 4);
        }

        static void TestRenduPdf()
        {
            var tmp = Path.Combine(_dossier, "rendu");
            Directory.CreateDirectory(tmp);
            var pdf = Pdf.ImagesVersPdf(new[] { Photo("r1.jpg", 1200, 1600, false), Photo("r2.jpg", 1200, 1600, false) }, tmp, new Demande());
            var pages = Pdf.Rendre(pdf, tmp, "png", 72, 80);
            Verifier("2 pages rendues", pages.Count == 2 && pages.All(p => File.Exists(p.Fichier)));
            Verifier("taille de page A4 retrouvée", Math.Abs(pages[0].LargeurPt - 595) < 2 && Math.Abs(pages[0].HauteurPt - 842) < 2,
                pages[0].LargeurPt + " x " + pages[0].HauteurPt);
            var gros = Pdf.ImagesVersPdf(Enumerable.Range(0, 3).Select(i => Photo("g" + i + ".jpg", 2400, 3200, false)), tmp, new Demande());
            var cible = new FileInfo(gros).Length / 4;
            var c = Pdf.CompresserEnImages(gros, cible, tmp);
            Verifier("PDF compressé en images sous la cible", c.ObjectifAtteint, new FileInfo(c.Fichier).Length + " / " + cible);
        }

        static void TestFiligrane()
        {
            var tmp = Path.Combine(_dossier, "filigrane");
            Directory.CreateDirectory(tmp);
            var src = Photo("identite.jpg", 1000, 700, false);
            var r = Filigrane.Appliquer(src, "Copie pour l'agence, le 21/12/2026", tmp, new Demande(), null);
            using (var a = new MagickImage(src))
            using (var b = new MagickImage(r.Fichier))
            {
                Verifier("filigrane : même taille", a.Width == b.Width && a.Height == b.Height);
                Verifier("filigrane : image modifiée", a.Compare(b, ErrorMetric.RootMeanSquared) > 0.01);
            }
            var refuse = false;
            try { Filigrane.Appliquer(src, Filigrane.TexteParDefaut(), tmp, new Demande(), null); } catch (ErreurRsolve) { refuse = true; }
            Verifier("texte par défaut non rempli refusé", refuse);
        }

        static void TestCaviardage()
        {
            var tmp = Path.Combine(_dossier, "caviardage");
            Directory.CreateDirectory(tmp);
            var src = Chemin("iban.png");
            using (var img = new MagickImage(new MagickColor("#FFFFFF"), 400, 300)) img.Write(src, MagickFormat.Png);
            var zones = new Dictionary<int, List<System.Windows.Rect>> { [0] = new List<System.Windows.Rect> { new System.Windows.Rect(0.25, 0.25, 0.5, 0.5) } };
            var r = Caviardage.Appliquer(src, zones, tmp);
            using (var img = new MagickImage(r.Fichier))
            {
                var px = img.GetPixels();
                Verifier("zone noircie", px.GetPixel(200, 150).ToColor().R < 10);
                Verifier("reste intact", px.GetPixel(10, 10).ToColor().R > 245);
            }
            var vide = false;
            try { Caviardage.Appliquer(src, new Dictionary<int, List<System.Windows.Rect>>(), tmp); } catch (ErreurRsolve) { vide = true; }
            Verifier("aucune zone : refusé", vide);
            if (!Pdf.RenduDisponible) return;
            var pdf = Pdf.ImagesVersPdf(new[] { src, src }, tmp, new Demande());
            var p = Path.Combine(tmp, "deux-pages.pdf");
            File.Move(pdf, p);
            var tmp2 = Path.Combine(tmp, "pdf");
            Directory.CreateDirectory(tmp2);
            var rp = Caviardage.Appliquer(p, zones, tmp2);
            Verifier("PDF caviardé : 2 pages", Pdf.NombrePages(rp.Fichier) == 2);
            var pages = Pdf.Rendre(rp.Fichier, tmp2, "png", 72, 90);
            using (var img = new MagickImage(pages[0].Fichier))
                Verifier("PDF : zone noire sur la page 1", img.GetPixels().GetPixel((int)img.Width / 2, (int)img.Height / 2).ToColor().R < 20);
        }

        static void TestOcr()
        {
            var tmp = Path.Combine(_dossier, "ocr");
            Directory.CreateDirectory(tmp);
            var src = Chemin("texte.png");
            Sta.Executer(() =>
            {
                var v = new System.Windows.Media.DrawingVisual();
                using (var dc = v.RenderOpen())
                {
                    dc.DrawRectangle(System.Windows.Media.Brushes.White, null, new System.Windows.Rect(0, 0, 1600, 400));
                    var ft = new System.Windows.Media.FormattedText("Bonjour Rsolve Convertir", System.Globalization.CultureInfo.InvariantCulture,
                        System.Windows.FlowDirection.LeftToRight, new System.Windows.Media.Typeface("Arial"), 90, System.Windows.Media.Brushes.Black, 1.0);
                    dc.DrawText(ft, new System.Windows.Point(60, 140));
                }
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(1600, 400, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                rtb.Render(v);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                using (var fs = File.Create(src)) enc.Save(fs);
            }, "image de test");
            Console.WriteLine("  (langue OCR : " + Ocr.Langue + ")");
            var txt = Ocr.Extraire(src, tmp, null);
            var texte = File.ReadAllText(txt);
            Verifier("texte reconnu", texte.IndexOf("Rsolve", StringComparison.OrdinalIgnoreCase) >= 0, texte);
        }

        static void TestMenu()
        {
            MenuContextuel.Activer(true);
            Verifier("clic droit ajouté", MenuContextuel.Actif);
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\*\shell\RsolveConvertir\command"))
                Verifier("commande vers l'exe", (k?.GetValue("") as string ?? "").Contains("\"%1\""));
            MenuContextuel.Activer(false);
            Verifier("clic droit retiré", !MenuContextuel.Actif);
            Fenetres.EnvoyerFichiers(new[] { Chemin("table.csv"), Chemin("inexistant.txt") });
            var recus = Fenetres.RecupererFichiers();
            Verifier("fichiers passés à la fenêtre ouverte", recus.Count == 1 && recus[0].EndsWith("table.csv"));
            Verifier("file vidée", Fenetres.RecupererFichiers().Count == 0);
        }

        static void TestArchives()
        {
            var src = Path.Combine(_dossier, "a-zipper");
            Directory.CreateDirectory(Path.Combine(src, "sous"));
            File.WriteAllText(Path.Combine(src, "un.txt"), "bonjour");
            File.WriteAllText(Path.Combine(src, "sous", "deux.txt"), "le monde");
            var zip = Archives.CreerZip(new[] { src }, Chemin("test.zip"), null, CancellationToken.None);
            var dest = Archives.Extraire(zip, Chemin("extrait"), CancellationToken.None);
            Verifier("ZIP : aller-retour", File.ReadAllText(Path.Combine(dest, "a-zipper", "sous", "deux.txt")) == "le monde");
            var chiffre = Archives.CreerZip(new[] { Path.Combine(src, "un.txt") }, Chemin("chiffre.zip"), "motdepasse", CancellationToken.None);
            var dest2 = Archives.Extraire(chiffre, Chemin("extrait2"), CancellationToken.None, "motdepasse");
            Verifier("ZIP AES : aller-retour avec mot de passe", File.ReadAllText(Path.Combine(dest2, "un.txt")) == "bonjour");
            var sans = false;
            try { Archives.Extraire(chiffre, Chemin("extrait3"), CancellationToken.None); } catch (ErreurRsolve) { sans = true; }
            Verifier("ZIP AES : refusé sans mot de passe", sans);
            var faux = "";
            try { Archives.Extraire(chiffre, Chemin("extrait5"), CancellationToken.None, "pas-le-bon"); } catch (ErreurRsolve ex) { faux = ex.Message; }
            Verifier("ZIP AES : mauvais mot de passe signalé", faux.Contains("incorrect"), faux);
            var septZip = @"C:\Program Files\7-Zip\7z.exe";
            if (File.Exists(septZip))
            {
                var t = Proc.Lancer(septZip, new[] { "t", "-pmotdepasse", chiffre }, CancellationToken.None, null, 60000, _dossier);
                Verifier("ZIP AES lisible par 7-Zip", t.Code == 0, t.Sortie);
                var t2 = Proc.Lancer(septZip, new[] { "t", zip }, CancellationToken.None, null, 60000, _dossier);
                Verifier("ZIP lisible par 7-Zip", t2.Code == 0, t2.Sortie);
            }
            var racine = Chemin("racine");
            Verifier("chemin piégé ../ neutralisé", Archives.CheminSur(racine, "../../Windows/evil.dll").StartsWith(Path.GetFullPath(racine)));
            Verifier("chemin absolu neutralisé", Archives.CheminSur(racine, "/C:/x.txt").StartsWith(Path.GetFullPath(racine)));
            var piege = Chemin("piege.zip");
            using (var z = ZipFile.Open(piege, ZipArchiveMode.Create))
                using (var w = new StreamWriter(z.CreateEntry("../../sortie.txt").Open())) w.Write("x");
            var dest4 = Archives.Extraire(piege, Chemin("extrait4"), CancellationToken.None);
            Verifier("ZIP piégé : rien écrit hors du dossier", !File.Exists(Path.Combine(_dossier, "sortie.txt")) && Directory.GetFiles(dest4, "*", SearchOption.AllDirectories).Length == 1);
            var tmp = Path.Combine(_dossier, "repack");
            Directory.CreateDirectory(tmp);
            var re = Archives.VersZip(zip, tmp, CancellationToken.None);
            Verifier("ZIP → ZIP refait", new FileInfo(re).Length > 0);
        }

        static void TestDocx()
        {
            var docx = Chemin("rapport.docx");
            using (var z = ZipFile.Open(docx, ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(z.CreateEntry("[Content_Types].xml").Open())) w.Write("<Types/>");
                using (var w = new StreamWriter(z.CreateEntry("docProps/core.xml").Open()))
                    w.Write("<cp:coreProperties xmlns:cp=\"x\" xmlns:dc=\"y\"><dc:creator>Jean Secret</dc:creator></cp:coreProperties>");
                using (var w = new StreamWriter(z.CreateEntry("docProps/app.xml").Open())) w.Write("<Properties><Company>Entreprise Secrète</Company></Properties>");
                using (var w = new StreamWriter(z.CreateEntry("word/document.xml").Open())) w.Write("<w:document w:author=\"Jean Secret\"/>");
                var photo = Photo("dans-docx.jpg", 3000, 2000, false);
                z.CreateEntryFromFile(photo, "word/media/image1.jpg");
            }
            var tmp = Path.Combine(_dossier, "docx");
            Directory.CreateDirectory(tmp);
            var avant = new FileInfo(docx).Length;
            var r = Bureautique.Compresser(docx, avant / 3, tmp);
            Verifier("Word : photos allégées sous la cible", r.ObjectifAtteint && new FileInfo(r.Fichier).Length <= avant / 3);
            using (var z = ZipFile.OpenRead(r.Fichier)) Verifier("Word : toujours un ZIP valide", z.GetEntry("word/document.xml") != null);
            var net = Path.Combine(tmp, "net.docx");
            Metadonnees.NettoyerBureautique(docx, net);
            using (var z = ZipFile.OpenRead(net))
            {
                string Lire(string n) { using (var s = new StreamReader(z.GetEntry(n).Open())) return s.ReadToEnd(); }
                Verifier("Word : auteur retiré", !Lire("docProps/core.xml").Contains("Jean Secret"));
                Verifier("Word : entreprise retirée", !Lire("docProps/app.xml").Contains("Secrète"));
                Verifier("Word : auteur des modifications retiré", !Lire("word/document.xml").Contains("Jean Secret"));
            }
        }

        static void TestAiguillage()
        {
            Aiguillage.Detecter();
            var dossier = Path.Combine(_dossier, "bout-en-bout");
            Directory.CreateDirectory(dossier);
            var src = Path.Combine(dossier, "IMG_0001.jpg");
            File.Copy(Photo("e2e.jpg"), src);
            var original = File.ReadAllBytes(src);
            var r = Aiguillage.Traiter(src, new Demande { Action = TypeAction.Convertir, Vers = "png" }, null, null, CancellationToken.None);
            Verifier("JPG → PNG rangé à côté", r.Chemin == Path.Combine(dossier, "IMG_0001.png") && File.Exists(r.Chemin), r.Chemin);
            var r2 = Aiguillage.Traiter(src, new Demande { Action = TypeAction.Convertir, Vers = "png" }, null, null, CancellationToken.None);
            Verifier("deuxième fois : nouveau nom, rien d'écrasé", r2.Chemin.EndsWith("IMG_0001 (2).png"), r2.Chemin);
            var r3 = Aiguillage.Traiter(src, new Demande { Action = TypeAction.Compresser, TailleMaxMo = 0.1 }, null, null, CancellationToken.None);
            Verifier("compression rangée avec « (compressé) »", r3.Chemin.EndsWith("IMG_0001 (compressé).jpg") && r3.Apres <= 0.1 * 1048576, r3.Chemin);
            var r4 = Aiguillage.Traiter(src, new Demande { Action = TypeAction.Nettoyer }, null, null, CancellationToken.None);
            Verifier("nettoyage rangé avec « (nettoyé) »", r4.Chemin.EndsWith("IMG_0001 (nettoyé).jpg") && !Encoding.ASCII.GetString(File.ReadAllBytes(r4.Chemin)).Contains("Apple"));
            Verifier("l'original n'a pas bougé", File.ReadAllBytes(src).SequenceEqual(original));
            var r5 = Aiguillage.Traiter(src, new Demande { Action = TypeAction.Compresser, TailleMaxMo = 50 }, null, null, CancellationToken.None);
            Verifier("déjà sous la taille : rien produit", r5.Chemin == src && r5.Note.Length > 0);
            var csv = Path.Combine(dossier, "liste.csv");
            File.WriteAllText(csv, "nom;age\nLisa;30\n", Encoding.UTF8);
            var r6 = Aiguillage.Traiter(csv, new Demande { Vers = "xlsx" }, null, null, CancellationToken.None);
            Verifier("CSV → Excel sur le PC", Donnees.LireXlsx(r6.Chemin).Lignes[0][0] == "Lisa");
            var refuse = false;
            try { Aiguillage.Traiter(Path.Combine(dossier, "note.md"), new Demande { Vers = "docx" }, null, null, CancellationToken.None); }
            catch (ErreurRsolve) { refuse = true; }
            Verifier("fichier absent : message clair", refuse);
            var pdf = Aiguillage.ImagesEnUnPdf(new[] { src, r.Chemin }, new Demande { Vers = "pdf" }, CancellationToken.None);
            Verifier("deux images → un PDF de 2 pages", Pdf.NombrePages(pdf.Chemin) == 2 && pdf.Chemin.EndsWith("IMG_0001 (+1).pdf"), pdf.Chemin);
        }

        static void TestDivers()
        {
            Verifier("archive ffmpeg stable choisie", Media.ChoisirArchive(new[] {
                "ffmpeg-master-latest-win64-gpl.zip", "ffmpeg-n7.1-latest-win64-gpl-7.1.zip", "ffmpeg-n8.0-latest-win64-gpl-8.0.zip",
                "ffmpeg-n8.0-latest-win64-lgpl-8.0.zip", "ffmpeg-n8.0-latest-linux64-gpl-8.0.tar.xz" }) == "ffmpeg-n8.0-latest-win64-gpl-8.0.zip");
            Verifier("archive ffmpeg de secours", Media.ChoisirArchive(new[] { "ffmpeg-master-latest-win64-gpl.zip" }) == "ffmpeg-master-latest-win64-gpl.zip");
            Verifier("extension de la réponse du lab", Lab.ExtensionReponse("attachment; filename*=utf-8''Mon%20%C3%A9cran%20%281%29.jpg") == "jpg");
            Verifier("extension simple", Lab.ExtensionReponse("attachment; filename=\"a.pdf\"") == "pdf");
            Verifier("nom libre", Path.GetFileName(AppPaths.CheminLibre(_dossier, "nouveau", "txt")) == "nouveau.txt");
            Verifier("nom nettoyé", AppPaths.NomSur("a:b*c?.txt") == "a_b_c_.txt");
            var secret = Coffre.Proteger("ma-cle-api");
            Verifier("clé chiffrée (DPAPI)", secret != "ma-cle-api" && Coffre.Lire(secret) == "ma-cle-api");
        }

        static void TestMedia()
        {
            if (!Media.Disponible) Media.Telecharger(null, CancellationToken.None);
            Verifier("ffmpeg téléchargé et vérifié", Media.Disponible);
            var tmp = Path.Combine(_dossier, "media");
            Directory.CreateDirectory(tmp);
            var src = Path.Combine(tmp, "clip.mov");
            var gen = Proc.Lancer(Media.Ffmpeg, new[] { "-y", "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=30", "-f", "lavfi", "-i", "sine=frequency=440",
                "-t", "8", "-c:v", "mpeg4", "-q:v", "2", "-c:a", "pcm_s16le", "-metadata", "location=+43.5+1.3/", src }, CancellationToken.None);
            Verifier("vidéo de test créée", gen.Code == 0 && File.Exists(src));
            var d = new Demande { Nettoyer = true };
            var mp4 = Media.Convertir(src, "mp4", d, tmp, null, CancellationToken.None);
            Verifier("MOV → MP4", File.Exists(mp4.Fichier) && Media.Analyser(mp4.Fichier, CancellationToken.None).Video == "h264");
            Verifier("MP4 sans position GPS", !Encoding.ASCII.GetString(File.ReadAllBytes(mp4.Fichier)).Contains("+43.5"));
            var mp3 = Media.Convertir(src, "mp3", new Demande { Debut = 1, Duree = 2 }, Path.Combine(tmp), null, CancellationToken.None);
            Verifier("son extrait (2 s)", Math.Abs(Media.Analyser(mp3.Fichier, CancellationToken.None).Duree - 2) < 0.3);
            var cible = 400 * 1024;
            var c = Media.Compresser(src, cible, tmp, null, CancellationToken.None);
            Verifier("vidéo compressée sous 400 Ko", new FileInfo(c.Fichier).Length <= cible, new FileInfo(c.Fichier).Length + " o");
            var trop = false;
            try { Media.Compresser(src, 1000, tmp, null, CancellationToken.None); } catch (ErreurRsolve ex) { trop = ex.Message.Contains("minimum"); }
            Verifier("taille impossible : minimum indiqué", trop);
        }
    }
}
