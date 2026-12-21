using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using RsolveConvertir.Core;
using RsolveConvertir.Infra;

namespace RsolveConvertir.Local
{
    /// <summary>
    /// Vidéo et son avec ffmpeg. ffmpeg n'est pas dans l'exe (100 Mo) : il est téléchargé une fois depuis
    /// les builds publiés sur GitHub (FFmpeg-Builds, anciennement BtbN/FFmpeg-Builds), empreinte SHA-256 vérifiée.
    /// </summary>
    public static class Media
    {
        const string Depot = "FFmpeg-Builds/FFmpeg-Builds";
        static readonly string[] Prefixes =
        {
            "https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/",
            "https://github.com/BtbN/FFmpeg-Builds/releases/download/", // ancien nom du dépôt
        };

        static bool LienAttendu(string lien) => Prefixes.Any(p => lien.StartsWith(p, StringComparison.OrdinalIgnoreCase));
        static string Dossier => Path.Combine(AppPaths.Donnees, "ffmpeg");
        public static string Ffmpeg => Path.Combine(Dossier, "ffmpeg.exe");
        public static string Ffprobe => Path.Combine(Dossier, "ffprobe.exe");
        static string FichierEmpreintes => Path.Combine(Dossier, "empreintes.txt");
        static bool _verifie;
        static readonly object Verrou = new object();

        /// <summary>ffmpeg est là et n'a pas été modifié depuis son téléchargement.</summary>
        public static bool Disponible
        {
            get
            {
                lock (Verrou)
                {
                    if (_verifie) return true;
                    try
                    {
                        if (!File.Exists(Ffmpeg) || !File.Exists(Ffprobe) || !File.Exists(FichierEmpreintes)) return false;
                        var attendu = File.ReadAllLines(FichierEmpreintes);
                        _verifie = attendu.Length >= 2 && attendu[0] == Empreinte.Sha256(Ffmpeg) && attendu[1] == Empreinte.Sha256(Ffprobe);
                        return _verifie;
                    }
                    catch { return false; }
                }
            }
        }

        public static void Telecharger(IProgress<double> progression, CancellationToken annulation)
        {
            lock (Verrou)
            {
                if (_verifie && File.Exists(Ffmpeg)) return;
            }
            var tmp = AppPaths.NouveauDossierTemp();
            try
            {
                Reseau.Init();
                using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) })
                {
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("RsolveConvertir/" + MiseAJour.Actuelle);
                    var rel = Json.Lire(http.GetStringAsync("https://api.github.com/repos/" + Depot + "/releases/tags/latest").GetAwaiter().GetResult());
                    var assets = Json.Arr(rel, "assets");
                    var noms = assets.Select(a => Json.Str(a, "name")).ToList();
                    var choisi = ChoisirArchive(noms);
                    if (choisi == null) throw new ErreurRsolve("Aucune version Windows de ffmpeg trouvée pour l'instant, réessaie plus tard.");
                    var lienZip = Json.Str(assets.First(a => Json.Str(a, "name") == choisi), "browser_download_url");
                    var sommes = assets.FirstOrDefault(a => Json.Str(a, "name") == "checksums.sha256");
                    if (sommes == null) throw new ErreurRsolve("Empreinte de ffmpeg introuvable : téléchargement annulé par sécurité.");
                    var lienSommes = Json.Str(sommes, "browser_download_url");
                    if (!LienAttendu(lienZip) || !LienAttendu(lienSommes))
                        throw new ErreurRsolve("Adresse de téléchargement inattendue (" + lienZip + ") : téléchargement annulé.");

                    var attendu = http.GetStringAsync(lienSommes).GetAwaiter().GetResult()
                        .Split('\n').Select(l => l.Trim()).Where(l => l.EndsWith(choisi, StringComparison.Ordinal))
                        .Select(l => l.Split(' ')[0]).FirstOrDefault();
                    if (string.IsNullOrEmpty(attendu)) throw new ErreurRsolve("Empreinte de ffmpeg introuvable : téléchargement annulé par sécurité.");

                    var zip = Path.Combine(tmp, "ffmpeg.zip");
                    using (var rep = http.GetAsync(lienZip, HttpCompletionOption.ResponseHeadersRead, annulation).GetAwaiter().GetResult())
                    {
                        rep.EnsureSuccessStatusCode();
                        var total = rep.Content.Headers.ContentLength ?? 0;
                        using (var entree = rep.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                        using (var fichier = File.Create(zip))
                        {
                            var tampon = new byte[1 << 16];
                            long lu = 0;
                            int n;
                            while ((n = entree.Read(tampon, 0, tampon.Length)) > 0)
                            {
                                annulation.ThrowIfCancellationRequested();
                                fichier.Write(tampon, 0, n);
                                lu += n;
                                if (total > 0) progression?.Report(lu * 100.0 / total);
                            }
                        }
                    }
                    if (!string.Equals(attendu, Empreinte.Sha256(zip), StringComparison.OrdinalIgnoreCase))
                        throw new ErreurRsolve("Le fichier téléchargé ne correspond pas à l'empreinte publiée : ffmpeg n'a pas été installé.");

                    Directory.CreateDirectory(Dossier);
                    using (var archive = ZipFile.OpenRead(zip))
                    {
                        foreach (var nom in new[] { "ffmpeg.exe", "ffprobe.exe" })
                        {
                            var e = archive.Entries.FirstOrDefault(x => x.FullName.EndsWith("/bin/" + nom, StringComparison.OrdinalIgnoreCase));
                            if (e == null) throw new ErreurRsolve("Archive ffmpeg inattendue : " + nom + " absent.");
                            var dest = Path.Combine(Dossier, nom);
                            e.ExtractToFile(dest, true);
                        }
                    }
                    File.WriteAllLines(FichierEmpreintes, new[] { Empreinte.Sha256(Ffmpeg), Empreinte.Sha256(Ffprobe) });
                    lock (Verrou) _verifie = true;
                }
            }
            finally
            {
                AppPaths.Supprimer(tmp);
            }
        }

        /// <summary>Dernière version stable Windows 64 bits (« ffmpeg-n7.1-latest-win64-gpl-7.1.zip »), sinon la version de développement.</summary>
        public static string ChoisirArchive(IEnumerable<string> noms)
        {
            var stables = noms.Select(n => new { n, m = Regex.Match(n, @"^ffmpeg-n(\d+)\.(\d+)(?:\.\d+)?-latest-win64-gpl-\d+\.\d+\.zip$") })
                .Where(x => x.m.Success)
                .OrderByDescending(x => int.Parse(x.m.Groups[1].Value)).ThenByDescending(x => int.Parse(x.m.Groups[2].Value))
                .Select(x => x.n).FirstOrDefault();
            return stables ?? noms.FirstOrDefault(n => n == "ffmpeg-master-latest-win64-gpl.zip");
        }

        static void Exiger()
        {
            if (!Disponible) throw new ErreurRsolve("ffmpeg n'est pas encore installé (Réglages, ou lance une conversion vidéo pour le télécharger).");
        }

        // ---------------------------------------------------------------- informations

        public class Infos
        {
            public double Duree;
            public string Video = "";
            public string Audio = "";
        }

        public static Infos Analyser(string src, CancellationToken annulation)
        {
            Exiger();
            var r = Proc.Lancer(Ffprobe, new[] { "-v", "error", "-show_entries", "format=duration:stream=codec_type,codec_name", "-of", "json", src }, annulation, null, 60000);
            var info = new Infos();
            try
            {
                var j = Json.Lire(r.Sortie.Substring(Math.Max(0, r.Sortie.IndexOf('{'))));
                double.TryParse(Json.Str(Json.Get(j, "format"), "duration"), NumberStyles.Float, CultureInfo.InvariantCulture, out info.Duree);
                foreach (var s in Json.Arr(j, "streams"))
                {
                    if (Json.Str(s, "codec_type") == "video" && info.Video == "") info.Video = Json.Str(s, "codec_name");
                    if (Json.Str(s, "codec_type") == "audio" && info.Audio == "") info.Audio = Json.Str(s, "codec_name");
                }
            }
            catch { }
            if (info.Duree <= 0 && info.Video == "" && info.Audio == "") throw new ErreurRsolve("Vidéo ou son illisible.");
            return info;
        }

        // ---------------------------------------------------------------- lancement avec progression

        static void Lancer(List<string> args, double duree, IProgress<double> progression, CancellationToken annulation, double part = 1, double depart = 0)
        {
            var complets = new List<string> { "-hide_banner", "-nostdin", "-y", "-progress", "pipe:1", "-nostats" };
            complets.AddRange(args);
            var r = Proc.Lancer(Ffmpeg, complets, annulation, ligne =>
            {
                if (duree <= 0 || progression == null || !ligne.StartsWith("out_time_us=")) return;
                if (long.TryParse(ligne.Substring(12), out var us) && us > 0)
                    progression.Report(Math.Min(100, depart + part * us / 1e6 / duree * 100));
            });
            if (r.Annule) throw new OperationCanceledException();
            if (r.Code != 0)
            {
                var derniere = r.Sortie.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0 && !l.Contains("=")) ?? "erreur inconnue";
                throw new ErreurRsolve("ffmpeg a échoué : " + derniere);
            }
        }

        // ---------------------------------------------------------------- conversion

        public static ResultatLocal Convertir(string src, string vers, Demande d, string tmp, IProgress<double> progression, CancellationToken annulation)
        {
            var info = Analyser(src, annulation);
            var sortie = Path.Combine(tmp, "resultat." + vers);
            var args = new List<string>();
            if (d.Debut > 0) args.AddRange(new[] { "-ss", Format.Nombre(d.Debut.Value) });
            args.AddRange(new[] { "-i", src });
            if (d.Duree > 0) args.AddRange(new[] { "-t", Format.Nombre(d.Duree.Value) });
            if (d.Nettoyer) args.AddRange(new[] { "-map_metadata", "-1", "-map_chapters", "-1", "-fflags", "+bitexact" });
            var duree = d.Duree > 0 ? d.Duree.Value : Math.Max(0, info.Duree - (d.Debut ?? 0));
            var note = "";
            var h264 = new[] { "-c:v", "libx264", "-preset", "veryfast", "-crf", "23", "-pix_fmt", "yuv420p" };

            switch (vers)
            {
                case "mp4":
                case "mov":
                    if (info.Video == "") throw new ErreurRsolve("Ce fichier ne contient pas d'image vidéo.");
                    args.AddRange(new[] { "-map", "0:v:0", "-map", "0:a:0?" });
                    if (info.Video == "h264" && (info.Audio == "aac" || info.Audio == "mp3" || info.Audio == ""))
                    {
                        args.AddRange(new[] { "-c", "copy" });
                        note = "Vidéo recopiée sans perte (déjà en H.264)";
                    }
                    else
                    {
                        args.AddRange(h264);
                        args.AddRange(new[] { "-c:a", "aac", "-b:a", "160k" });
                    }
                    if (vers == "mp4") args.AddRange(new[] { "-movflags", "+faststart" });
                    break;
                case "mkv":
                    args.AddRange(new[] { "-map", "0:v:0?", "-map", "0:a?", "-c", "copy" });
                    break;
                case "webm":
                    args.AddRange(new[] { "-map", "0:v:0", "-map", "0:a:0?", "-c:v", "libvpx-vp9", "-crf", "33", "-b:v", "0", "-row-mt", "1",
                        "-deadline", "good", "-cpu-used", "4", "-c:a", "libopus", "-b:a", "128k" });
                    break;
                case "gif":
                    if (!(d.Duree > 0) && duree > 30)
                    {
                        args.AddRange(new[] { "-t", "30" });
                        duree = 30;
                        note = "GIF limité aux 30 premières secondes";
                    }
                    args.AddRange(new[] { "-an", "-vf", "fps=12,scale='min(480,iw)':-2:flags=lanczos,split[a][b];[a]palettegen=stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=4", "-loop", "0" });
                    break;
                default:
                    if (info.Audio == "") throw new ErreurRsolve("Ce fichier ne contient pas de son.");
                    args.AddRange(new[] { "-vn", "-map", "0:a:0" });
                    switch (vers)
                    {
                        case "mp3": args.AddRange(new[] { "-c:a", "libmp3lame", "-q:a", "2" }); break;
                        case "m4a": args.AddRange(new[] { "-c:a", "aac", "-b:a", "192k" }); break;
                        case "wav": args.AddRange(new[] { "-c:a", "pcm_s16le" }); break;
                        case "flac": args.AddRange(new[] { "-c:a", "flac" }); break;
                        case "ogg": args.AddRange(new[] { "-c:a", "libvorbis", "-q:a", "5" }); break;
                        case "opus": args.AddRange(new[] { "-c:a", "libopus", "-b:a", "128k" }); break;
                        default: throw new ErreurRsolve("Format de sortie inconnu : " + vers);
                    }
                    break;
            }
            args.Add(sortie);
            Lancer(args, duree, progression, annulation);
            return new ResultatLocal(sortie, note);
        }

        // ---------------------------------------------------------------- compression

        public static ResultatLocal Compresser(string src, long cible, string tmp, IProgress<double> progression, CancellationToken annulation)
        {
            var info = Analyser(src, annulation);
            if (info.Duree <= 0) throw new ErreurRsolve("Durée illisible.");
            if (info.Video == "") return CompresserSon(src, info, cible, tmp, progression, annulation);

            var totalKbps = cible * 8 * 0.95 / info.Duree / 1000;
            var audioKbps = info.Audio == "" ? 0 : (totalKbps > 800 ? 96 : (totalKbps > 300 ? 64 : 32));
            var essais = new List<string>();
            double facteur = 1;
            for (int tentative = 0; tentative < 2; tentative++)
            {
                var videoKbps = (int)((totalKbps - audioKbps) * facteur);
                if (videoKbps < 60)
                {
                    var mini = (60 + audioKbps) * 1000 * info.Duree / 8 / 0.95 / 1024 / 1024;
                    throw new ErreurRsolve("Taille trop petite pour une vidéo de cette durée (minimum : environ " + Math.Ceiling(mini) + " Mo).");
                }
                var hauteur = videoKbps >= 2500 ? 1080 : (videoKbps >= 1000 ? 720 : (videoKbps >= 400 ? 480 : 360));
                var journal = Path.Combine(tmp, "passe-" + tentative);
                var sortie = Path.Combine(tmp, "essai-" + tentative + ".mp4");
                var commun = new List<string> { "-i", src, "-map", "0:v:0", "-vf", "scale=-2:'min(" + hauteur + ",ih)'", "-c:v", "libx264",
                    "-preset", "medium", "-b:v", videoKbps + "k", "-maxrate", (int)(videoKbps * 1.5) + "k", "-bufsize", (videoKbps * 2) + "k",
                    "-pix_fmt", "yuv420p", "-passlogfile", journal };
                var passe1 = new List<string>(commun) { "-pass", "1", "-an", "-f", "null", "NUL" };
                Lancer(passe1, info.Duree, progression, annulation, 0.5, 0);
                var passe2 = new List<string>(commun) { "-pass", "2" };
                if (audioKbps > 0) passe2.AddRange(new[] { "-map", "0:a:0", "-c:a", "aac", "-b:a", audioKbps + "k" });
                passe2.AddRange(new[] { "-map_metadata", "-1", "-movflags", "+faststart", sortie });
                Lancer(passe2, info.Duree, progression, annulation, 0.5, 50);
                essais.Add(sortie);
                var taille = new FileInfo(sortie).Length;
                if (taille <= cible) break;
                facteur = 0.85 * cible / taille;
            }
            return ResultatLocal.Meilleur(essais, cible);
        }

        static ResultatLocal CompresserSon(string src, Infos info, long cible, string tmp, IProgress<double> progression, CancellationToken annulation)
        {
            var kbps = (int)(cible * 8 * 0.97 / info.Duree / 1000);
            if (kbps < 24)
            {
                var mini = 24 * 1000 * info.Duree / 8 / 0.97 / 1024 / 1024;
                throw new ErreurRsolve("Taille trop petite pour ce son (minimum : environ " + mini.ToString("0.0", CultureInfo.GetCultureInfo("fr-FR")) + " Mo).");
            }
            kbps = Math.Min(kbps, 320);
            var mp3 = Formats.Ext(src) == "mp3";
            var sortie = Path.Combine(tmp, "resultat." + (mp3 ? "mp3" : "m4a"));
            Lancer(new List<string> { "-i", src, "-vn", "-map", "0:a:0", "-c:a", mp3 ? "libmp3lame" : "aac", "-b:a", kbps + "k", "-map_metadata", "-1", sortie },
                info.Duree, progression, annulation);
            var ok = new FileInfo(sortie).Length <= cible;
            return new ResultatLocal(sortie, ok ? "" : "Taille demandée impossible à atteindre, voici le plus léger obtenu", ok);
        }

        // ---------------------------------------------------------------- métadonnées

        public static string Nettoyer(string src, string tmp, CancellationToken annulation)
        {
            var sortie = Path.Combine(tmp, "resultat." + Formats.Ext(src));
            Lancer(new List<string> { "-i", src, "-map", "0", "-c", "copy", "-map_metadata", "-1", "-map_chapters", "-1", "-fflags", "+bitexact", sortie },
                0, null, annulation);
            return sortie;
        }
    }
}
