using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;

namespace RsolveConvertir.Infra
{
    public class InfoMiseAJour
    {
        public Version Version;
        public string Lien = "";
        public string LienEmpreinte = "";
    }

    /// <summary>
    /// Mise à jour depuis les releases GitHub (le repo doit être public), même principe que Rsolve Pilotes :
    /// dépôt attendu uniquement, empreinte SHA-256 vérifiée, identité de l'exe vérifiée, remplacement sans script.
    /// </summary>
    public static class MiseAJour
    {
        public const string Depot = "Raphh31/rsolve-convertir";
        const string NomExe = "RsolveConvertir.exe";

        public static Version Actuelle
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            }
        }

        static string Prefixe => "https://github.com/" + Depot + "/releases/download/";

        static WebClient Client()
        {
            Reseau.Init();
            var wc = new WebClient();
            wc.Headers[HttpRequestHeader.UserAgent] = "RsolveConvertir/" + Actuelle;
            return wc;
        }

        public static InfoMiseAJour Verifier()
        {
            try
            {
                string json;
                using (var wc = Client()) json = wc.DownloadString("https://api.github.com/repos/" + Depot + "/releases/latest");
                var rel = Json.Lire(json);
                if (Json.Get(rel, "draft") is bool d && d) return null;
                if (Json.Get(rel, "prerelease") is bool p && p) return null;
                var m = Regex.Match(Json.Str(rel, "tag_name"), @"(\d+)\.(\d+)\.(\d+)");
                if (!m.Success) return null;
                var distante = new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value));
                if (distante <= Actuelle) return null;
                var assets = Json.Arr(rel, "assets");
                var exe = assets.FirstOrDefault(a => Json.Str(a, "name").Equals(NomExe, StringComparison.OrdinalIgnoreCase));
                var empreinte = assets.FirstOrDefault(a => Json.Str(a, "name").Equals(NomExe + ".sha256", StringComparison.OrdinalIgnoreCase));
                if (exe == null || empreinte == null) return null;
                var lien = Json.Str(exe, "browser_download_url");
                var lienE = Json.Str(empreinte, "browser_download_url");
                if (!lien.StartsWith(Prefixe, StringComparison.OrdinalIgnoreCase) || !lienE.StartsWith(Prefixe, StringComparison.OrdinalIgnoreCase)) return null;
                return new InfoMiseAJour { Version = distante, Lien = lien, LienEmpreinte = lienE };
            }
            catch { return null; }
        }

        /// <summary>Télécharge, vérifie et installe. Renvoie un message d'erreur, ou null si l'appli doit redémarrer.</summary>
        public static string Appliquer(InfoMiseAJour info)
        {
            string actuel = null, telecharge = null;
            try
            {
                actuel = Process.GetCurrentProcess().MainModule.FileName;
                var dossier = Path.GetDirectoryName(actuel);
                telecharge = Path.Combine(dossier, Path.GetFileNameWithoutExtension(actuel) + ".maj-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
                var ancien = actuel + ".ancien";

                using (var wc = Client())
                {
                    wc.DownloadFile(info.Lien, telecharge);
                    var attendu = (wc.DownloadString(info.LienEmpreinte) ?? "").Trim().Split(' ', '\t', '\r', '\n')[0];
                    if (!string.Equals(attendu, Empreinte.Sha256(telecharge), StringComparison.OrdinalIgnoreCase))
                        return Echec(telecharge, "Le fichier téléchargé ne correspond pas à l'empreinte publiée : mise à jour annulée.");
                }

                var nom = AssemblyName.GetAssemblyName(telecharge);
                if (!string.Equals(nom.Name, Assembly.GetExecutingAssembly().GetName().Name, StringComparison.OrdinalIgnoreCase))
                    return Echec(telecharge, "Le fichier téléchargé n'est pas Rsolve Convertir : mise à jour annulée.");
                if (new Version(nom.Version.Major, nom.Version.Minor, Math.Max(0, nom.Version.Build)) != info.Version)
                    return Echec(telecharge, "La version téléchargée ne correspond pas à celle annoncée : mise à jour annulée.");

                if (File.Exists(ancien)) File.Delete(ancien);
                File.Move(actuel, ancien);
                try { File.Move(telecharge, actuel); }
                catch { File.Move(ancien, actuel); throw; }
                Process.Start(new ProcessStartInfo(actuel, "--apres-maj") { UseShellExecute = true, WorkingDirectory = dossier });
                return null;
            }
            catch (Exception ex)
            {
                return Echec(telecharge, "Mise à jour impossible : " + ex.Message);
            }
        }

        static string Echec(string fichier, string message)
        {
            try { if (fichier != null && File.Exists(fichier)) File.Delete(fichier); } catch { }
            return message;
        }

        public static void NettoyerApresMiseAJour()
        {
            try
            {
                var actuel = Process.GetCurrentProcess().MainModule.FileName;
                var ancien = actuel + ".ancien";
                for (int i = 0; i < 10 && File.Exists(ancien); i++)
                {
                    try { File.Delete(ancien); }
                    catch { System.Threading.Thread.Sleep(300); }
                }
                foreach (var tmp in Directory.GetFiles(Path.GetDirectoryName(actuel), Path.GetFileNameWithoutExtension(actuel) + ".maj-*.tmp"))
                    try { File.Delete(tmp); } catch { }
            }
            catch { }
        }
    }
}
