using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;

namespace RsolveConvertir.Infra
{
    /// <summary>
    /// Chargement des bibliothèques rangées dans l'exe (un seul fichier à copier, comme les autres applis Rsolve).
    /// Les DLL .NET sont chargées en mémoire ; le moteur d'images natif est écrit une fois dans le profil.
    /// </summary>
    public static class Embarque
    {
        const string Prefixe = "rsolve.lib.";
        static readonly Dictionary<string, Assembly> Charges = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
        static readonly object Verrou = new object();

        public static void Activer()
        {
            AppDomain.CurrentDomain.AssemblyResolve += Resoudre;
        }

        static Assembly Resoudre(object sender, ResolveEventArgs args)
        {
            var nom = new AssemblyName(args.Name).Name;
            if (nom.EndsWith(".resources", StringComparison.OrdinalIgnoreCase)) return null;
            lock (Verrou)
            {
                if (Charges.TryGetValue(nom, out var deja)) return deja;
                var deLaListe = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => string.Equals(a.GetName().Name, nom, StringComparison.OrdinalIgnoreCase));
                if (deLaListe != null && !deLaListe.IsDynamic && deLaListe != typeof(Embarque).Assembly)
                {
                    Charges[nom] = deLaListe;
                    return deLaListe;
                }
                using (var s = typeof(Embarque).Assembly.GetManifestResourceStream(Prefixe + nom + ".dll"))
                {
                    if (s == null) return null;
                    var octets = new byte[s.Length];
                    LireTout(s, octets);
                    var asm = Assembly.Load(octets);
                    Charges[nom] = asm;
                    return asm;
                }
            }
        }

        static void LireTout(Stream s, byte[] dest)
        {
            int lu = 0;
            while (lu < dest.Length)
            {
                var n = s.Read(dest, lu, dest.Length - lu);
                if (n <= 0) break;
                lu += n;
            }
        }

        /// <summary>Écrit les DLL natives (moteur d'images) dans un dossier du profil et renvoie ce dossier.</summary>
        public static string PreparerNatifs()
        {
            var asm = typeof(Embarque).Assembly;
            var natifs = asm.GetManifestResourceNames()
                .Where(n => n.StartsWith(Prefixe, StringComparison.OrdinalIgnoreCase) && n.IndexOf("Native", StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();
            var version = asm.GetName().Version.ToString();
            var dossier = Path.Combine(AppPaths.Donnees, "natif", version);
            Directory.CreateDirectory(dossier);
            foreach (var res in natifs)
            {
                var fichier = Path.Combine(dossier, res.Substring(Prefixe.Length));
                using (var s = asm.GetManifestResourceStream(res))
                {
                    var octets = new byte[s.Length];
                    LireTout(s, octets);
                    // Réécrit le fichier s'il manque ou s'il a été modifié depuis
                    if (!File.Exists(fichier) || !MemeContenu(fichier, octets))
                    {
                        var tmp = fichier + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        File.WriteAllBytes(tmp, octets);
                        if (File.Exists(fichier)) File.Delete(fichier);
                        File.Move(tmp, fichier);
                    }
                }
            }
            NettoyerAnciennesVersions(Path.Combine(AppPaths.Donnees, "natif"), version);
            return dossier;
        }

        static bool MemeContenu(string fichier, byte[] attendu)
        {
            try
            {
                if (new FileInfo(fichier).Length != attendu.Length) return false;
                using (var sha = SHA256.Create())
                using (var f = File.OpenRead(fichier))
                    return sha.ComputeHash(f).SequenceEqual(sha.ComputeHash(attendu));
            }
            catch { return false; }
        }

        static void NettoyerAnciennesVersions(string racine, string garder)
        {
            try
            {
                foreach (var d in Directory.GetDirectories(racine))
                    if (!string.Equals(Path.GetFileName(d), garder, StringComparison.OrdinalIgnoreCase))
                        try { Directory.Delete(d, true); } catch { }
            }
            catch { }
        }
    }
}
