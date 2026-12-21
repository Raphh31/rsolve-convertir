using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace RsolveConvertir.Infra
{
    /// <summary>Base pour les objets affichés qui changent pendant l'exécution.</summary>
    public abstract class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(name);
            return true;
        }

        protected void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>Dossiers de l'appli, tous dans le profil de l'utilisateur.</summary>
    public static class AppPaths
    {
        public static string Donnees
        {
            get
            {
                var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rsolve", "Convertir");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        public static string Temporaires
        {
            get
            {
                var d = Path.Combine(Donnees, "temp");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        /// <summary>Dossier de travail neuf au nom imprévisible, à effacer après usage.</summary>
        public static string NouveauDossierTemp()
        {
            var d = Path.Combine(Temporaires, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(d);
            return d;
        }

        public static void Supprimer(string dossier)
        {
            try { if (!string.IsNullOrEmpty(dossier) && Directory.Exists(dossier)) Directory.Delete(dossier, true); } catch { }
        }

        /// <summary>Au lancement : efface les restes d'une conversion interrompue.</summary>
        public static void NettoyerTemporaires()
        {
            try
            {
                foreach (var d in Directory.GetDirectories(Temporaires))
                    Supprimer(d);
                foreach (var f in Directory.GetFiles(Temporaires))
                    try { File.Delete(f); } catch { }
            }
            catch { }
        }

        /// <summary>Chemin libre : « photo.jpg », sinon « photo (2).jpg », « photo (3).jpg »…</summary>
        public static string CheminLibre(string dossier, string nomSansExt, string ext)
        {
            ext = (ext ?? "").TrimStart('.');
            var baseNom = NomSur(nomSansExt);
            var chemin = Path.Combine(dossier, baseNom + "." + ext);
            for (int i = 2; File.Exists(chemin) || Directory.Exists(chemin); i++)
                chemin = Path.Combine(dossier, baseNom + " (" + i + ")." + ext);
            return chemin;
        }

        public static string DossierLibre(string parent, string nom)
        {
            var baseNom = NomSur(nom);
            var chemin = Path.Combine(parent, baseNom);
            for (int i = 2; File.Exists(chemin) || Directory.Exists(chemin); i++)
                chemin = Path.Combine(parent, baseNom + " (" + i + ")");
            return chemin;
        }

        public static string NomSur(string s)
        {
            s = s ?? "fichier";
            foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            s = s.Trim().TrimEnd('.');
            return s.Length == 0 ? "fichier" : (s.Length > 150 ? s.Substring(0, 150) : s);
        }
    }

    /// <summary>Journal d'erreurs local (jamais envoyé nulle part).</summary>
    public static class Journal
    {
        static readonly object Verrou = new object();

        public static void Erreur(string contexte, Exception ex)
        {
            try
            {
                lock (Verrou)
                    File.AppendAllText(Path.Combine(AppPaths.Donnees, "erreurs.log"),
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + contexte + " : " + ex + Environment.NewLine + Environment.NewLine);
            }
            catch { }
        }
    }

    public static class Format
    {
        static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        public static string Taille(long octets)
        {
            if (octets < 0) return "";
            string[] unites = { "o", "Ko", "Mo", "Go", "To" };
            double v = octets;
            int i = 0;
            while (v >= 1024 && i < unites.Length - 1) { v /= 1024; i++; }
            return v.ToString(i <= 1 ? "0" : "0.#", Fr) + " " + unites[i];
        }

        public static string Duree(TimeSpan t)
            => t.TotalSeconds < 60 ? ((int)Math.Max(1, t.TotalSeconds)) + " s" : ((int)t.TotalMinutes) + " min " + t.Seconds.ToString("00") + " s";

        public static bool LireNombre(string texte, out double valeur)
            => double.TryParse((texte ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out valeur);

        /// <summary>Nombre pour les outils (point décimal).</summary>
        public static string Nombre(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

        /// <summary>Nombre à afficher (virgule décimale).</summary>
        public static string NombreFr(double v) => v.ToString("0.##", Fr);
    }

    public static class Json
    {
        static readonly JavaScriptSerializer Serialiseur = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 256 };

        public static object Lire(string texte) => Serialiseur.DeserializeObject(texte);

        public static string Ecrire(object o) => Serialiseur.Serialize(o);

        public static object Get(object noeud, string cle)
            => noeud is Dictionary<string, object> d && d.TryGetValue(cle, out var v) ? v : null;

        public static string Str(object noeud, string cle) => Get(noeud, cle)?.ToString() ?? "";

        public static object[] Arr(object noeud, string cle) => Get(noeud, cle) as object[] ?? new object[0];
    }

    public static class Reseau
    {
        public static void Init()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)12288; } catch { } // TLS 1.3
        }
    }

    public class ResultatProcessus
    {
        public int Code;
        public string Sortie = "";
        public bool Annule;
    }

    /// <summary>Lancement d'outils (ffmpeg…) sans fenêtre, arguments protégés, annulable.</summary>
    public static class Proc
    {
        public static ResultatProcessus Lancer(string exe, IEnumerable<string> args, CancellationToken annulation,
            Action<string> ligne = null, int delaiMs = 4 * 3600 * 1000, string dossier = null)
        {
            var psi = new ProcessStartInfo(exe, string.Join(" ", args.Select(Proteger)))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = dossier ?? Path.GetDirectoryName(exe),
            };
            var sb = new StringBuilder();
            using (var p = new Process { StartInfo = psi })
            {
                DataReceivedEventHandler recu = (s, e) =>
                {
                    if (e.Data == null) return;
                    lock (sb)
                    {
                        if (sb.Length < 200000) sb.AppendLine(e.Data);
                    }
                    try { ligne?.Invoke(e.Data); } catch { }
                };
                p.OutputDataReceived += recu;
                p.ErrorDataReceived += recu;
                p.Start();
                try { p.StandardInput.Close(); } catch { }
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                var debut = Environment.TickCount;
                while (!p.WaitForExit(200))
                {
                    if (annulation.IsCancellationRequested || Environment.TickCount - debut > delaiMs)
                    {
                        try { p.Kill(); } catch { }
                        p.WaitForExit(5000);
                        return new ResultatProcessus { Code = -1, Sortie = sb.ToString(), Annule = true };
                    }
                }
                p.WaitForExit();
                return new ResultatProcessus { Code = p.ExitCode, Sortie = sb.ToString() };
            }
        }

        /// <summary>Protège un argument pour la ligne de commande Windows (règles de CommandLineToArgvW).</summary>
        public static string Proteger(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return "\"\"";
            if (arg.IndexOfAny(new[] { ' ', '\t', '"', '\n', '\v' }) < 0) return arg;
            var sb = new StringBuilder("\"");
            int barres = 0;
            foreach (var c in arg)
            {
                if (c == '\\') { barres++; continue; }
                if (c == '"') { sb.Append('\\', barres * 2 + 1); sb.Append('"'); barres = 0; continue; }
                sb.Append('\\', barres);
                barres = 0;
                sb.Append(c);
            }
            sb.Append('\\', barres * 2);
            sb.Append('"');
            return sb.ToString();
        }

        public static void Ouvrir(string cible)
        {
            try { Process.Start(new ProcessStartInfo(cible) { UseShellExecute = true }); } catch { }
        }

        public static void MontrerDansExplorateur(string fichier)
        {
            try { Process.Start("explorer.exe", "/select," + Proteger(fichier)); } catch { }
        }
    }

    public static class Empreinte
    {
        public static string Sha256(string chemin)
        {
            using (var sha = SHA256.Create())
            using (var f = new FileStream(chemin, FileMode.Open, FileAccess.Read, FileShare.Read))
                return string.Concat(sha.ComputeHash(f).Select(b => b.ToString("x2")));
        }
    }

    /// <summary>Secrets (clé API, jeton Paperless) chiffrés pour la session Windows de l'utilisateur.</summary>
    public static class Coffre
    {
        static readonly byte[] Sel = Encoding.UTF8.GetBytes("Rsolve.Convertir.v1");

        public static string Proteger(string secret)
        {
            if (string.IsNullOrEmpty(secret)) return "";
            var octets = ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), Sel, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(octets);
        }

        public static string Lire(string protege)
        {
            if (string.IsNullOrEmpty(protege)) return "";
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protege), Sel, DataProtectionScope.CurrentUser)); }
            catch { return ""; }
        }
    }
}
