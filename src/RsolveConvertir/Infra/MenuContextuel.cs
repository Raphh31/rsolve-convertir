using System;
using System.Diagnostics;
using Microsoft.Win32;

namespace RsolveConvertir.Infra
{
    /// <summary>
    /// « Convertir avec Rsolve » dans le clic droit de l'Explorateur. Désactivé par défaut, réglable dans l'appli.
    /// Écrit seulement dans la partie du registre de l'utilisateur (pas besoin des droits admin).
    /// Sur Windows 11, l'entrée est dans « Afficher plus d'options ».
    /// </summary>
    public static class MenuContextuel
    {
        const string Cle = @"Software\Classes\*\shell\RsolveConvertir";

        static string Exe => Process.GetCurrentProcess().MainModule.FileName;

        static string Commande => "\"" + Exe + "\" \"%1\"";

        public static bool Actif
        {
            get
            {
                try { using (var k = Registry.CurrentUser.OpenSubKey(Cle)) return k != null; }
                catch { return false; }
            }
        }

        public static void Activer(bool actif)
        {
            if (!actif)
            {
                try { Registry.CurrentUser.DeleteSubKeyTree(Cle, false); } catch { }
                return;
            }
            using (var k = Registry.CurrentUser.CreateSubKey(Cle))
            {
                k.SetValue("MUIVerb", "Convertir avec Rsolve");
                k.SetValue("Icon", Exe + ",0");
                using (var c = k.CreateSubKey("command")) c.SetValue("", Commande);
            }
        }

        /// <summary>Au lancement : si l'exe a changé de place (ou de version), l'entrée pointe vers le bon fichier.</summary>
        public static void Reparer()
        {
            try
            {
                if (!Actif) return;
                using (var c = Registry.CurrentUser.OpenSubKey(Cle + @"\command"))
                    if (string.Equals(c?.GetValue("") as string, Commande, StringComparison.OrdinalIgnoreCase)) return;
                Activer(true);
            }
            catch { }
        }
    }
}
