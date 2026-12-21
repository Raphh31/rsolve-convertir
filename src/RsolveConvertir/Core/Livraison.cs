using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using RsolveConvertir.Infra;

namespace RsolveConvertir.Core
{
    /// <summary>Range le résultat : à côté de l'original, dans un dossier, sur le partage du lab, ou dans Paperless.</summary>
    public static class Livraison
    {
        /// <summary>Dossier où écrire. L'original n'est jamais touché : le résultat a toujours un nom à lui.</summary>
        public static string Dossier(string source, Demande d)
        {
            string dossier;
            switch (d.Destination)
            {
                case Destination.Dossier:
                    dossier = d.DossierChoisi;
                    break;
                case Destination.Samba:
                    dossier = Reglages.SambaDossier;
                    if (string.IsNullOrWhiteSpace(dossier)) throw new ErreurRsolve("Aucun partage du lab configuré (Réglages).");
                    var refus = ReseauPrive.VerifierChemin(dossier);
                    if (refus != null) throw new ErreurRsolve(refus);
                    break;
                default:
                    dossier = Path.GetDirectoryName(Path.GetFullPath(source));
                    break;
            }
            if (string.IsNullOrWhiteSpace(dossier)) throw new ErreurRsolve("Choisis un dossier de destination.");
            try
            {
                Directory.CreateDirectory(dossier);
                var test = Path.Combine(dossier, ".rsolve-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(test, "");
                File.Delete(test);
                return dossier;
            }
            catch when (d.Destination == Destination.ACote)
            {
                // Dossier de l'original en lecture seule (clé protégée, CD…) : Documents\Rsolve Convertir
                var repli = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Rsolve Convertir");
                Directory.CreateDirectory(repli);
                return repli;
            }
            catch (Exception ex)
            {
                throw new ErreurRsolve("Impossible d'écrire dans « " + dossier + " ».", ex);
            }
        }

        public static string Suffixe(TypeAction action, string ext = "")
        {
            switch (action)
            {
                case TypeAction.Compresser: return " (compressé)";
                case TypeAction.Nettoyer: return " (nettoyé)";
                case TypeAction.Filigrane: return " (filigrane)";
                case TypeAction.Caviarder: return " (caviardé)";
                case TypeAction.Ocr: return ext == "pdf" ? " (cherchable)" : " (texte)";
                default: return "";
            }
        }

        /// <summary>Déplace le fichier produit vers sa place finale et renvoie son chemin.</summary>
        public static string Ranger(string produit, string source, Demande d)
        {
            var dossier = Dossier(source, d);
            var ext = Formats.Ext(produit);
            var nom = Path.GetFileNameWithoutExtension(source) + Suffixe(d.Action, ext);
            var dest = AppPaths.CheminLibre(dossier, nom, ext);
            if (File.Exists(source) && string.Equals(Path.GetFullPath(dest), Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase))
                dest = AppPaths.CheminLibre(dossier, nom + " (1)", ext);
            DeplacerOuCopier(produit, dest);
            return dest;
        }

        public static string RangerDossier(string dossierProduit, string source, Demande d, string suffixe)
        {
            var parent = Dossier(source, d);
            var dest = AppPaths.DossierLibre(parent, Path.GetFileNameWithoutExtension(source) + suffixe);
            try { Directory.Move(dossierProduit, dest); }
            catch
            {
                Directory.CreateDirectory(dest);
                foreach (var f in Directory.GetFiles(dossierProduit)) File.Copy(f, Path.Combine(dest, Path.GetFileName(f)));
            }
            return dest;
        }

        public static void DeplacerOuCopier(string de, string vers)
        {
            try { File.Move(de, vers); }
            catch { File.Copy(de, vers, false); }
        }

        // ---------------------------------------------------------------- Paperless-ngx

        /// <summary>Envoie le document à Paperless-ngx, qui l'archive et le classe.</summary>
        public static void EnvoyerPaperless(string fichier, string titre, CancellationToken annulation)
        {
            var refus = ReseauPrive.Verifier(Reglages.PaperlessAdresse, out var uri, out _);
            if (refus != null) throw new ErreurRsolve("Paperless : " + refus);
            var jeton = Reglages.PaperlessJeton;
            if (string.IsNullOrEmpty(jeton)) throw new ErreurRsolve("Jeton Paperless manquant (Réglages).");

            var frontiere = "rsolve" + Guid.NewGuid().ToString("N");
            var nom = Path.GetFileName(fichier).Replace("\"", "");
            var debut = Encoding.UTF8.GetBytes(
                "--" + frontiere + "\r\nContent-Disposition: form-data; name=\"title\"\r\n\r\n" + titre + "\r\n" +
                "--" + frontiere + "\r\nContent-Disposition: form-data; name=\"document\"; filename=\"" + nom + "\"\r\n" +
                "Content-Type: application/octet-stream\r\n\r\n");
            var fin = Encoding.UTF8.GetBytes("\r\n--" + frontiere + "--\r\n");

            Reseau.Init();
            var req = (HttpWebRequest)WebRequest.Create(new Uri(uri, uri.AbsolutePath.TrimEnd('/') + "/api/documents/post_document/"));
            req.Method = "POST";
            req.ContentType = "multipart/form-data; boundary=" + frontiere;
            req.Headers["Authorization"] = "Token " + jeton;
            req.AllowAutoRedirect = false;
            req.Proxy = null;
            req.Timeout = Timeout.Infinite;
            req.ReadWriteTimeout = 3600 * 1000;
            req.AllowWriteStreamBuffering = false;
            req.ContentLength = debut.Length + new FileInfo(fichier).Length + fin.Length;
            using (annulation.Register(() => { try { req.Abort(); } catch { } }))
            {
                try
                {
                    using (var corps = req.GetRequestStream())
                    {
                        corps.Write(debut, 0, debut.Length);
                        using (var f = File.OpenRead(fichier)) f.CopyTo(corps);
                        corps.Write(fin, 0, fin.Length);
                    }
                    using (req.GetResponse()) { }
                }
                catch (WebException ex) when (ex.Response is HttpWebResponse r)
                {
                    if ((int)r.StatusCode == 401 || (int)r.StatusCode == 403) throw new ErreurRsolve("Paperless a refusé le jeton (Réglages).", ex);
                    throw new ErreurRsolve("Paperless a répondu : erreur " + (int)r.StatusCode, ex);
                }
                catch (WebException ex)
                {
                    throw new ErreurRsolve("Paperless injoignable (" + ex.Status + ").", ex);
                }
            }
        }

        public static string TesterPaperless()
        {
            try
            {
                var refus = ReseauPrive.Verifier(Reglages.PaperlessAdresse, out var uri, out _);
                if (refus != null) return refus;
                Reseau.Init();
                var req = (HttpWebRequest)WebRequest.Create(new Uri(uri, uri.AbsolutePath.TrimEnd('/') + "/api/documents/?page_size=1"));
                req.Headers["Authorization"] = "Token " + Reglages.PaperlessJeton;
                req.AllowAutoRedirect = false;
                req.Proxy = null;
                req.Timeout = 8000;
                using (req.GetResponse()) { }
                return null;
            }
            catch (WebException ex) when (ex.Response is HttpWebResponse r)
            {
                return (int)r.StatusCode == 401 || (int)r.StatusCode == 403 ? "Jeton refusé par Paperless." : "Paperless a répondu : erreur " + (int)r.StatusCode;
            }
            catch (Exception ex)
            {
                return "Paperless injoignable : " + ex.Message;
            }
        }
    }
}
