using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using RsolveConvertir.Infra;

namespace RsolveConvertir.Core
{
    /// <summary>Client de Rsolve Convertir Serveur (sur Rsolve Lab).</summary>
    public class Lab
    {
        public static readonly Lab Instance = new Lab();

        Dictionary<string, List<string>> _matrice = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        readonly object _verrou = new object();

        public bool Configure => !string.IsNullOrWhiteSpace(Reglages.LabAdresse) && !string.IsNullOrWhiteSpace(Reglages.LabCle);
        public bool Joignable { get; private set; }
        public string Etat { get; private set; } = "Rsolve Lab non configuré";
        public string Version { get; private set; } = "";
        public bool OcrDisponible { get; private set; }

        public event Action Change;

        /// <summary>Teste la connexion et récupère la liste des conversions possibles. Renvoie un message d'erreur ou null.</summary>
        public string Actualiser()
        {
            if (!Configure)
            {
                Mettre(false, "Rsolve Lab non configuré", null);
                return "Adresse ou clé du lab manquante (Réglages).";
            }
            try
            {
                var ping = Json.Lire(Encoding.UTF8.GetString(Requete("GET", "/api/ping", null, null, null, null, CancellationToken.None, false, out _)));
                if (Json.Str(ping, "service") != "rsolve-convertir") throw new ErreurRsolve("Ce serveur n'est pas Rsolve Convertir Serveur.");
                Version = Json.Str(ping, "version");
                var brut = Json.Lire(Encoding.UTF8.GetString(Requete("GET", "/api/formats", null, null, null, null, CancellationToken.None, true, out _)));
                var matrice = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                if (brut is Dictionary<string, object> d)
                    foreach (var kv in d)
                        matrice[kv.Key] = (kv.Value as object[] ?? new object[0]).Select(o => o.ToString()).ToList();
                try
                {
                    var sante = Json.Lire(Encoding.UTF8.GetString(Requete("GET", "/api/sante", null, null, null, null, CancellationToken.None, true, out _)));
                    OcrDisponible = Json.Get(Json.Get(sante, "moteurs"), "ocr") is bool o && o;
                }
                catch { OcrDisponible = false; }
                Mettre(true, "Rsolve Lab connecté", matrice);
                return null;
            }
            catch (Exception ex)
            {
                var msg = ex is ErreurRsolve ? ex.Message : "Rsolve Lab injoignable.";
                Mettre(false, ex is ErreurRsolve && msg.Contains("Clé") ? "Rsolve Lab : clé refusée" : "Rsolve Lab injoignable", null);
                return msg;
            }
        }

        void Mettre(bool joignable, string etat, Dictionary<string, List<string>> matrice)
        {
            lock (_verrou)
            {
                Joignable = joignable;
                Etat = etat;
                _matrice = matrice ?? new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            }
            try { Change?.Invoke(); } catch { }
        }

        public List<string> Sorties(string ext)
        {
            lock (_verrou)
                return Joignable && _matrice.TryGetValue(Formats.Normaliser(ext), out var l) ? new List<string>(l) : new List<string>();
        }

        public bool Peut(string ext, string vers) => Sorties(ext).Contains(Formats.Normaliser(vers));

        public bool GereFamille(Famille f)
        {
            lock (_verrou) return Joignable && _matrice.Keys.Any(k => Formats.FamilleDe(k) == f);
        }

        // ---------------------------------------------------------------- envoi d'un fichier

        /// <summary>Envoie le fichier à l'API et enregistre la réponse dans tmp. Renvoie le résultat.</summary>
        public ResultatLocal Envoyer(string route, string src, Dictionary<string, string> parametres, string tmp,
            IProgress<double> progression, CancellationToken annulation)
        {
            var p = new Dictionary<string, string>(parametres ?? new Dictionary<string, string>()) { ["nom"] = Path.GetFileName(src) };
            var corps = Requete("POST", route, p, src, tmp, progression, annulation, true, out var entetes);
            var fichier = Encoding.UTF8.GetString(corps); // chemin du fichier reçu
            var note = entetes.TryGetValue("X-Rsolve-Note", out var n) ? Uri.UnescapeDataString(n) : "";
            var atteint = !entetes.TryGetValue("X-Rsolve-Objectif-Atteint", out var a) || a == "oui";
            return new ResultatLocal(fichier, note, atteint);
        }

        /// <summary>
        /// Requête vers le lab. L'adresse est vérifiée (privée) juste avant chaque envoi ; en HTTP, la connexion
        /// se fait directement vers l'adresse IP vérifiée (un nom ne peut pas être redirigé ailleurs entre-temps).
        /// Pour un envoi de fichier, renvoie le chemin du fichier reçu (en UTF-8).
        /// </summary>
        byte[] Requete(string methode, string route, Dictionary<string, string> parametres, string fichier, string tmp,
            IProgress<double> progression, CancellationToken annulation, bool avecCle, out Dictionary<string, string> entetes)
        {
            entetes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var refus = ReseauPrive.Verifier(Reglages.LabAdresse, out var uri, out var ip);
            if (refus != null) throw new ErreurRsolve(refus);

            var requete = route;
            if (parametres != null && parametres.Count > 0)
                requete += "?" + string.Join("&", parametres.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value ?? "")));
            var cible = new UriBuilder(uri)
            {
                Path = uri.AbsolutePath.TrimEnd('/') + route,
                Query = requete.Contains("?") ? requete.Substring(requete.IndexOf('?') + 1) : "",
            };
            var hoteOrigine = uri.IsDefaultPort ? uri.Host : uri.Host + ":" + uri.Port;
            if (uri.Scheme == "http" && ip != null)
                cible.Host = ip.AddressFamily == AddressFamily.InterNetworkV6 ? "[" + ip + "]" : ip.ToString();

            Reseau.Init();
            var req = (HttpWebRequest)WebRequest.Create(cible.Uri);
            req.Method = methode;
            req.Host = hoteOrigine;
            req.UserAgent = "RsolveConvertir/" + MiseAJour.Actuelle;
            req.AllowAutoRedirect = false; // jamais de redirection vers une autre adresse
            req.Proxy = null;              // directement sur le réseau local, jamais via un proxy
            req.Timeout = fichier == null ? 10000 : Timeout.Infinite;
            req.ReadWriteTimeout = fichier == null ? 15000 : 4 * 3600 * 1000;
            if (avecCle) req.Headers["X-Api-Key"] = Reglages.LabCle;

            using (annulation.Register(() => { try { req.Abort(); } catch { } }))
            {
                try
                {
                    if (fichier != null)
                    {
                        var taille = new FileInfo(fichier).Length;
                        req.ContentType = "application/octet-stream";
                        req.ContentLength = taille;
                        req.AllowWriteStreamBuffering = false;
                        req.SendChunked = false;
                        using (var corps = req.GetRequestStream())
                        using (var f = File.OpenRead(fichier))
                        {
                            var tampon = new byte[1 << 16];
                            long envoye = 0;
                            int n;
                            while ((n = f.Read(tampon, 0, tampon.Length)) > 0)
                            {
                                annulation.ThrowIfCancellationRequested();
                                corps.Write(tampon, 0, n);
                                envoye += n;
                                progression?.Report(taille > 0 ? envoye * 40.0 / taille : 0); // envoi : 0 à 40 %
                            }
                        }
                    }
                    using (var rep = (HttpWebResponse)req.GetResponse())
                    {
                        foreach (string cle in rep.Headers.AllKeys) entetes[cle] = rep.Headers[cle];
                        if (fichier == null)
                        {
                            using (var s = rep.GetResponseStream())
                            using (var ms = new MemoryStream())
                            {
                                s.CopyTo(ms);
                                return ms.ToArray();
                            }
                        }
                        progression?.Report(80);
                        var ext = ExtensionReponse(rep.Headers["Content-Disposition"]) ?? "bin";
                        var sortie = Path.Combine(tmp, "lab-resultat." + ext);
                        using (var s = rep.GetResponseStream())
                        using (var f = File.Create(sortie))
                            s.CopyTo(f);
                        progression?.Report(100);
                        return Encoding.UTF8.GetBytes(sortie);
                    }
                }
                catch (WebException ex) when (annulation.IsCancellationRequested)
                {
                    throw new OperationCanceledException("Annulé", ex);
                }
                catch (WebException ex)
                {
                    if (ex.Response is HttpWebResponse r)
                    {
                        string message = null;
                        try
                        {
                            using (var s = r.GetResponseStream())
                            using (var lecteur = new StreamReader(s, Encoding.UTF8))
                                message = Json.Str(Json.Lire(lecteur.ReadToEnd()), "erreur");
                        }
                        catch { }
                        if ((int)r.StatusCode == 401) message = "Clé API refusée par Rsolve Lab (Réglages).";
                        throw new ErreurRsolve(string.IsNullOrEmpty(message) ? "Rsolve Lab a répondu : erreur " + (int)r.StatusCode : message, ex);
                    }
                    throw new ErreurRsolve("Rsolve Lab injoignable (" + ex.Status + "). Vérifie que le lab est allumé et que Tailscale est connecté.", ex);
                }
            }
        }

        public static string ExtensionReponse(string disposition)
        {
            if (string.IsNullOrEmpty(disposition)) return null;
            var m = Regex.Match(disposition, @"filename\*=utf-8''([^;]+)", RegexOptions.IgnoreCase);
            var nom = m.Success ? Uri.UnescapeDataString(m.Groups[1].Value) : Regex.Match(disposition, "filename=\"?([^\";]+)").Groups[1].Value;
            var ext = Formats.Normaliser(Path.GetExtension(nom));
            return Regex.IsMatch(ext, "^[a-z0-9]{1,5}$") ? ext : null;
        }
    }
}
