using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace RsolveConvertir.Core
{
    /// <summary>
    /// Garde-fou : les fichiers ne partent que vers une adresse privée (réseau local, Tailscale).
    /// Une adresse publique d'Internet est refusée, sans option pour forcer.
    /// </summary>
    public static class ReseauPrive
    {
        public static bool EstPrivee(IPAddress ip)
        {
            if (ip == null) return false;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (IPAddress.IsLoopback(ip)) return true;
            var o = ip.GetAddressBytes();
            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                return o[0] == 10                                   // 10.0.0.0/8
                    || (o[0] == 172 && o[1] >= 16 && o[1] <= 31)    // 172.16.0.0/12
                    || (o[0] == 192 && o[1] == 168)                 // 192.168.0.0/16
                    || (o[0] == 100 && o[1] >= 64 && o[1] <= 127)   // 100.64.0.0/10 : Tailscale
                    || (o[0] == 169 && o[1] == 254);                // lien local
            }
            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                return (o[0] & 0xFE) == 0xFC                        // fc00::/7 : adresses locales (Tailscale fd7a:…)
                    || ip.IsIPv6LinkLocal;
            }
            return false;
        }

        /// <summary>Vérifie une adresse web (http/https). Renvoie un message d'erreur, ou null si elle est privée.</summary>
        public static string Verifier(string url, out Uri uri, out IPAddress ipVerifiee)
        {
            uri = null;
            ipVerifiee = null;
            if (string.IsNullOrWhiteSpace(url)) return "Adresse vide.";
            if (!url.Contains("://")) url = "http://" + url;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
                return "Adresse invalide (exemple : http://192.168.1.50:8790).";
            if (!string.IsNullOrEmpty(uri.UserInfo)) return "Pas d'identifiant dans l'adresse.";
            return VerifierHote(uri.DnsSafeHost, out ipVerifiee);
        }

        public static string VerifierHote(string hote, out IPAddress ipVerifiee)
        {
            ipVerifiee = null;
            IPAddress[] ips;
            try
            {
                ips = IPAddress.TryParse(hote, out var lit) ? new[] { lit } : Dns.GetHostAddresses(hote);
            }
            catch
            {
                return "Nom « " + hote + " » introuvable : vérifie l'adresse, ou que Tailscale est connecté.";
            }
            if (ips.Length == 0) return "Nom « " + hote + " » introuvable.";
            var publique = ips.FirstOrDefault(i => !EstPrivee(i));
            if (publique != null)
                return "« " + hote + " » pointe vers une adresse d'Internet (" + publique + "). Rsolve Convertir n'envoie des fichiers qu'à ton réseau local ou à Tailscale.";
            ipVerifiee = ips.FirstOrDefault(i => i.AddressFamily == AddressFamily.InterNetwork) ?? ips[0];
            return null;
        }

        /// <summary>Chemin réseau \\serveur\partage : le serveur doit aussi être privé.</summary>
        public static string VerifierChemin(string chemin)
        {
            if (string.IsNullOrWhiteSpace(chemin)) return "Dossier vide.";
            if (!chemin.StartsWith(@"\\")) return null; // disque local ou lecteur réseau déjà monté
            var hote = chemin.TrimStart('\\').Split('\\')[0];
            if (hote == "?" || hote == ".") return "Chemin réseau non pris en charge.";
            return VerifierHote(hote, out _);
        }
    }
}
