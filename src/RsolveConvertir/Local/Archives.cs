using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using ICSharpCode.SharpZipLib.Zip;
using RsolveConvertir.Core;
using RsolveConvertir.Infra;
using SharpCompress.Archives;
using SharpCompress.Readers;

namespace RsolveConvertir.Local
{
    /// <summary>Archives : extraire (ZIP, RAR, 7z, TAR, GZ…), refaire en ZIP, créer un ZIP chiffré.</summary>
    public static class Archives
    {
        const long LimiteExtraction = 20L * 1024 * 1024 * 1024; // garde-fou contre les « bombes » ZIP

        static bool ParFlux(string src)
        {
            var nom = Path.GetFileName(src).ToLowerInvariant();
            return nom.EndsWith(".tar") || nom.EndsWith(".gz") || nom.EndsWith(".tgz") || nom.EndsWith(".bz2") || nom.EndsWith(".xz");
        }

        /// <summary>Chemin de destination sûr : jamais en dehors du dossier d'extraction.</summary>
        public static string CheminSur(string racine, string cle)
        {
            if (string.IsNullOrEmpty(cle)) return null;
            var propre = cle.Replace('/', '\\').TrimStart('\\');
            var morceaux = propre.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(m => m != "." && m != "..").Select(AppPaths.NomSur).ToArray();
            if (morceaux.Length == 0) return null;
            var racineComplete = Path.GetFullPath(racine).TrimEnd('\\') + "\\";
            var dest = Path.GetFullPath(Path.Combine(racineComplete, Path.Combine(morceaux)));
            return dest.StartsWith(racineComplete, StringComparison.OrdinalIgnoreCase) ? dest : null;
        }

        public static string Extraire(string src, string dossier, CancellationToken annulation, string motDePasse = null)
        {
            Directory.CreateDirectory(dossier);
            long total = 0;
            int fichiers = 0;
            var options = new ReaderOptions();
            if (!string.IsNullOrEmpty(motDePasse)) options = new ReaderOptions { Password = motDePasse };
            try
            {
                if (Formats.Ext(src) == "zip")
                {
                    // ZIP (y compris chiffrés AES, ceux de 7-Zip et WinZip) : SharpZipLib
                    using (var zf = new ICSharpCode.SharpZipLib.Zip.ZipFile(File.OpenRead(src)))
                    {
                        if (!string.IsNullOrEmpty(motDePasse)) zf.Password = motDePasse;
                        foreach (ZipEntry e in zf)
                        {
                            annulation.ThrowIfCancellationRequested();
                            if (!e.IsFile) continue;
                            if (e.IsCrypted && string.IsNullOrEmpty(motDePasse)) throw new ErreurRsolve("Archive protégée par un mot de passe.");
                            var dest = Preparer(dossier, e.Name, e.Size, ref total);
                            if (dest == null) continue;
                            using (var entree = zf.GetInputStream(e))
                            using (var sortie = File.Create(dest))
                                entree.CopyTo(sortie);
                            fichiers++;
                        }
                    }
                }
                else if (ParFlux(src))
                {
                    using (var lecteur = ReaderFactory.OpenReader(src, options))
                        while (lecteur.MoveToNextEntry())
                            Ecrire(lecteur, dossier, ref total, ref fichiers, annulation);
                }
                else
                {
                    using (var archive = ArchiveFactory.OpenArchive(src, options))
                    {
                        // Archives « solides » (7z, certains RAR) : lecture d'un bout à l'autre ; les autres : entrée par entrée
                        if (archive.IsSolid || Formats.Ext(src) == "7z")
                        {
                            using (var lecteur = archive.ExtractAllEntries())
                                while (lecteur.MoveToNextEntry())
                                    Ecrire(lecteur, dossier, ref total, ref fichiers, annulation);
                        }
                        else
                        {
                            foreach (var e in archive.Entries)
                            {
                                annulation.ThrowIfCancellationRequested();
                                if (e.IsDirectory) continue;
                                var dest = Preparer(dossier, e.Key, e.Size, ref total);
                                if (dest == null) continue;
                                using (var entree = e.OpenEntryStream())
                                using (var sortie = File.Create(dest))
                                    entree.CopyTo(sortie);
                                fichiers++;
                            }
                        }
                    }
                }
            }
            catch (ErreurRsolve) { throw; }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                var m = ex.Message;
                var msg = m.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0 || m.IndexOf("encrypt", StringComparison.OrdinalIgnoreCase) >= 0
                          || m.IndexOf("Authentication", StringComparison.OrdinalIgnoreCase) >= 0
                    ? (string.IsNullOrEmpty(motDePasse) ? "Archive protégée par un mot de passe." : "Mot de passe de l'archive incorrect.")
                    : "Archive illisible ou abîmée.";
                throw new ErreurRsolve(msg, ex);
            }
            if (fichiers == 0) throw new ErreurRsolve("Archive vide.");
            return dossier;
        }

        static void Ecrire(IReader lecteur, string dossier, ref long total, ref int fichiers, CancellationToken annulation)
        {
            annulation.ThrowIfCancellationRequested();
            var e = lecteur.Entry;
            if (e.IsDirectory) return;
            var dest = Preparer(dossier, e.Key, e.Size, ref total);
            if (dest == null) return;
            using (var sortie = File.Create(dest)) lecteur.WriteEntryTo(sortie);
            fichiers++;
        }

        /// <summary>Chemin sûr et contrôle de la taille totale ; crée le dossier parent.</summary>
        static string Preparer(string dossier, string cle, long taille, ref long total)
        {
            var dest = CheminSur(dossier, cle);
            if (dest == null) return null;
            total += Math.Max(0, taille);
            if (total > LimiteExtraction) throw new ErreurRsolve("Archive trop volumineuse une fois extraite (plus de 20 Go) : arrêt par sécurité.");
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            return dest;
        }

        /// <summary>RAR, 7z, TAR… vers un ZIP lisible partout.</summary>
        public static string VersZip(string src, string tmp, CancellationToken annulation)
        {
            var dossier = Path.Combine(tmp, "contenu");
            Extraire(src, dossier, annulation);
            var sortie = Path.Combine(tmp, "resultat.zip");
            System.IO.Compression.ZipFile.CreateFromDirectory(dossier, sortie, CompressionLevel.Optimal, false);
            return sortie;
        }

        /// <summary>Crée un ZIP avec des fichiers et dossiers. Avec mot de passe : chiffrement AES 256 bits.</summary>
        public static string CreerZip(IList<string> elements, string sortie, string motDePasse, CancellationToken annulation)
        {
            var aEcrire = new List<Tuple<string, string>>(); // chemin, nom dans l'archive
            foreach (var el in elements)
            {
                if (Directory.Exists(el))
                {
                    var parent = Path.GetDirectoryName(Path.GetFullPath(el).TrimEnd('\\'));
                    foreach (var f in Directory.EnumerateFiles(el, "*", SearchOption.AllDirectories))
                        aEcrire.Add(Tuple.Create(f, f.Substring(parent.Length).TrimStart('\\').Replace('\\', '/')));
                }
                else if (File.Exists(el)) aEcrire.Add(Tuple.Create(el, Path.GetFileName(el)));
            }
            if (aEcrire.Count == 0) throw new ErreurRsolve("Rien à mettre dans l'archive.");
            // Deux fichiers du même nom : le second est renommé
            var vus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < aEcrire.Count; i++)
            {
                var nom = aEcrire[i].Item2;
                var n = 2;
                while (!vus.Add(nom))
                    nom = Path.Combine(Path.GetDirectoryName(aEcrire[i].Item2) ?? "", Path.GetFileNameWithoutExtension(aEcrire[i].Item2) + " (" + n++ + ")" + Path.GetExtension(aEcrire[i].Item2)).Replace('\\', '/');
                aEcrire[i] = Tuple.Create(aEcrire[i].Item1, nom);
            }

            using (var fichier = File.Create(sortie))
            using (var zip = new ZipOutputStream(fichier))
            {
                zip.SetLevel(9);
                if (!string.IsNullOrEmpty(motDePasse)) zip.Password = motDePasse;
                var tampon = new byte[1 << 16];
                foreach (var el in aEcrire)
                {
                    annulation.ThrowIfCancellationRequested();
                    var info = new FileInfo(el.Item1);
                    var entree = new ZipEntry(ZipEntry.CleanName(el.Item2)) { DateTime = info.LastWriteTime, Size = info.Length };
                    if (!string.IsNullOrEmpty(motDePasse)) entree.AESKeySize = 256;
                    zip.PutNextEntry(entree);
                    using (var f = File.OpenRead(el.Item1))
                    {
                        int n;
                        while ((n = f.Read(tampon, 0, tampon.Length)) > 0) zip.Write(tampon, 0, n);
                    }
                    zip.CloseEntry();
                }
                zip.IsStreamOwner = true;
            }
            return sortie;
        }

        /// <summary>Dernier recours de la compression : ranger le fichier dans un ZIP compressé au maximum.</summary>
        public static ResultatLocal Compresser(string src, string nom, long cible, string tmp)
        {
            var sortie = Path.Combine(tmp, "resultat.zip");
            using (var z = System.IO.Compression.ZipFile.Open(sortie, ZipArchiveMode.Create))
                z.CreateEntryFromFile(src, nom, CompressionLevel.Optimal);
            var taille = new FileInfo(sortie).Length;
            if (taille >= new FileInfo(src).Length) throw new ErreurRsolve("Ce type de fichier ne se compresse pas davantage.");
            var ok = taille <= cible;
            return new ResultatLocal(sortie, ok ? "Fichier rangé dans un ZIP compressé" : "Taille demandée impossible à atteindre, voici le plus léger obtenu", ok);
        }
    }
}
