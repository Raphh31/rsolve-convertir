using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using ImageMagick;
using RsolveConvertir.Core;

namespace RsolveConvertir.Local
{
    /// <summary>
    /// Retrait des métadonnées : position GPS, modèle du téléphone, auteur, logiciel, dates…
    /// JPEG et PNG sont nettoyés sans recompression (aucune perte de qualité).
    /// </summary>
    public static class Metadonnees
    {
        public static bool Gere(string chemin)
        {
            var e = Formats.Ext(chemin);
            var f = Formats.FamilleDe(e);
            return f == Famille.Image || f == Famille.Raw || f == Famille.Pdf || Formats.EstMedia(f) || ZipBureautique(e);
        }

        public static bool ZipBureautique(string ext) => new[] { "docx", "xlsx", "pptx", "odt", "ods", "odp" }.Contains(ext);

        public static string Nettoyer(string src, string tmp, CancellationToken annulation)
        {
            var e = Formats.Ext(src);
            var f = Formats.FamilleDe(e);
            var sortie = Path.Combine(tmp, "propre." + e);
            if (e == "jpg") { File.WriteAllBytes(sortie, NettoyerJpeg(File.ReadAllBytes(src))); return sortie; }
            if (e == "png") { File.WriteAllBytes(sortie, NettoyerPng(File.ReadAllBytes(src))); return sortie; }
            if (f == Famille.Image || f == Famille.Raw)
            {
                using (var img = Images.Lire(src))
                {
                    img.AutoOrient();
                    img.Strip();
                    if (f == Famille.Raw || e == "heic" || e == "svg" || e == "psd")
                    {
                        // Formats que le moteur ne réécrit pas : on garde une copie propre en JPEG
                        sortie = Path.Combine(tmp, "propre.jpg");
                        img.Quality = 95;
                        img.Write(sortie, MagickFormat.Jpeg);
                    }
                    else
                    {
                        if (e == "webp" || e == "avif") img.Quality = 95;
                        img.Write(sortie);
                    }
                }
                return sortie;
            }
            if (f == Famille.Pdf) return Pdf.Nettoyer(src, sortie);
            if (Formats.EstMedia(f)) return Media.Nettoyer(src, tmp, annulation);
            if (ZipBureautique(e)) { NettoyerBureautique(src, sortie); return sortie; }
            throw new ErreurRsolve("Ce type de fichier n'a pas de métadonnées que l'appli sait retirer.");
        }

        // ---------------------------------------------------------------- JPEG

        /// <summary>
        /// Retire EXIF, XMP, IPTC et commentaires d'un JPEG sans le recompresser.
        /// L'orientation est gardée dans un petit bloc EXIF neuf, sinon la photo s'afficherait couchée.
        /// </summary>
        public static byte[] NettoyerJpeg(byte[] d)
        {
            if (d.Length < 4 || d[0] != 0xFF || d[1] != 0xD8) throw new ErreurRsolve("Fichier JPEG invalide.");
            var orientation = LireOrientation(d);
            var sortie = new MemoryStream(d.Length);
            sortie.WriteByte(0xFF);
            sortie.WriteByte(0xD8);
            bool exifEcrit = false;
            // L'EXIF se place juste après le début du fichier, ou juste après le bloc JFIF s'il y en a un
            if (orientation > 1 && !(d[2] == 0xFF && d[3] == 0xE0))
            {
                EcrireExifOrientation(sortie, orientation);
                exifEcrit = true;
            }
            int i = 2;
            while (i + 4 <= d.Length)
            {
                if (d[i] != 0xFF) throw new ErreurRsolve("Structure JPEG inattendue.");
                var marqueur = d[i + 1];
                if (marqueur == 0xFF) { i++; continue; } // remplissage
                if (marqueur == 0xDA || marqueur == 0xD9)
                {
                    // Début de l'image elle-même : on recopie tout le reste tel quel
                    if (!exifEcrit && orientation > 1) EcrireExifOrientation(sortie, orientation);
                    sortie.Write(d, i, d.Length - i);
                    return sortie.ToArray();
                }
                if (marqueur >= 0xD0 && marqueur <= 0xD7) { sortie.Write(d, i, 2); i += 2; continue; }
                var longueur = (d[i + 2] << 8) | d[i + 3];
                if (longueur < 2 || i + 2 + longueur > d.Length) throw new ErreurRsolve("Structure JPEG abîmée.");
                // APP1 (EXIF, XMP), APP12, APP13 (IPTC/Photoshop) et COM : retirés. APP0 (JFIF), APP2 (profil couleur), APP14 (Adobe) : gardés.
                bool retirer = marqueur == 0xE1 || marqueur == 0xEC || marqueur == 0xED || marqueur == 0xFE
                               || (marqueur >= 0xE3 && marqueur <= 0xEB) || marqueur == 0xEF;
                if (!retirer)
                {
                    sortie.Write(d, i, 2 + longueur);
                    if (marqueur == 0xE0 && !exifEcrit && orientation > 1) { EcrireExifOrientation(sortie, orientation); exifEcrit = true; }
                }
                i += 2 + longueur;
            }
            return sortie.ToArray();
        }

        /// <summary>Orientation EXIF (1 à 8), 1 si absente.</summary>
        public static int LireOrientation(byte[] d)
        {
            int i = 2;
            while (i + 4 <= d.Length && d[i] == 0xFF)
            {
                var m = d[i + 1];
                if (m == 0xDA || m == 0xD9) break;
                var len = (d[i + 2] << 8) | d[i + 3];
                if (m == 0xE1 && len > 14 && i + 2 + len <= d.Length && Encoding.ASCII.GetString(d, i + 4, 4) == "Exif")
                {
                    int t = i + 10; // début de l'en-tête TIFF
                    bool le = d[t] == 0x49;
                    int U16(int p) => le ? d[p] | (d[p + 1] << 8) : (d[p] << 8) | d[p + 1];
                    int U32(int p) => le ? d[p] | (d[p + 1] << 8) | (d[p + 2] << 16) | (d[p + 3] << 24) : (d[p] << 24) | (d[p + 1] << 16) | (d[p + 2] << 8) | d[p + 3];
                    var ifd = t + U32(t + 4);
                    if (ifd + 2 > i + 2 + len) return 1;
                    var n = U16(ifd);
                    for (int k = 0; k < n; k++)
                    {
                        var e = ifd + 2 + k * 12;
                        if (e + 12 > i + 2 + len) break;
                        if (U16(e) == 0x0112) { var v = U16(e + 8); return v >= 1 && v <= 8 ? v : 1; }
                    }
                    return 1;
                }
                i += 2 + len;
            }
            return 1;
        }

        static void EcrireExifOrientation(Stream s, int orientation)
        {
            // APP1 « Exif » + en-tête TIFF petit-boutiste + un seul champ : Orientation
            var bloc = new byte[]
            {
                0xFF, 0xE1, 0x00, 0x22, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0x00, 0x00,
                0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00,
                0x01, 0x00,
                0x12, 0x01, 0x03, 0x00, 0x01, 0x00, 0x00, 0x00, (byte)orientation, 0x00, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x00,
            };
            s.Write(bloc, 0, bloc.Length);
        }

        // ---------------------------------------------------------------- PNG

        static readonly HashSet<string> BlocsPngRetires = new HashSet<string> { "tEXt", "zTXt", "iTXt", "eXIf", "tIME" };

        /// <summary>Retire textes, EXIF et date d'un PNG sans toucher à l'image.</summary>
        public static byte[] NettoyerPng(byte[] d)
        {
            var signature = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            if (d.Length < 8 || !d.Take(8).SequenceEqual(signature)) throw new ErreurRsolve("Fichier PNG invalide.");
            var sortie = new MemoryStream(d.Length);
            sortie.Write(d, 0, 8);
            int i = 8;
            while (i + 12 <= d.Length)
            {
                var longueur = (d[i] << 24) | (d[i + 1] << 16) | (d[i + 2] << 8) | d[i + 3];
                if (longueur < 0 || i + 12 + longueur > d.Length) throw new ErreurRsolve("Structure PNG abîmée.");
                var type = Encoding.ASCII.GetString(d, i + 4, 4);
                if (!BlocsPngRetires.Contains(type)) sortie.Write(d, i, 12 + longueur);
                i += 12 + longueur;
                if (type == "IEND") break;
            }
            return sortie.ToArray();
        }

        // ---------------------------------------------------------------- Word, Excel, PowerPoint, ODF

        const string CoreVide = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n" +
            "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" " +
            "xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:dcterms=\"http://purl.org/dc/terms/\" " +
            "xmlns:dcmitype=\"http://purl.org/dc/dcmitype/\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"/>";

        public static void NettoyerBureautique(string src, string sortie)
        {
            File.Copy(src, sortie, true);
            using (var z = ZipFile.Open(sortie, ZipArchiveMode.Update))
            {
                Remplacer(z, "docProps/core.xml", _ => CoreVide);
                Remplacer(z, "docProps/app.xml", t => Regex.Replace(t, "<(Company|Manager|Template|HyperlinkBase)>[^<]*</\\1>", "<$1></$1>"));
                Remplacer(z, "meta.xml", t => Regex.Replace(t, "<office:meta>.*</office:meta>", "<office:meta/>", RegexOptions.Singleline));
                // Word : auteurs des commentaires et des modifications suivies
                foreach (var nom in new[] { "word/comments.xml", "word/document.xml", "word/people.xml" })
                    Remplacer(z, nom, t => Regex.Replace(t, "w:(author|initials)=\"[^\"]*\"", "w:$1=\"\""));
            }
        }

        static void Remplacer(ZipArchive z, string nom, Func<string, string> transformer)
        {
            var e = z.GetEntry(nom);
            if (e == null) return;
            string texte;
            using (var r = new StreamReader(e.Open(), Encoding.UTF8)) texte = r.ReadToEnd();
            var nouveau = transformer(texte);
            if (nouveau == texte) return;
            e.Delete();
            var n = z.CreateEntry(nom, CompressionLevel.Optimal);
            using (var w = new StreamWriter(n.Open(), new UTF8Encoding(false))) w.Write(nouveau);
        }
    }
}
