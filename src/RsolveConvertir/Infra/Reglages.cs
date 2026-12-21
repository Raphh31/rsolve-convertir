using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;

namespace RsolveConvertir.Infra
{
    public enum ModeLab { PcDabord, LabDabord, PcUniquement }

    /// <summary>Réglages de l'appli, dans %LOCALAPPDATA%\Rsolve\Convertir\reglages.json.</summary>
    public static class Reglages
    {
        static Dictionary<string, string> _valeurs;
        static readonly object Verrou = new object();

        static string Fichier => Path.Combine(AppPaths.Donnees, "reglages.json");

        static Dictionary<string, string> Valeurs
        {
            get
            {
                if (_valeurs != null) return _valeurs;
                _valeurs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    if (File.Exists(Fichier) && Json.Lire(File.ReadAllText(Fichier)) is Dictionary<string, object> d)
                        foreach (var kv in d) _valeurs[kv.Key] = kv.Value?.ToString() ?? "";
                }
                catch { }
                return _valeurs;
            }
        }

        public static string Lire(string cle, string defaut = "")
        {
            lock (Verrou) return Valeurs.TryGetValue(cle, out var v) ? v : defaut;
        }

        public static bool LireBool(string cle, bool defaut) => Lire(cle, defaut ? "1" : "0") == "1";

        public static void Ecrire(string cle, string valeur)
        {
            lock (Verrou)
            {
                Valeurs[cle] = valeur ?? "";
                try
                {
                    var tmp = Fichier + ".tmp";
                    File.WriteAllText(tmp, Json.Ecrire(Valeurs.ToDictionary(k => k.Key, k => (object)k.Value)));
                    if (File.Exists(Fichier)) File.Delete(Fichier);
                    File.Move(tmp, Fichier);
                }
                catch { }
            }
        }

        public static void EcrireBool(string cle, bool v) => Ecrire(cle, v ? "1" : "0");

        // ---- Rsolve Lab
        public static string LabAdresse { get => Lire("lab.adresse"); set => Ecrire("lab.adresse", (value ?? "").Trim().TrimEnd('/')); }
        public static string LabCle { get => Coffre.Lire(Lire("lab.cle")); set => Ecrire("lab.cle", Coffre.Proteger(value)); }

        public static ModeLab Mode
        {
            get => Enum.TryParse(Lire("lab.mode", "PcDabord"), out ModeLab m) ? m : ModeLab.PcDabord;
            set => Ecrire("lab.mode", value.ToString());
        }

        // ---- Destinations
        public static string SambaDossier { get => Lire("samba.dossier"); set => Ecrire("samba.dossier", (value ?? "").Trim()); }
        public static string PaperlessAdresse { get => Lire("paperless.adresse"); set => Ecrire("paperless.adresse", (value ?? "").Trim().TrimEnd('/')); }
        public static string PaperlessJeton { get => Coffre.Lire(Lire("paperless.jeton")); set => Ecrire("paperless.jeton", Coffre.Proteger(value)); }

        // ---- Divers
        public static bool Historique { get => LireBool("historique", true); set => EcrireBool("historique", value); }
        public static bool NettoyerParDefaut { get => LireBool("nettoyer", true); set => EcrireBool("nettoyer", value); }
    }

    /// <summary>Lancement avec Windows (clé Run de l'utilisateur, sans droits admin).</summary>
    public static class Demarrage
    {
        const string Cle = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Nom = "Rsolve Convertir";

        public static bool Actif
        {
            get
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(Cle))
                        return k?.GetValue(Nom) is string s && s.IndexOf(Exe, StringComparison.OrdinalIgnoreCase) >= 0;
                }
                catch { return false; }
            }
            set
            {
                try
                {
                    using (var k = Registry.CurrentUser.CreateSubKey(Cle))
                    {
                        if (value) k.SetValue(Nom, Proc.Proteger(Exe) + " --discret");
                        else k.DeleteValue(Nom, false);
                    }
                }
                catch { }
            }
        }

        static string Exe => System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
    }

    /// <summary>Une seule fenêtre ouverte : un second lancement réveille la première et lui passe ses fichiers.</summary>
    public static class Fenetres
    {
        static string DossierEntrees => Path.Combine(AppPaths.Donnees, "entrees");

        /// <summary>Fichiers reçus du clic droit : déposés pour la fenêtre ouverte.</summary>
        public static void EnvoyerFichiers(IEnumerable<string> fichiers)
        {
            var liste = fichiers.ToList();
            if (liste.Count == 0) return;
            try
            {
                Directory.CreateDirectory(DossierEntrees);
                File.WriteAllLines(Path.Combine(DossierEntrees, Guid.NewGuid().ToString("N") + ".txt"), liste);
            }
            catch { }
        }

        public static List<string> RecupererFichiers()
        {
            var res = new List<string>();
            try
            {
                if (!Directory.Exists(DossierEntrees)) return res;
                foreach (var f in Directory.GetFiles(DossierEntrees, "*.txt"))
                {
                    try
                    {
                        res.AddRange(File.ReadAllLines(f).Where(l => File.Exists(l) || Directory.Exists(l)));
                        File.Delete(f);
                    }
                    catch { }
                }
            }
            catch { }
            return res.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        const string NomSignal = @"Local\Rsolve.Convertir.Afficher";
        static EventWaitHandle _signal;

        public static void ActiverInstanceExistante()
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(NomSignal, out var e)) { e.Set(); e.Dispose(); }
            }
            catch { }
        }

        /// <summary>Appelle « afficher » à chaque nouveau lancement de l'exe.</summary>
        public static void Ecouter(Action afficher)
        {
            _signal = new EventWaitHandle(false, EventResetMode.AutoReset, NomSignal);
            var t = new Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        _signal.WaitOne();
                        afficher();
                    }
                    catch { return; }
                }
            }) { IsBackground = true, Name = "Rsolve.Signal" };
            t.Start();
        }
    }
}
