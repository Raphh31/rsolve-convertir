using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using ImageMagick;
using Microsoft.Win32;
using RsolveConvertir.Core;

namespace RsolveConvertir.Local
{
    /// <summary>
    /// Word, Excel et PowerPoint du PC quand ils sont installés (rendu identique à l'original).
    /// Sinon, la bureautique passe par Rsolve Lab (LibreOffice).
    /// </summary>
    public static class Bureautique
    {
        public static bool Installe(string progId)
        {
            try
            {
                using (var k = Registry.ClassesRoot.OpenSubKey(progId + @"\CLSID"))
                    return k != null;
            }
            catch { return false; }
        }

        public static void Detecter(CapacitesLocales cap)
        {
            cap.Word = Installe("Word.Application");
            cap.Excel = Installe("Excel.Application");
            cap.PowerPoint = Installe("PowerPoint.Application");
        }

        /// <summary>Lance l'automatisation Office sur un fil STA, avec un délai maximum.</summary>
        static void SurFilSta(Action action, int delaiMs = 5 * 60 * 1000)
        {
            Exception erreur = null;
            var fil = new Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { erreur = ex; }
            });
            fil.SetApartmentState(ApartmentState.STA);
            fil.IsBackground = true;
            fil.Start();
            if (!fil.Join(delaiMs)) throw new ErreurRsolve("Office ne répond pas : conversion abandonnée.");
            if (erreur is ErreurRsolve) throw erreur;
            if (erreur != null) throw new ErreurRsolve("Office n'a pas pu convertir le fichier : " + erreur.Message, erreur);
        }

        static void Liberer(object o)
        {
            try { if (o != null && Marshal.IsComObject(o)) Marshal.FinalReleaseComObject(o); } catch { }
        }

        public static string Convertir(string src, string vers, string tmp)
        {
            var f = Formats.FamilleDe(src);
            var sortie = Path.Combine(tmp, "resultat." + vers);
            src = Path.GetFullPath(src);
            switch (f)
            {
                case Famille.Texte:
                case Famille.Pdf:
                    SurFilSta(() => Word(src, vers, sortie));
                    break;
                case Famille.Tableur:
                    SurFilSta(() => Excel(src, vers, sortie));
                    break;
                case Famille.Presentation:
                    SurFilSta(() => PowerPoint(src, vers, sortie));
                    break;
                default:
                    throw new ErreurRsolve("Pas de logiciel Office pour ce fichier.");
            }
            if (!File.Exists(sortie)) throw new ErreurRsolve("Office n'a produit aucun fichier.");
            return sortie;
        }

        static void Word(string src, string vers, string sortie)
        {
            dynamic app = null, doc = null;
            try
            {
                app = Activator.CreateInstance(Type.GetTypeFromProgID("Word.Application"));
                app.Visible = false;
                app.DisplayAlerts = 0; // wdAlertsNone
                app.AutomationSecurity = 3; // msoAutomationSecurityForceDisable : aucune macro
                doc = app.Documents.Open(src, false, true, false); // ConfirmConversions, ReadOnly, AddToRecentFiles
                int code;
                switch (vers)
                {
                    case "pdf": doc.ExportAsFixedFormat(sortie, 17); return; // wdExportFormatPDF
                    case "docx": code = 16; break;  // wdFormatDocumentDefault
                    case "odt": code = 23; break;   // wdFormatOpenDocumentText
                    case "rtf": code = 6; break;
                    case "txt": code = 7; break;    // wdFormatUnicodeText
                    case "html": code = 10; break;  // wdFormatFilteredHTML
                    default: throw new ErreurRsolve("Word ne sait pas produire du " + vers.ToUpperInvariant());
                }
                doc.SaveAs2(sortie, code);
            }
            finally
            {
                try { doc?.Close(0); } catch { }
                try { app?.Quit(0); } catch { }
                Liberer(doc);
                Liberer(app);
            }
        }

        static void Excel(string src, string vers, string sortie)
        {
            dynamic app = null, wb = null;
            try
            {
                app = Activator.CreateInstance(Type.GetTypeFromProgID("Excel.Application"));
                app.Visible = false;
                app.DisplayAlerts = false;
                app.AutomationSecurity = 3;
                wb = app.Workbooks.Open(src, 0, true); // UpdateLinks = non, ReadOnly
                int code;
                switch (vers)
                {
                    case "pdf": wb.ExportAsFixedFormat(0, sortie); return; // xlTypePDF
                    case "xlsx": code = 51; break;  // xlOpenXMLWorkbook
                    case "ods": code = 60; break;   // xlOpenDocumentSpreadsheet
                    case "csv": code = 62; break;   // xlCSVUTF8
                    case "html": code = 44; break;  // xlHtml
                    default: throw new ErreurRsolve("Excel ne sait pas produire du " + vers.ToUpperInvariant());
                }
                wb.SaveAs(sortie, code);
            }
            finally
            {
                try { wb?.Close(false); } catch { }
                try { app?.Quit(); } catch { }
                Liberer(wb);
                Liberer(app);
            }
        }

        static void PowerPoint(string src, string vers, string sortie)
        {
            dynamic app = null, pres = null;
            try
            {
                app = Activator.CreateInstance(Type.GetTypeFromProgID("PowerPoint.Application"));
                app.AutomationSecurity = 3;
                pres = app.Presentations.Open(src, -1, 0, 0); // ReadOnly = vrai, Untitled = faux, WithWindow = faux
                int code;
                switch (vers)
                {
                    case "pdf": code = 32; break;   // ppSaveAsPDF
                    case "pptx": code = 24; break;  // ppSaveAsOpenXMLPresentation
                    case "odp": code = 35; break;   // ppSaveAsOpenDocumentPresentation
                    default: throw new ErreurRsolve("PowerPoint ne sait pas produire du " + vers.ToUpperInvariant());
                }
                pres.SaveAs(sortie, code);
            }
            finally
            {
                try { pres?.Close(); } catch { }
                try { app?.Quit(); } catch { }
                Liberer(pres);
                Liberer(app);
            }
        }

        // ---------------------------------------------------------------- compression des documents

        static readonly string[] Recompressibles = { "docx", "xlsx", "pptx", "odt", "ods", "odp", "epub" };

        public static bool Recompressible(string chemin) => Recompressibles.Contains(Formats.Ext(chemin));

        /// <summary>Allège les photos contenues dans un Word, PowerPoint, Excel ou EPUB, sans changer le reste.</summary>
        public static ResultatLocal Compresser(string src, long cible, string tmp)
        {
            var essais = new List<string>();
            var reglages = new[] { Tuple.Create(1920, 80), Tuple.Create(1600, 70), Tuple.Create(1280, 60), Tuple.Create(1024, 50), Tuple.Create(800, 40) };
            int n = 0;
            using (var entree = ZipFile.OpenRead(src))
            {
                foreach (var r in reglages)
                {
                    var sortie = Path.Combine(tmp, "essai-" + (n++) + "." + Formats.Ext(src));
                    using (var z = ZipFile.Open(sortie, ZipArchiveMode.Create))
                    {
                        foreach (var e in entree.Entries)
                        {
                            byte[] donnees;
                            using (var s = e.Open())
                            using (var ms = new MemoryStream())
                            {
                                s.CopyTo(ms);
                                donnees = ms.ToArray();
                            }
                            var ext = Path.GetExtension(e.FullName).ToLowerInvariant();
                            if ((ext == ".jpg" || ext == ".jpeg" || ext == ".png") && donnees.Length > 30000)
                                donnees = Recompresser(donnees, ext, r.Item1, r.Item2);
                            // ODF et EPUB : « mimetype » doit rester en premier et non compressé
                            var niveau = e.FullName == "mimetype" ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
                            var nouvelle = z.CreateEntry(e.FullName, niveau);
                            nouvelle.LastWriteTime = e.LastWriteTime;
                            using (var s = nouvelle.Open()) s.Write(donnees, 0, donnees.Length);
                        }
                    }
                    essais.Add(sortie);
                    if (new FileInfo(sortie).Length <= cible) break;
                }
            }
            var res = ResultatLocal.Meilleur(essais, cible);
            if (res.ObjectifAtteint) res.Note = "Photos du document allégées";
            return res;
        }

        static byte[] Recompresser(byte[] donnees, string ext, int largeur, int qualite)
        {
            try
            {
                using (var img = new MagickImage(donnees))
                {
                    img.Strip();
                    img.Resize(new MagickGeometry((uint)largeur, (uint)largeur) { Greater = true });
                    using (var ms = new MemoryStream())
                    {
                        if (ext == ".png")
                        {
                            img.Settings.SetDefine(MagickFormat.Png, "compression-level", "9");
                            img.Write(ms, MagickFormat.Png);
                        }
                        else
                        {
                            img.Quality = (uint)qualite;
                            img.Write(ms, MagickFormat.Jpeg);
                        }
                        var res = ms.ToArray();
                        return res.Length < donnees.Length ? res : donnees;
                    }
                }
            }
            catch { return donnees; }
        }
    }
}
