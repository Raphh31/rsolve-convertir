using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using RsolveConvertir.Core;
using RsolveConvertir.Infra;

namespace RsolveConvertir.Local
{
    /// <summary>Tableaux simples : CSV, JSON et Excel (XLSX), sans Excel installé.</summary>
    public static class Donnees
    {
        public class Tableau
        {
            public List<string> Entetes = new List<string>();
            public List<List<string>> Lignes = new List<List<string>>();
        }

        public static string Convertir(string src, string vers, string tmp)
        {
            var t = Lire(src);
            var sortie = Path.Combine(tmp, "resultat." + vers);
            switch (vers)
            {
                case "csv": EcrireCsv(t, sortie); break;
                case "json": EcrireJson(t, sortie); break;
                case "xlsx": EcrireXlsx(t, sortie); break;
                default: throw new ErreurRsolve("Format de sortie non géré : " + vers);
            }
            return sortie;
        }

        public static Tableau Lire(string src)
        {
            switch (Formats.Ext(src))
            {
                case "csv": return LireCsv(File.ReadAllText(src, Encoding.UTF8));
                case "json": return LireJson(File.ReadAllText(src, Encoding.UTF8));
                case "xlsx": return LireXlsx(src);
                default: throw new ErreurRsolve("Format non géré : " + Formats.Ext(src));
            }
        }

        // ---------------------------------------------------------------- CSV

        public static char DevinerSeparateur(string texte)
        {
            var premiere = (texte ?? "").Split('\n').FirstOrDefault() ?? "";
            var candidats = new[] { ';', ',', '\t', '|' };
            return candidats.OrderByDescending(c => premiere.Count(x => x == c)).First();
        }

        public static Tableau LireCsv(string texte)
        {
            texte = (texte ?? "").TrimStart('\uFEFF');
            var sep = DevinerSeparateur(texte);
            var lignes = new List<List<string>>();
            var ligne = new List<string>();
            var champ = new StringBuilder();
            bool guillemets = false;
            for (int i = 0; i < texte.Length; i++)
            {
                var c = texte[i];
                if (guillemets)
                {
                    if (c == '"')
                    {
                        if (i + 1 < texte.Length && texte[i + 1] == '"') { champ.Append('"'); i++; }
                        else guillemets = false;
                    }
                    else champ.Append(c);
                }
                else if (c == '"' && champ.Length == 0) guillemets = true;
                else if (c == sep) { ligne.Add(champ.ToString()); champ.Clear(); }
                else if (c == '\n' || c == '\r')
                {
                    if (c == '\r' && i + 1 < texte.Length && texte[i + 1] == '\n') i++;
                    ligne.Add(champ.ToString());
                    champ.Clear();
                    if (!(ligne.Count == 1 && ligne[0].Length == 0)) lignes.Add(ligne);
                    ligne = new List<string>();
                }
                else champ.Append(c);
            }
            if (champ.Length > 0 || ligne.Count > 0)
            {
                ligne.Add(champ.ToString());
                lignes.Add(ligne);
            }
            var t = new Tableau();
            if (lignes.Count == 0) return t;
            t.Entetes = lignes[0];
            t.Lignes = lignes.Skip(1).ToList();
            return t;
        }

        /// <summary>CSV avec « ; » et marque UTF-8 : s'ouvre directement dans un Excel français.</summary>
        public static void EcrireCsv(Tableau t, string sortie)
        {
            var sb = new StringBuilder();
            void Ligne(IEnumerable<string> valeurs) => sb.Append(string.Join(";", valeurs.Select(ProtegerCsv))).Append("\r\n");
            if (t.Entetes.Count > 0) Ligne(t.Entetes);
            foreach (var l in t.Lignes) Ligne(l);
            File.WriteAllText(sortie, sb.ToString(), new UTF8Encoding(true));
        }

        public static string ProtegerCsv(string v)
        {
            v = v ?? "";
            // Une cellule qui commence par = + - @ pourrait être exécutée comme une formule par Excel
            if (v.Length > 0 && "=+-@".IndexOf(v[0]) >= 0 && !Regex.IsMatch(v, @"^[-+]?\d+([.,]\d+)?$")) v = "'" + v;
            return v.IndexOfAny(new[] { ';', '"', '\n', '\r', ',' }) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
        }

        // ---------------------------------------------------------------- JSON

        public static Tableau LireJson(string texte)
        {
            object data;
            try { data = Json.Lire(texte.TrimStart('\uFEFF')); }
            catch (Exception ex) { throw new ErreurRsolve("JSON illisible.", ex); }
            if (data is Dictionary<string, object> d)
            {
                var listes = d.Values.OfType<object[]>().ToList();
                data = listes.Count == 1 ? listes[0] : new object[] { d };
            }
            if (!(data is object[] liste)) throw new ErreurRsolve("Le JSON doit contenir une liste d'objets.");
            var t = new Tableau();
            if (liste.All(x => x is object[]))
            {
                t.Lignes = liste.Cast<object[]>().Select(l => l.Select(Cellule).ToList()).ToList();
                if (t.Lignes.Count > 0) { t.Entetes = t.Lignes[0]; t.Lignes.RemoveAt(0); }
                return t;
            }
            foreach (var x in liste.OfType<Dictionary<string, object>>())
                foreach (var k in x.Keys)
                    if (!t.Entetes.Contains(k)) t.Entetes.Add(k);
            foreach (var x in liste)
            {
                if (x is Dictionary<string, object> o)
                    t.Lignes.Add(t.Entetes.Select(k => o.TryGetValue(k, out var v) ? Cellule(v) : "").ToList());
                else t.Lignes.Add(new List<string> { Cellule(x) });
            }
            return t;
        }

        static string Cellule(object v)
        {
            if (v == null) return "";
            if (v is bool b) return b ? "vrai" : "faux";
            if (v is decimal || v is double || v is float || v is int || v is long)
                return Convert.ToString(v, CultureInfo.InvariantCulture);
            if (v is Dictionary<string, object> || v is object[]) return Json.Ecrire(v);
            return v.ToString();
        }

        public static void EcrireJson(Tableau t, string sortie)
        {
            var sb = new StringBuilder("[\n");
            for (int i = 0; i < t.Lignes.Count; i++)
            {
                sb.Append("  {");
                var l = t.Lignes[i];
                for (int c = 0; c < t.Entetes.Count; c++)
                {
                    sb.Append(c == 0 ? "" : ", ").Append(Chaine(t.Entetes[c])).Append(": ").Append(Chaine(c < l.Count ? l[c] : ""));
                }
                sb.Append(i < t.Lignes.Count - 1 ? "},\n" : "}\n");
            }
            sb.Append("]\n");
            File.WriteAllText(sortie, sb.ToString(), new UTF8Encoding(false));
        }

        static string Chaine(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (var c in s ?? "")
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        // ---------------------------------------------------------------- XLSX (lecture)

        static readonly XNamespace Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        static readonly XNamespace NsR = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        static readonly XNamespace NsRel = "http://schemas.openxmlformats.org/package/2006/relationships";

        static XDocument Xml(ZipArchive z, string chemin)
        {
            var e = z.GetEntry(chemin);
            if (e == null) return null;
            using (var s = e.Open()) return XDocument.Load(s);
        }

        /// <summary>Lit la première feuille d'un classeur Excel (valeurs, pas les formules).</summary>
        public static Tableau LireXlsx(string src)
        {
            using (var z = ZipFile.OpenRead(src))
            {
                var classeur = Xml(z, "xl/workbook.xml") ?? throw new ErreurRsolve("Classeur Excel illisible.");
                var feuille = classeur.Descendants(Ns + "sheet").FirstOrDefault() ?? throw new ErreurRsolve("Le classeur ne contient aucune feuille.");
                var rid = (string)feuille.Attribute(NsR + "id");
                var liens = Xml(z, "xl/_rels/workbook.xml.rels");
                var cible = liens?.Descendants(NsRel + "Relationship").FirstOrDefault(r => (string)r.Attribute("Id") == rid)?.Attribute("Target")?.Value
                            ?? "worksheets/sheet1.xml";
                var chemin = cible.StartsWith("/") ? cible.TrimStart('/') : "xl/" + cible;

                var partages = new List<string>();
                var sst = Xml(z, "xl/sharedStrings.xml");
                if (sst != null)
                    foreach (var si in sst.Root.Elements(Ns + "si"))
                        partages.Add(string.Concat(si.Descendants(Ns + "t").Select(t => t.Value)));

                var dates = StylesDates(Xml(z, "xl/styles.xml"));
                var doc = Xml(z, chemin) ?? throw new ErreurRsolve("Feuille Excel introuvable.");
                var grille = new List<List<string>>();
                foreach (var row in doc.Descendants(Ns + "row"))
                {
                    var ligne = new List<string>();
                    foreach (var c in row.Elements(Ns + "c"))
                    {
                        var col = Colonne((string)c.Attribute("r")) ?? ligne.Count;
                        while (ligne.Count < col) ligne.Add("");
                        ligne.Add(ValeurCellule(c, partages, dates));
                    }
                    var numero = int.TryParse((string)row.Attribute("r"), out var r) ? r - 1 : grille.Count;
                    while (grille.Count < numero) grille.Add(new List<string>());
                    grille.Add(ligne);
                }
                while (grille.Count > 0 && grille[grille.Count - 1].All(string.IsNullOrEmpty)) grille.RemoveAt(grille.Count - 1);
                var t = new Tableau();
                if (grille.Count == 0) return t;
                var largeur = grille.Max(l => l.Count);
                foreach (var l in grille) while (l.Count < largeur) l.Add("");
                t.Entetes = grille[0];
                t.Lignes = grille.Skip(1).ToList();
                return t;
            }
        }

        static int? Colonne(string reference)
        {
            if (string.IsNullOrEmpty(reference)) return null;
            int n = 0;
            foreach (var ch in reference)
            {
                if (ch < 'A' || ch > 'Z') break;
                n = n * 26 + (ch - 'A' + 1);
            }
            return n > 0 ? n - 1 : (int?)null;
        }

        static HashSet<int> StylesDates(XDocument styles)
        {
            var res = new HashSet<int>();
            if (styles == null) return res;
            var formatsDates = new HashSet<int> { 14, 15, 16, 17, 18, 19, 20, 21, 22, 45, 46, 47 };
            foreach (var nf in styles.Descendants(Ns + "numFmt"))
            {
                var code = Regex.Replace((string)nf.Attribute("formatCode") ?? "", "\"[^\"]*\"|\\[[^\\]]*\\]", "").ToLowerInvariant();
                if (Regex.IsMatch(code, "[dmyhs]") && !code.Contains("0.0") && int.TryParse((string)nf.Attribute("numFmtId"), out var id))
                    formatsDates.Add(id);
            }
            var xfs = styles.Descendants(Ns + "cellXfs").FirstOrDefault()?.Elements(Ns + "xf").ToList() ?? new List<XElement>();
            for (int i = 0; i < xfs.Count; i++)
                if (int.TryParse((string)xfs[i].Attribute("numFmtId"), out var id) && formatsDates.Contains(id)) res.Add(i);
            return res;
        }

        static string ValeurCellule(XElement c, List<string> partages, HashSet<int> dates)
        {
            var type = (string)c.Attribute("t") ?? "n";
            var v = c.Element(Ns + "v")?.Value ?? "";
            switch (type)
            {
                case "s": return int.TryParse(v, out var i) && i >= 0 && i < partages.Count ? partages[i] : "";
                case "inlineStr": return string.Concat(c.Descendants(Ns + "t").Select(t => t.Value));
                case "b": return v == "1" ? "vrai" : "faux";
                case "str":
                case "e": return v;
                default:
                    if (int.TryParse((string)c.Attribute("s"), out var s) && dates.Contains(s)
                        && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var oa) && oa > 0 && oa < 2958465)
                    {
                        var d = DateTime.FromOADate(oa);
                        return d.TimeOfDay.TotalSeconds < 1 ? d.ToString("yyyy-MM-dd") : d.ToString("yyyy-MM-dd HH:mm:ss");
                    }
                    return v;
            }
        }

        // ---------------------------------------------------------------- XLSX (écriture)

        public static void EcrireXlsx(Tableau t, string sortie)
        {
            if (File.Exists(sortie)) File.Delete(sortie);
            using (var z = ZipFile.Open(sortie, ZipArchiveMode.Create))
            {
                void Ecrire(string nom, string contenu)
                {
                    using (var w = new StreamWriter(z.CreateEntry(nom, CompressionLevel.Optimal).Open(), new UTF8Encoding(false)))
                        w.Write(contenu);
                }
                Ecrire("[Content_Types].xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                    "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                    "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                    "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
                    "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
                    "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>" +
                    "</Types>");
                Ecrire("_rels/.rels",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
                    "</Relationships>");
                Ecrire("xl/workbook.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
                    "<sheets><sheet name=\"Feuille1\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
                Ecrire("xl/_rels/workbook.xml.rels",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
                    "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>" +
                    "</Relationships>");
                Ecrire("xl/styles.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
                    "<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>" +
                    "<fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills>" +
                    "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
                    "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
                    "<cellXfs count=\"2\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
                    "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/></cellXfs>" +
                    "</styleSheet>");
                var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
                var toutes = new List<List<string>>();
                if (t.Entetes.Count > 0) toutes.Add(t.Entetes);
                toutes.AddRange(t.Lignes);
                for (int r = 0; r < toutes.Count; r++)
                {
                    sb.Append("<row r=\"").Append(r + 1).Append("\">");
                    for (int c = 0; c < toutes[r].Count; c++)
                    {
                        var v = toutes[r][c] ?? "";
                        if (v.Length == 0) continue;
                        var refe = NomColonne(c) + (r + 1);
                        var style = r == 0 && t.Entetes.Count > 0 ? " s=\"1\"" : "";
                        if (EstNombre(v) && !(r == 0 && t.Entetes.Count > 0))
                            sb.Append("<c r=\"").Append(refe).Append("\"").Append(style).Append("><v>").Append(v.Replace(',', '.')).Append("</v></c>");
                        else
                            sb.Append("<c r=\"").Append(refe).Append("\" t=\"inlineStr\"").Append(style).Append("><is><t xml:space=\"preserve\">")
                              .Append(SecurityElement.Escape(NettoyerXml(v))).Append("</t></is></c>");
                    }
                    sb.Append("</row>");
                }
                sb.Append("</sheetData></worksheet>");
                Ecrire("xl/worksheets/sheet1.xml", sb.ToString());
            }
        }

        /// <summary>Nombre « sûr » : pas de zéro en tête (codes postaux, téléphones), pas trop long.</summary>
        public static bool EstNombre(string v)
        {
            if (!Regex.IsMatch(v, @"^-?(0|[1-9]\d{0,14})([.,]\d{1,10})?$")) return false;
            return double.TryParse(v.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out _);
        }

        static string NettoyerXml(string s) => new string((s ?? "").Where(ch => ch == '\t' || ch == '\n' || ch == '\r' || ch >= 0x20).ToArray());

        public static string NomColonne(int index)
        {
            var nom = "";
            index++;
            while (index > 0)
            {
                var m = (index - 1) % 26;
                nom = (char)('A' + m) + nom;
                index = (index - 1) / 26;
            }
            return nom;
        }
    }
}
