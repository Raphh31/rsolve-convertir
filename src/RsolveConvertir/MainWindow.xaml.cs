using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using RsolveConvertir.Core;
using RsolveConvertir.Infra;
using RsolveConvertir.Local;
using RsolveConvertir.Views;
using WinForms = System.Windows.Forms;

namespace RsolveConvertir
{
    public partial class MainWindow : Window
    {
        readonly ListeFichiers _fichiers = new ListeFichiers();
        readonly ListeFichiers _pdfs = new ListeFichiers();
        readonly ListeFichiers _archives = new ListeFichiers();
        readonly SemaphoreSlim _miniatures = new SemaphoreSlim(2);
        CancellationTokenSource _annulation;
        bool _occupe;
        bool _quitter;
        bool _bulleMontree;
        string _dossierChoisi = "";
        string _dernierResultatOutil = "";
        InfoMiseAJour _maj;
        WinForms.NotifyIcon _zone;
        DispatcherTimer _minuterieLab;

        public MainWindow()
        {
            InitializeComponent();
            TexteVersionMenu.Text = "Version " + MiseAJour.Actuelle;
            TexteVersion.Text = "Rsolve Convertir " + MiseAJour.Actuelle + " · Rsolve";

            ListePrereglages.ItemsSource = Prereglages.Tous;
            ListePrereglagesSurveille.ItemsSource = Prereglages.Tous;
            ListeFichiersCtl.ItemsSource = _fichiers;
            ListePdfCtl.ItemsSource = _pdfs;
            ListeArchivesCtl.ItemsSource = _archives;
            ChampFiligrane.Text = Filigrane.TexteParDefaut();
            CaseNettoyer.IsChecked = Reglages.NettoyerParDefaut;
            CaseNettoyerDefaut.IsChecked = Reglages.NettoyerParDefaut;
            CaseHistorique.IsChecked = Reglages.Historique;
            CaseDemarrage.IsChecked = Demarrage.Actif;
            CaseClicDroit.IsChecked = MenuContextuel.Actif;
            ChargerReglages();

            Lab.Instance.Change += () => Dispatcher.BeginInvoke(new Action(MettreAJourLab));
            Historique.Change += () => Dispatcher.BeginInvoke(new Action(ChargerHistorique));
            DossierSurveille.Notifier += (t, x, err) => Dispatcher.BeginInvoke(new Action(() => Notifier(t, x, err)));
            DossierSurveille.Change += () => Dispatcher.BeginInvoke(new Action(MettreAJourSurveille));
            Fenetres.Ecouter(() => Dispatcher.BeginInvoke(new Action(() => { Afficher(); RecevoirFichiers(); })));
            CreerZoneNotification();

            _minuterieLab = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
            _minuterieLab.Tick += (s, e) => { if (Lab.Instance.Configure && !_occupe) Task.Run(() => Lab.Instance.Actualiser()); };
            _minuterieLab.Start();

            Closing += Fenetre_Closing;
            Loaded += (s, e) =>
            {
                MettreAJourLab();
                MettreAJourFormats();
                MettreAJourSurveille();
                ChargerHistorique();
                Action_Checked(null, null);
                RecevoirFichiers();
                Task.Run(() => MiseAJour.Verifier()).ContinueWith(t =>
                {
                    if (t.Result != null) MontrerMaj(t.Result);
                }, TaskScheduler.FromCurrentSynchronizationContext());
            };
        }

        // Pour les captures d'écran automatiques (vérification de l'interface)
        internal ListeFichiers FichiersCapture => _fichiers;
        internal ListeFichiers PdfsCapture => _pdfs;
        internal ListeFichiers ArchivesCapture => _archives;
        internal void AjouterCapture(IEnumerable<string> chemins) => AjouterFichiers(chemins);
        internal void FormatsCapture() => MettreAJourFormats();

        // ================================================================ navigation

        void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (PageConvertir == null) return; // pendant InitializeComponent
            PageConvertir.Visibility = NavConvertir.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PagePdf.Visibility = NavPdf.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageArchives.Visibility = NavArchives.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageSurveille.Visibility = NavSurveille.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageHistorique.Visibility = NavHistorique.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageReglages.Visibility = NavReglages.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            if (NavHistorique.IsChecked == true) ChargerHistorique();
            if (NavReglages.IsChecked == true) MettreAJourMoteurs();
            if (NavSurveille.IsChecked == true) MettreAJourSurveille();
        }

        void BadgeLab_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => NavReglages.IsChecked = true;

        // ================================================================ glisser-déposer

        void Fenetre_DragOver(object sender, DragEventArgs e)
        {
            var accepte = e.Data.GetDataPresent(DataFormats.FileDrop) && !_occupe
                          && (NavConvertir.IsChecked == true || NavPdf.IsChecked == true || NavArchives.IsChecked == true);
            e.Effects = accepte ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        void Fenetre_Drop(object sender, DragEventArgs e)
        {
            if (_occupe || !(e.Data.GetData(DataFormats.FileDrop) is string[] chemins)) return;
            if (NavConvertir.IsChecked == true) AjouterFichiers(chemins);
            else if (NavPdf.IsChecked == true) AjouterPdf(chemins);
            else if (NavArchives.IsChecked == true) AjouterArchives(chemins);
        }

        static IEnumerable<string> Deplier(IEnumerable<string> chemins, int max = 2000)
        {
            var n = 0;
            foreach (var c in chemins)
            {
                if (Directory.Exists(c))
                {
                    IEnumerable<string> contenu;
                    try { contenu = Directory.EnumerateFiles(c, "*", SearchOption.AllDirectories).ToList(); }
                    catch { continue; }
                    foreach (var f in contenu)
                    {
                        if (n++ >= max) yield break;
                        yield return f;
                    }
                }
                else if (File.Exists(c))
                {
                    if (n++ >= max) yield break;
                    yield return c;
                }
            }
        }

        static string[] ChoisirFichiers(string filtre = null)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Choisir des fichiers" };
            if (!string.IsNullOrEmpty(filtre)) dlg.Filter = filtre;
            return dlg.ShowDialog() == true ? dlg.FileNames : new string[0];
        }

        static string ChoisirDossier(string description, string depart = null)
        {
            using (var dlg = new WinForms.FolderBrowserDialog { Description = description, ShowNewFolderButton = true })
            {
                if (!string.IsNullOrEmpty(depart) && Directory.Exists(depart)) dlg.SelectedPath = depart;
                return dlg.ShowDialog() == WinForms.DialogResult.OK ? dlg.SelectedPath : null;
            }
        }

        // ================================================================ page Convertir

        /// <summary>Fichiers envoyés par le clic droit de l'Explorateur.</summary>
        void RecevoirFichiers()
        {
            var f = Fenetres.RecupererFichiers();
            if (f.Count == 0 || _occupe) return;
            NavConvertir.IsChecked = true;
            AjouterFichiers(f);
        }

        void CaseClicDroit_Click(object sender, RoutedEventArgs e)
        {
            try { MenuContextuel.Activer(CaseClicDroit.IsChecked == true); }
            catch (Exception ex) { MessageBox.Show("Impossible de modifier le clic droit : " + ex.Message, "Rsolve Convertir", MessageBoxButton.OK, MessageBoxImage.Warning); }
            CaseClicDroit.IsChecked = MenuContextuel.Actif;
        }

        void Ajouter_Click(object sender, RoutedEventArgs e) => AjouterFichiers(ChoisirFichiers());

        void AjouterFichiers(IEnumerable<string> chemins)
        {
            int ignores = 0;
            foreach (var c in Deplier(chemins))
            {
                if (_fichiers.Contient(c)) continue;
                if (Formats.EstInterdit(c) || Formats.FamilleDe(c) == Famille.Inconnue) { ignores++; continue; }
                var f = new FichierVM(c);
                _fichiers.Add(f);
                ChargerMiniature(f);
            }
            TexteStatut.Text = ignores > 0 ? ignores + " fichier(s) ignoré(s) : format non reconnu ou programme." : "";
            ApresChangementListe();
        }

        void ChargerMiniature(FichierVM f)
        {
            if (f.Famille != Famille.Image || f.Taille > 200L * 1024 * 1024) return;
            Task.Run(async () =>
            {
                await _miniatures.WaitAsync();
                try
                {
                    var m = Images.Miniature(f.Chemin, 88);
                    if (m != null) await Dispatcher.BeginInvoke(new Action(() => f.Miniature = m));
                }
                finally { _miniatures.Release(); }
            });
        }

        void ApresChangementListe()
        {
            var vide = _fichiers.Count == 0;
            ZoneVide.Visibility = vide ? Visibility.Visible : Visibility.Collapsed;
            BarreAjout.Visibility = vide ? Visibility.Collapsed : Visibility.Visible;
            TexteNombre.Text = _fichiers.Count + (_fichiers.Count > 1 ? " fichiers" : " fichier") + " · " + Format.Taille(_fichiers.Sum(f => f.Taille));
            MettreAJourFormats();
            MettreAJourBouton();
        }

        void Vider_Click(object sender, RoutedEventArgs e)
        {
            if (_occupe) return;
            _fichiers.Clear();
            TexteStatut.Text = "";
            ApresChangementListe();
        }

        void Retirer_Click(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.Tag is FichierVM f) || f.EnCours) return;
            if (_fichiers.Remove(f)) ApresChangementListe();
            _pdfs.Remove(f);
            _archives.Remove(f);
        }

        void MontrerResultat_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is FichierVM f) Montrer(f.Resultat);
        }

        static void Montrer(string chemin)
        {
            if (string.IsNullOrEmpty(chemin)) return;
            if (Directory.Exists(chemin)) Proc.Ouvrir(chemin);
            else if (File.Exists(chemin)) Proc.MontrerDansExplorateur(chemin);
        }

        TypeAction ActionCourante =>
            ActionCompresser.IsChecked == true ? TypeAction.Compresser :
            ActionNettoyer.IsChecked == true ? TypeAction.Nettoyer :
            ActionFiligrane.IsChecked == true ? TypeAction.Filigrane :
            ActionCaviarder.IsChecked == true ? TypeAction.Caviarder :
            ActionOcr.IsChecked == true ? TypeAction.Ocr : TypeAction.Convertir;

        void Action_Checked(object sender, RoutedEventArgs e)
        {
            if (PanneauConvertir == null || CaseNettoyer == null) return; // pendant InitializeComponent
            var a = ActionCourante;
            PanneauConvertir.Visibility = a == TypeAction.Convertir ? Visibility.Visible : Visibility.Collapsed;
            PanneauCompresser.Visibility = a == TypeAction.Compresser ? Visibility.Visible : Visibility.Collapsed;
            PanneauNettoyer.Visibility = a == TypeAction.Nettoyer ? Visibility.Visible : Visibility.Collapsed;
            PanneauFiligrane.Visibility = a == TypeAction.Filigrane ? Visibility.Visible : Visibility.Collapsed;
            PanneauCaviarder.Visibility = a == TypeAction.Caviarder ? Visibility.Visible : Visibility.Collapsed;
            PanneauOcr.Visibility = a == TypeAction.Ocr ? Visibility.Visible : Visibility.Collapsed;
            CaseNettoyer.Visibility = a == TypeAction.Convertir || a == TypeAction.Compresser ? Visibility.Visible : Visibility.Collapsed;
            if (AideOcr != null)
                AideOcr.Text = OcrPdf.IsChecked == true
                    ? (Lab.Instance.Joignable && Lab.Instance.OcrDisponible
                        ? "Sur Rsolve Lab : le PDF garde son apparence, et on peut y chercher et copier le texte."
                        : "Le PDF cherchable se fait sur Rsolve Lab, qui n'est pas joignable pour l'instant (Réglages).")
                    : "Sur ce PC, avec la reconnaissance de texte de Windows." + (Local.Ocr.Langue.Length > 0 ? " Langue : " + Local.Ocr.Langue + "." : "") + " Images et PDF.";
            MettreAJourBouton();
        }

        void MettreAJourBouton()
        {
            if (BoutonLancer == null) return;
            string verbe;
            switch (ActionCourante)
            {
                case TypeAction.Compresser: verbe = "Compresser"; break;
                case TypeAction.Nettoyer: verbe = "Nettoyer"; break;
                case TypeAction.Filigrane: verbe = "Poser le filigrane"; break;
                case TypeAction.Caviarder: verbe = "Caviarder"; break;
                case TypeAction.Ocr: verbe = OcrPdf.IsChecked == true ? "Rendre cherchable" : "Extraire le texte"; break;
                default: verbe = "Convertir"; break;
            }
            var n = _fichiers.Count;
            BoutonLancer.Content = n > 1 ? verbe + " (" + n + " fichiers)" : verbe;
            BoutonLancer.IsEnabled = n > 0 && !_occupe && (ActionCourante != TypeAction.Convertir || ListeFormats.SelectedItem != null);
        }

        /// <summary>Formats proposés : ceux que tous les fichiers de la liste peuvent prendre.</summary>
        void MettreAJourFormats()
        {
            if (ListeFormats == null) return;
            var precedent = (ListeFormats.SelectedItem as ChoixFormat)?.Ext;
            var exts = _fichiers.Select(f => f.Ext).Distinct().ToList();
            var familles = _fichiers.Select(f => f.Famille).Distinct().ToList();
            OptionsImage.Visibility = familles.Any(f => f == Famille.Image || f == Famille.Raw) ? Visibility.Visible : Visibility.Collapsed;
            OptionsMedia.Visibility = familles.Any(Formats.EstMedia) ? Visibility.Visible : Visibility.Collapsed;

            if (exts.Count == 0)
            {
                ListeFormats.ItemsSource = null;
                AideFormats.Text = "Ajoute des fichiers pour voir les formats possibles.";
                AideFormats.Visibility = Visibility.Visible;
                CaseUnSeulPdf.Visibility = Visibility.Collapsed;
                MettreAJourBouton();
                return;
            }
            // Un fichier déjà dans le format choisi est simplement laissé tel quel (lot JPG + PNG → JPG, par exemple)
            List<string> communs = null;
            foreach (var e in exts)
            {
                var s = Aiguillage.SortiesPossibles(e);
                var avecOrigine = new HashSet<string>(s) { e };
                communs = communs == null ? s.Concat(new[] { e }).Distinct().ToList() : communs.Where(avecOrigine.Contains).ToList();
            }
            if (exts.Count == 1) communs.Remove(exts[0]);
            communs = communs.Where(v => exts.Any(e => e != v)).ToList();
            var ordre = Aiguillage.SortiesPossibles(exts[0]);
            var choix = communs
                .OrderBy(v => ordre.IndexOf(v) < 0 ? 999 : ordre.IndexOf(v))
                .Select(v => new ChoixFormat { Ext = v, ViaLab = exts.Any(e => e != v && Aiguillage.OuConvertir(e, v) == Lieu.Lab) })
                .ToList();
            ListeFormats.ItemsSource = choix;
            var garder = choix.FirstOrDefault(c => c.Ext == precedent);
            if (garder != null) ListeFormats.SelectedItem = garder;

            var labUtile = !Lab.Instance.Joignable && familles.Any(f => f == Famille.Texte || f == Famille.Tableur || f == Famille.Presentation
                                                                        || f == Famille.Balisage || f == Famille.Livre);
            if (choix.Count == 0)
                AideFormats.Text = labUtile
                    ? "Ces fichiers ont besoin de Rsolve Lab (bureautique, livres, pages web). Configure-le dans Réglages."
                    : "Pas de format commun à tous ces fichiers : convertis-les par type.";
            else if (choix.Any(c => c.ViaLab))
                AideFormats.Text = "Point orange : passe par Rsolve Lab.";
            else
                AideFormats.Text = labUtile ? "Plus de formats avec Rsolve Lab (Réglages)." : "";
            AideFormats.Visibility = string.IsNullOrEmpty(AideFormats.Text) ? Visibility.Collapsed : Visibility.Visible;
            Format_Changed(null, null);
        }

        void Format_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (CaseUnSeulPdf == null) return;
            var vers = (ListeFormats.SelectedItem as ChoixFormat)?.Ext;
            var toutesImages = _fichiers.Count > 1 && _fichiers.All(f => f.Famille == Famille.Image || f.Famille == Famille.Raw);
            CaseUnSeulPdf.Visibility = vers == "pdf" && toutesImages ? Visibility.Visible : Visibility.Collapsed;
            MettreAJourBouton();
        }

        void TailleRapide_Click(object sender, RoutedEventArgs e) => ChampTaille.Text = (string)((Button)sender).Tag;

        void Dest_Checked(object sender, RoutedEventArgs e)
        {
            if (TexteDestination == null) return;
            if (DestDossier.IsChecked == true && sender == DestDossier)
            {
                var d = ChoisirDossier("Où ranger les fichiers convertis ?", _dossierChoisi);
                if (d != null) _dossierChoisi = d;
                if (string.IsNullOrEmpty(_dossierChoisi)) { DestACote.IsChecked = true; return; }
            }
            if (DestSamba.IsChecked == true && string.IsNullOrWhiteSpace(Reglages.SambaDossier))
            {
                MessageBox.Show("Indique d'abord le partage du lab dans Réglages.", "Rsolve Convertir", MessageBoxButton.OK, MessageBoxImage.Information);
                DestACote.IsChecked = true;
                return;
            }
            if (DestPaperless.IsChecked == true && (string.IsNullOrWhiteSpace(Reglages.PaperlessAdresse) || string.IsNullOrWhiteSpace(Reglages.PaperlessJeton)))
            {
                MessageBox.Show("Indique d'abord l'adresse et le jeton de Paperless dans Réglages.", "Rsolve Convertir", MessageBoxButton.OK, MessageBoxImage.Information);
                DestACote.IsChecked = true;
                return;
            }
            TexteDestination.Text =
                DestDossier.IsChecked == true ? _dossierChoisi :
                DestSamba.IsChecked == true ? Reglages.SambaDossier :
                DestPaperless.IsChecked == true ? "Envoyé à Paperless, aucune copie gardée ici." :
                "L'original n'est jamais modifié.";
            TexteDestination.ToolTip = TexteDestination.Text;
        }

        Destination DestinationChoisie =>
            DestDossier.IsChecked == true ? Destination.Dossier :
            DestSamba.IsChecked == true ? Destination.Samba :
            DestPaperless.IsChecked == true ? Destination.Paperless : Destination.ACote;

        int? QualiteChoisie => Q95.IsChecked == true ? 95 : Q70.IsChecked == true ? 70 : Q55.IsChecked == true ? 55 : 85;

        static double? Lire(TextBox t)
        {
            var s = (t.Text ?? "").Trim();
            if (s.Length == 0) return null;
            if (!Format.LireNombre(s, out var v) || v < 0) throw new ErreurRsolve("Nombre invalide : « " + s + " ».");
            return v;
        }

        /// <summary>Lit les options de l'écran. Lève ErreurRsolve si quelque chose manque.</summary>
        Demande ConstruireDemande()
        {
            var d = new Demande
            {
                Action = ActionCourante,
                Nettoyer = CaseNettoyer.IsChecked == true || ActionCourante == TypeAction.Filigrane,
                Destination = DestinationChoisie,
                DossierChoisi = _dossierChoisi,
                TexteFiligrane = ChampFiligrane.Text,
            };
            switch (d.Action)
            {
                case TypeAction.Convertir:
                    d.Vers = (ListeFormats.SelectedItem as ChoixFormat)?.Ext ?? throw new ErreurRsolve("Choisis le format de sortie.");
                    if (OptionsImage.Visibility == Visibility.Visible)
                    {
                        d.Qualite = QualiteChoisie;
                        var l = Lire(ChampLargeur);
                        if (l.HasValue) d.LargeurMax = (int)Math.Max(16, l.Value);
                    }
                    if (OptionsMedia.Visibility == Visibility.Visible)
                    {
                        d.Debut = Lire(ChampDebut);
                        d.Duree = Lire(ChampDuree);
                    }
                    d.TailleMaxMo = Lire(ChampTailleConv);
                    break;
                case TypeAction.Compresser:
                    d.TailleMaxMo = Lire(ChampTaille);
                    if (!(d.TailleMaxMo > 0)) throw new ErreurRsolve("Indique la taille maximale en Mo.");
                    break;
                case TypeAction.Nettoyer:
                case TypeAction.Caviarder:
                    d.Nettoyer = true;
                    break;
                case TypeAction.Ocr:
                    d.Nettoyer = true;
                    d.OcrPdf = OcrPdf.IsChecked == true;
                    break;
            }
            return d;
        }

        void Lancer_Click(object sender, RoutedEventArgs e)
        {
            Demande d;
            try { d = ConstruireDemande(); }
            catch (ErreurRsolve ex) { TexteStatut.Text = ex.Message; return; }
            var unSeulPdf = d.Action == TypeAction.Convertir && d.Vers == "pdf" && CaseUnSeulPdf.Visibility == Visibility.Visible && CaseUnSeulPdf.IsChecked == true;
            Executer(d, unSeulPdf);
        }

        void Prereglage_Click(object sender, RoutedEventArgs e)
        {
            if (_occupe || !((sender as FrameworkElement)?.Tag is Prereglage p)) return;
            switch (p.Demande.Action)
            {
                case TypeAction.Compresser: ActionCompresser.IsChecked = true; ChampTaille.Text = Format.Nombre(p.Demande.TailleMaxMo ?? 10); break;
                case TypeAction.Nettoyer: ActionNettoyer.IsChecked = true; break;
                default: ActionConvertir.IsChecked = true; break;
            }
            if (p.Demande.Action == TypeAction.Convertir)
            {
                var choix = (ListeFormats.ItemsSource as IEnumerable<ChoixFormat>)?.FirstOrDefault(c => c.Ext == p.Demande.Vers);
                if (choix != null) ListeFormats.SelectedItem = choix;
                CaseUnSeulPdf.IsChecked = p.UnSeulPdf;
            }
            if (_fichiers.Count == 0)
            {
                TexteStatut.Text = "« " + p.Nom + " » prêt : ajoute des fichiers puis lance.";
                return;
            }
            var d = p.Demande.Copie();
            d.Nettoyer = true;
            d.Destination = DestinationChoisie;
            d.DossierChoisi = _dossierChoisi;
            var toutesImages = _fichiers.All(f => f.Famille == Famille.Image || f.Famille == Famille.Raw);
            Executer(d, p.UnSeulPdf && toutesImages && _fichiers.Count > 1, p);
        }

        void Annuler_Click(object sender, RoutedEventArgs e)
        {
            try { _annulation?.Cancel(); } catch { }
            BoutonAnnuler.IsEnabled = false;
            TexteStatut.Text = "Annulation…";
        }

        void Occuper(bool occupe)
        {
            _occupe = occupe;
            BoutonAnnuler.Visibility = occupe ? Visibility.Visible : Visibility.Collapsed;
            BoutonAnnuler.IsEnabled = true;
            ListePrereglages.IsEnabled = !occupe;
            MettreAJourBouton();
        }

        async void Executer(Demande d, bool unSeulPdf, Prereglage pr = null)
        {
            if (_occupe) return;
            var liste = _fichiers.Where(f => f.Etat != EtatFichier.Termine).ToList();
            if (liste.Count == 0) liste = _fichiers.ToList(); // tout est fait : on relance tout
            if (liste.Count == 0) return;
            foreach (var f in liste) f.Reinitialiser();
            _annulation = new CancellationTokenSource();
            var jeton = _annulation.Token;
            Occuper(true);
            int ok = 0, ko = 0;
            var debut = DateTime.Now;
            try
            {
                if (unSeulPdf)
                {
                    foreach (var f in liste) { f.Etat = EtatFichier.EnCours; f.Message = "Assemblage du PDF"; }
                    try
                    {
                        var r = await Task.Run(() => Aiguillage.ImagesEnUnPdf(liste.Select(f => f.Chemin).ToList(), d, jeton));
                        foreach (var f in liste) { f.Etat = EtatFichier.Termine; f.Message = "Dans " + Path.GetFileName(r.Chemin); f.Resultat = r.Chemin; }
                        ok = liste.Count;
                    }
                    catch (Exception ex)
                    {
                        foreach (var f in liste) { f.Etat = EtatFichier.Erreur; f.Message = Message(ex); }
                        ko = liste.Count;
                    }
                    return;
                }
                if (d.Action == TypeAction.Caviarder)
                {
                    foreach (var f in liste)
                    {
                        if (jeton.IsCancellationRequested) break;
                        var res = await CaviarderUn(f, d, jeton);
                        if (res == true) ok++;
                        else if (res == false) ko++;
                    }
                    return;
                }
                for (int i = 0; i < liste.Count; i++)
                {
                    var f = liste[i];
                    if (jeton.IsCancellationRequested) { f.Message = "Annulé"; continue; }
                    if (pr != null && !pr.Accepte(f.Famille))
                    {
                        f.Etat = EtatFichier.Erreur;
                        f.Message = "Ne va pas avec « " + pr.Nom + " »";
                        ko++;
                        continue;
                    }
                    var df = d;
                    if (d.Action == TypeAction.Convertir && f.Ext == Formats.Normaliser(d.Vers))
                    {
                        if (!(d.TailleMaxMo > 0))
                        {
                            f.Etat = EtatFichier.Termine;
                            f.Message = "Déjà en " + Formats.Libelle(d.Vers) + ", rien à faire";
                            ok++;
                            continue;
                        }
                        // Déjà au bon format mais taille maximale demandée : on compresse seulement
                        df = d.Copie();
                        df.Action = TypeAction.Compresser;
                    }
                    TexteStatut.Text = "Fichier " + (i + 1) + " sur " + liste.Count;
                    f.Etat = EtatFichier.EnCours;
                    f.Message = "En cours";
                    var progression = new Progress<double>(p => { f.Indetermine = false; f.Progression = p; });
                    Action<string> etape = s => Dispatcher.BeginInvoke(new Action(() => { if (f.EnCours) f.Message = s; }));
                    try
                    {
                        var r = await Task.Run(() => Aiguillage.Traiter(f.Chemin, df, progression, etape, jeton));
                        f.Etat = EtatFichier.Termine;
                        f.Message = Resume(r);
                        f.Resultat = r.Chemin == f.Chemin ? "" : r.Chemin;
                        ok++;
                    }
                    catch (OperationCanceledException)
                    {
                        f.Etat = EtatFichier.EnAttente;
                        f.Message = "Annulé";
                    }
                    catch (Exception ex)
                    {
                        if (!(ex is ErreurRsolve)) Journal.Erreur("Conversion de " + f.Nom, ex);
                        f.Etat = EtatFichier.Erreur;
                        f.Message = Message(ex);
                        ko++;
                    }
                }
            }
            finally
            {
                Occuper(false);
                var duree = Format.Duree(DateTime.Now - debut);
                TexteStatut.Text = jeton.IsCancellationRequested ? "Annulé." :
                    ko == 0 ? "Terminé en " + duree + "." : ok + " réussi(s), " + ko + " en erreur.";
            }
        }

        /// <summary>Ouvre l'écran de dessin des zones puis caviarde. Vrai : fait ; faux : erreur ; null : rien fait.</summary>
        async Task<bool?> CaviarderUn(FichierVM f, Demande d, CancellationToken jeton)
        {
            if (!Caviardage.Gere(f.Chemin))
            {
                f.Etat = EtatFichier.Erreur;
                f.Message = "Le caviardage se fait sur les images et les PDF.";
                return false;
            }
            var apercu = AppPaths.NouveauDossierTemp();
            try
            {
                f.Etat = EtatFichier.EnCours;
                f.Message = "Préparation des pages";
                var pages = await Task.Run(() => Caviardage.Apercu(f.Chemin, apercu));
                var fenetre = new FenetreCaviardage(f.Nom, pages) { Owner = this };
                if (fenetre.ShowDialog() != true || fenetre.Zones.Count == 0)
                {
                    f.Etat = EtatFichier.EnAttente;
                    f.Message = "Aucune zone : rien fait";
                    return null;
                }
                var zones = fenetre.Zones;
                f.Message = "Caviardage";
                var r = await Task.Run(() => Aiguillage.Caviarder(f.Chemin, zones, d, jeton));
                f.Etat = EtatFichier.Termine;
                f.Message = Resume(r);
                f.Resultat = r.Chemin;
                return true;
            }
            catch (Exception ex)
            {
                if (!(ex is ErreurRsolve)) Journal.Erreur("Caviardage de " + f.Nom, ex);
                f.Etat = EtatFichier.Erreur;
                f.Message = Message(ex);
                return false;
            }
            finally
            {
                AppPaths.Supprimer(apercu);
            }
        }

        static string Message(Exception ex) => ex is ErreurRsolve ? ex.Message : "Erreur inattendue : " + ex.Message;

        static string Resume(Resultat r)
        {
            var morceaux = new List<string>();
            if (r.Chemin.Length > 0 && r.Chemin != "" && r.Avant > 0 && r.Apres > 0 && r.Apres != r.Avant)
                morceaux.Add(Format.Taille(r.Avant) + " → " + Format.Taille(r.Apres));
            morceaux.Add(r.Ou == "PC" ? "fait sur ce PC" : "fait sur " + r.Ou);
            if (!string.IsNullOrEmpty(r.Destination)) morceaux.Add("envoyé : " + r.Destination);
            if (!string.IsNullOrEmpty(r.Note)) morceaux.Add(r.Note);
            var texte = string.Join(" · ", morceaux);
            return char.ToUpper(texte[0]) + texte.Substring(1);
        }

        // ================================================================ page Outils PDF

        void AjouterPdf_Click(object sender, RoutedEventArgs e) => AjouterPdf(ChoisirFichiers("PDF|*.pdf"));

        void AjouterPdf(IEnumerable<string> chemins)
        {
            foreach (var c in Deplier(chemins))
                if (Formats.Ext(c) == "pdf" && !_pdfs.Contient(c)) _pdfs.Add(new FichierVM(c));
        }

        void ViderPdf_Click(object sender, RoutedEventArgs e) { if (!_occupe) _pdfs.Clear(); }

        void Monter_Click(object sender, RoutedEventArgs e) => Deplacer(sender, -1);
        void Descendre_Click(object sender, RoutedEventArgs e) => Deplacer(sender, 1);

        void Deplacer(object sender, int sens)
        {
            if (!((sender as FrameworkElement)?.Tag is FichierVM f)) return;
            var i = _pdfs.IndexOf(f);
            var j = i + sens;
            if (i < 0 || j < 0 || j >= _pdfs.Count) return;
            _pdfs.Move(i, j);
        }

        async void Outil(TextBlock statut, Button montrer, string enCours, Func<CancellationToken, string> travail)
        {
            if (_occupe) return;
            Occuper(true);
            statut.Foreground = (Brush)FindResource("MutedBrush");
            statut.Text = enCours;
            montrer.Visibility = Visibility.Collapsed;
            _annulation = new CancellationTokenSource();
            var jeton = _annulation.Token;
            try
            {
                var res = await Task.Run(() => travail(jeton));
                _dernierResultatOutil = res;
                statut.Foreground = (Brush)FindResource("SuccessBrush");
                statut.Text = "Terminé : " + Path.GetFileName(res.TrimEnd('\\'));
                montrer.Visibility = Visibility.Visible;
            }
            catch (OperationCanceledException) { statut.Text = "Annulé."; }
            catch (Exception ex)
            {
                if (!(ex is ErreurRsolve)) Journal.Erreur("Outil", ex);
                statut.Foreground = (Brush)FindResource("DangerBrush");
                statut.Text = Message(ex);
            }
            finally { Occuper(false); }
        }

        void MontrerOutil_Click(object sender, RoutedEventArgs e) => Montrer(_dernierResultatOutil);

        List<string> PdfsOuErreur(int minimum)
        {
            var l = _pdfs.Select(f => f.Chemin).ToList();
            if (l.Count < minimum)
            {
                TextePdf.Foreground = (Brush)FindResource("WarningBrush");
                TextePdf.Text = minimum > 1 ? "Ajoute au moins " + minimum + " PDF." : "Ajoute un PDF.";
                return null;
            }
            return l;
        }

        /// <summary>Écrit dans un fichier temporaire puis range le résultat à côté du premier PDF.</summary>
        static string ProduireACote(string source, string suffixe, Func<string, string> ecrire)
        {
            var tmp = AppPaths.NouveauDossierTemp();
            try
            {
                var produit = ecrire(Path.Combine(tmp, "resultat.pdf"));
                var dest = AppPaths.CheminLibre(Path.GetDirectoryName(source), Path.GetFileNameWithoutExtension(source) + suffixe, "pdf");
                Livraison.DeplacerOuCopier(produit, dest);
                return dest;
            }
            finally { AppPaths.Supprimer(tmp); }
        }

        void PdfFusionner_Click(object sender, RoutedEventArgs e)
        {
            var l = PdfsOuErreur(2);
            if (l == null) return;
            Outil(TextePdf, BoutonMontrerPdf, "Fusion…", _ => ProduireACote(l[0], " (fusionné)", s => Pdf.Fusionner(l, s)));
        }

        void PdfExtraire_Click(object sender, RoutedEventArgs e)
        {
            var l = PdfsOuErreur(1);
            if (l == null) return;
            var pages = ChampPages.Text;
            Outil(TextePdf, BoutonMontrerPdf, "Extraction…", _ =>
            {
                string dernier = null;
                foreach (var p in l) dernier = ProduireACote(p, " (pages " + pages.Replace(" ", "") + ")", s => Pdf.Extraire(p, pages, s));
                return dernier;
            });
        }

        void PdfDecouper_Click(object sender, RoutedEventArgs e)
        {
            var l = PdfsOuErreur(1);
            if (l == null) return;
            Outil(TextePdf, BoutonMontrerPdf, "Découpage…", _ =>
            {
                string dernier = null;
                foreach (var p in l)
                    dernier = Pdf.Decouper(p, AppPaths.DossierLibre(Path.GetDirectoryName(p), Path.GetFileNameWithoutExtension(p) + " - pages"));
                return dernier;
            });
        }

        void PdfPivoter_Click(object sender, RoutedEventArgs e)
        {
            var l = PdfsOuErreur(1);
            if (l == null) return;
            var degres = int.Parse((string)((Button)sender).Tag);
            Outil(TextePdf, BoutonMontrerPdf, "Rotation…", _ =>
            {
                string dernier = null;
                foreach (var p in l) dernier = ProduireACote(p, " (pivoté)", s => Pdf.Pivoter(p, degres, null, s));
                return dernier;
            });
        }

        void PdfProteger_Click(object sender, RoutedEventArgs e)
        {
            var l = PdfsOuErreur(1);
            if (l == null) return;
            var mdp = ChampMdpPdf.Password;
            Outil(TextePdf, BoutonMontrerPdf, "Protection…", _ =>
            {
                string dernier = null;
                foreach (var p in l) dernier = ProduireACote(p, " (protégé)", s => Pdf.AjouterMotDePasse(p, mdp, s));
                return dernier;
            });
        }

        void PdfDeproteger_Click(object sender, RoutedEventArgs e)
        {
            var l = PdfsOuErreur(1);
            if (l == null) return;
            var mdp = ChampMdpPdf.Password;
            Outil(TextePdf, BoutonMontrerPdf, "Retrait du mot de passe…", _ =>
            {
                string dernier = null;
                foreach (var p in l) dernier = ProduireACote(p, " (sans mot de passe)", s => Pdf.RetirerMotDePasse(p, mdp, s));
                return dernier;
            });
        }

        // ================================================================ page Archives

        void AjouterArchives_Click(object sender, RoutedEventArgs e) => AjouterArchives(ChoisirFichiers());

        void AjouterArchives(IEnumerable<string> chemins)
        {
            foreach (var c in chemins)
                if ((File.Exists(c) || Directory.Exists(c)) && !_archives.Contient(c)) _archives.Add(new FichierVM(c));
        }

        void ViderArchives_Click(object sender, RoutedEventArgs e) { if (!_occupe) _archives.Clear(); }

        void Extraire_Click(object sender, RoutedEventArgs e)
        {
            var l = _archives.Where(f => f.Famille == Famille.Archive).Select(f => f.Chemin).ToList();
            if (l.Count == 0) { TexteArchives.Text = "Ajoute une archive (ZIP, RAR, 7z, TAR, GZ)."; return; }
            var mdp = ChampMdpExtraire.Password;
            Outil(TexteArchives, BoutonMontrerArchive, "Extraction…", jeton =>
            {
                string dernier = null;
                foreach (var a in l)
                {
                    var nom = Path.GetFileNameWithoutExtension(a);
                    if (nom.EndsWith(".tar", StringComparison.OrdinalIgnoreCase)) nom = nom.Substring(0, nom.Length - 4);
                    var dest = AppPaths.DossierLibre(Path.GetDirectoryName(a), nom);
                    try { dernier = Archives.Extraire(a, dest, jeton, mdp); }
                    catch { try { if (Directory.Exists(dest) && !Directory.EnumerateFileSystemEntries(dest).Any()) Directory.Delete(dest); } catch { } throw; }
                }
                return dernier;
            });
        }

        void CreerZip_Click(object sender, RoutedEventArgs e)
        {
            var l = _archives.Select(f => f.Chemin).ToList();
            if (l.Count == 0) { TexteArchives.Text = "Ajoute des fichiers ou des dossiers."; return; }
            var nom = string.IsNullOrWhiteSpace(ChampNomZip.Text) ? "Archive" : ChampNomZip.Text.Trim();
            var mdp = ChampMdpZip.Password;
            Outil(TexteArchives, BoutonMontrerArchive, "Création du ZIP…", jeton =>
            {
                var parent = Path.GetDirectoryName(l[0].TrimEnd('\\'));
                var dest = AppPaths.CheminLibre(parent, nom, "zip");
                var tmp = dest + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp";
                try
                {
                    Archives.CreerZip(l, tmp, mdp, jeton);
                    File.Move(tmp, dest);
                }
                finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
                return dest;
            });
        }

        // ================================================================ page Dossier surveillé

        void MettreAJourSurveille()
        {
            if (CaseSurveille == null) return;
            CaseSurveille.IsChecked = DossierSurveille.Actif;
            ChampDossierSurveille.Text = DossierSurveille.Dossier;
            TexteSurveille.Text = DossierSurveille.Actif
                ? "Actif : « " + DossierSurveille.NomPrereglage + " » sur chaque fichier posé dans le dossier."
                : "Arrêté.";
            if (_zone != null) _zone.Visible = DossierSurveille.Actif || !IsVisible;
        }

        void CaseSurveille_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (CaseSurveille.IsChecked == true) DossierSurveille.Demarrer();
                else DossierSurveille.Arreter();
                DossierSurveille.ActifAuDemarrage = CaseSurveille.IsChecked == true;
            }
            catch (Exception ex)
            {
                MessageBox.Show("Impossible de surveiller ce dossier : " + ex.Message, "Rsolve Convertir", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            MettreAJourSurveille();
        }

        void ChangerSurveille_Click(object sender, RoutedEventArgs e)
        {
            var d = ChoisirDossier("Dossier à surveiller", DossierSurveille.Dossier);
            if (d == null) return;
            DossierSurveille.Dossier = d;
            if (DossierSurveille.Actif) DossierSurveille.Demarrer();
            MettreAJourSurveille();
        }

        void OuvrirSurveille_Click(object sender, RoutedEventArgs e)
        {
            try { Directory.CreateDirectory(DossierSurveille.Dossier); } catch { }
            Proc.Ouvrir(DossierSurveille.Dossier);
        }

        void PrereglageSurveille_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton r && r.Tag is Prereglage p && p.Nom == DossierSurveille.NomPrereglage) r.IsChecked = true;
        }

        void PrereglageSurveille_Checked(object sender, RoutedEventArgs e)
        {
            if (!((sender as RadioButton)?.Tag is Prereglage p) || p.Nom == DossierSurveille.NomPrereglage) return;
            DossierSurveille.NomPrereglage = p.Nom;
            MettreAJourSurveille();
        }

        void CaseDemarrage_Click(object sender, RoutedEventArgs e)
        {
            Demarrage.Actif = CaseDemarrage.IsChecked == true;
            CaseDemarrage.IsChecked = Demarrage.Actif;
        }

        // ================================================================ page Historique

        void ChargerHistorique()
        {
            if (ListeHistoriqueCtl == null) return;
            var l = Historique.Lire();
            ListeHistoriqueCtl.ItemsSource = l;
            HistoriqueVide.Visibility = l.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void MontrerHistorique_Click(object sender, RoutedEventArgs e) => Montrer((sender as FrameworkElement)?.Tag as string);

        void CaseHistorique_Click(object sender, RoutedEventArgs e) => Reglages.Historique = CaseHistorique.IsChecked == true;

        void EffacerHistorique_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show("Effacer tout l'historique ? Les fichiers convertis restent où ils sont.", "Rsolve Convertir",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                Historique.Effacer();
        }

        // ================================================================ page Réglages

        void ChargerReglages()
        {
            ChampLabAdresse.Text = Reglages.LabAdresse;
            ChampLabCle.Password = Reglages.LabCle;
            ChampSamba.Text = Reglages.SambaDossier;
            ChampPaperless.Text = Reglages.PaperlessAdresse;
            ChampPaperlessJeton.Password = Reglages.PaperlessJeton;
            switch (Reglages.Mode)
            {
                case Infra.ModeLab.LabDabord: ModeLab.IsChecked = true; break;
                case Infra.ModeLab.PcUniquement: ModePcSeul.IsChecked = true; break;
                default: ModePc.IsChecked = true; break;
            }
        }

        void Mode_Checked(object sender, RoutedEventArgs e)
        {
            if (ModePcSeul == null) return;
            Reglages.Mode = ModePcSeul.IsChecked == true ? Infra.ModeLab.PcUniquement
                          : ModeLab.IsChecked == true ? Infra.ModeLab.LabDabord : Infra.ModeLab.PcDabord;
            MettreAJourLab();
        }

        async void EnregistrerLab_Click(object sender, RoutedEventArgs e)
        {
            Reglages.LabAdresse = ChampLabAdresse.Text;
            Reglages.LabCle = ChampLabCle.Password;
            TexteLabTest.Foreground = (Brush)FindResource("MutedBrush");
            TexteLabTest.Text = "Test de la connexion…";
            var erreur = await Task.Run(() => Lab.Instance.Actualiser());
            if (erreur == null)
            {
                TexteLabTest.Foreground = (Brush)FindResource("SuccessBrush");
                TexteLabTest.Text = "Connecté à Rsolve Convertir Serveur " + Lab.Instance.Version + ".";
            }
            else
            {
                TexteLabTest.Foreground = (Brush)FindResource("DangerBrush");
                TexteLabTest.Text = erreur;
            }
        }

        void ParcourirSamba_Click(object sender, RoutedEventArgs e)
        {
            var d = ChoisirDossier("Dossier du partage du lab", ChampSamba.Text);
            if (d != null) ChampSamba.Text = d;
        }

        async void EnregistrerSamba_Click(object sender, RoutedEventArgs e)
        {
            var chemin = ChampSamba.Text.Trim();
            Reglages.SambaDossier = chemin;
            TexteSamba.Foreground = (Brush)FindResource("MutedBrush");
            TexteSamba.Text = "Test…";
            var erreur = await Task.Run(() =>
            {
                if (chemin.Length == 0) return null;
                var refus = ReseauPrive.VerifierChemin(chemin);
                if (refus != null) return refus;
                try
                {
                    Directory.CreateDirectory(chemin);
                    var test = Path.Combine(chemin, ".rsolve-" + Guid.NewGuid().ToString("N"));
                    File.WriteAllText(test, "");
                    File.Delete(test);
                    return null;
                }
                catch (Exception ex) { return "Écriture impossible : " + ex.Message; }
            });
            TexteSamba.Foreground = (Brush)FindResource(erreur == null ? "SuccessBrush" : "DangerBrush");
            TexteSamba.Text = erreur ?? (chemin.Length == 0 ? "Partage retiré." : "Partage accessible en écriture.");
        }

        async void EnregistrerPaperless_Click(object sender, RoutedEventArgs e)
        {
            Reglages.PaperlessAdresse = ChampPaperless.Text;
            Reglages.PaperlessJeton = ChampPaperlessJeton.Password;
            TextePaperless.Foreground = (Brush)FindResource("MutedBrush");
            TextePaperless.Text = "Test…";
            var erreur = await Task.Run(() => Livraison.TesterPaperless());
            TextePaperless.Foreground = (Brush)FindResource(erreur == null ? "SuccessBrush" : "DangerBrush");
            TextePaperless.Text = erreur ?? "Paperless répond, jeton accepté.";
        }

        void MettreAJourMoteurs()
        {
            var cap = Aiguillage.Capacites;
            var office = new List<string>();
            if (cap.Word) office.Add("Word");
            if (cap.Excel) office.Add("Excel");
            if (cap.PowerPoint) office.Add("PowerPoint");
            var formatsCles = new[] { "heic", "webp", "avif", "dng", "psd", "svg" }.Where(cap.LitImage).Select(x => x.ToUpperInvariant());
            TexteMoteurs.Text =
                "Images : " + cap.ImagesLues.Count + " formats lus, dont " + string.Join(", ", formatsCles) + "\n" +
                "PDF en images : " + (cap.RenduPdf ? "moteur PDF de Windows" : "indisponible (Windows 10 ou 11 requis)") + "\n" +
                "Office : " + (office.Count > 0 ? string.Join(", ", office) + " (conversions bureautique sur ce PC)" : "pas installé (bureautique via Rsolve Lab)") + "\n" +
                "Vidéo et son (ffmpeg) : " + (Media.Disponible ? "installé" : "pas encore installé, téléchargé à la première vidéo") + "\n" +
                "Reconnaissance de texte (OCR) : " + (Local.Ocr.Disponible ? "Windows, " + Local.Ocr.Langue : "aucune langue installée dans Windows");
            BoutonFfmpeg.Visibility = Media.Disponible ? Visibility.Collapsed : Visibility.Visible;
        }

        async void Ffmpeg_Click(object sender, RoutedEventArgs e)
        {
            if (_occupe) return;
            Occuper(true);
            BoutonFfmpeg.IsEnabled = false;
            BarreFfmpeg.Visibility = Visibility.Visible;
            BarreFfmpeg.Value = 0;
            var p = new Progress<double>(v => BarreFfmpeg.Value = v);
            try
            {
                _annulation = new CancellationTokenSource();
                var jeton = _annulation.Token;
                await Task.Run(() => Media.Telecharger(p, jeton));
            }
            catch (Exception ex)
            {
                if (!(ex is ErreurRsolve)) Journal.Erreur("ffmpeg", ex);
                MessageBox.Show(Message(ex), "Rsolve Convertir", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                Occuper(false);
                BoutonFfmpeg.IsEnabled = true;
                BarreFfmpeg.Visibility = Visibility.Collapsed;
                MettreAJourMoteurs();
            }
        }

        void CaseNettoyerDefaut_Click(object sender, RoutedEventArgs e)
        {
            Reglages.NettoyerParDefaut = CaseNettoyerDefaut.IsChecked == true;
            CaseNettoyer.IsChecked = Reglages.NettoyerParDefaut;
        }

        void DossierAppli_Click(object sender, RoutedEventArgs e) => Proc.Ouvrir(AppPaths.Donnees);

        // ================================================================ Rsolve Lab (badge)

        void MettreAJourLab()
        {
            if (TexteLab == null) return;
            var lab = Lab.Instance;
            string texte;
            string couleur;
            if (Reglages.Mode == Infra.ModeLab.PcUniquement) { texte = "PC uniquement"; couleur = "MutedBrush"; }
            else if (!lab.Configure) { texte = "Rsolve Lab non configuré"; couleur = "MutedBrush"; }
            else if (lab.Joignable) { texte = "Rsolve Lab connecté"; couleur = "SuccessBrush"; }
            else { texte = lab.Etat; couleur = "WarningBrush"; }
            TexteLab.Text = texte;
            var b = (Brush)FindResource(couleur);
            PointLab.Fill = b;
            TexteLab.Foreground = couleur == "MutedBrush" ? (Brush)FindResource("MutedBrush") : (Brush)FindResource("TextBrush");
            BadgeLab.Background = (Brush)FindResource(couleur == "SuccessBrush" ? "SuccessSoftBrush" : couleur == "WarningBrush" ? "WarningSoftBrush" : "NeutralSoftBrush");
            MettreAJourFormats();
        }

        // ================================================================ mise à jour de l'appli

        void MontrerMaj(InfoMiseAJour info)
        {
            _maj = info;
            BoutonMaj.Content = "Mettre à jour (" + info.Version + ")";
            BoutonMaj.Visibility = Visibility.Visible;
        }

        async void VerifierMaj_Click(object sender, RoutedEventArgs e)
        {
            var info = await Task.Run(() => MiseAJour.Verifier());
            if (info != null) MontrerMaj(info);
            else MessageBox.Show("Aucune nouvelle version trouvée (version " + MiseAJour.Actuelle + ").\n\nLa mise à jour automatique demande que le repo GitHub soit public.",
                "Rsolve Convertir", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        async void Maj_Click(object sender, RoutedEventArgs e)
        {
            if (_maj == null || _occupe) return;
            BoutonMaj.IsEnabled = false;
            BoutonMaj.Content = "Téléchargement…";
            var erreur = await Task.Run(() => MiseAJour.Appliquer(_maj));
            if (erreur == null)
            {
                _quitter = true;
                Close();
                return;
            }
            BoutonMaj.IsEnabled = true;
            BoutonMaj.Content = "Mettre à jour (" + _maj.Version + ")";
            MessageBox.Show(erreur, "Rsolve Convertir", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        // ================================================================ zone de notification et fermeture

        void CreerZoneNotification()
        {
            System.Drawing.Icon icone;
            try
            {
                using (var s = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/rsolve.ico")).Stream)
                    icone = new System.Drawing.Icon(s);
            }
            catch { icone = System.Drawing.SystemIcons.Application; }
            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add("Ouvrir Rsolve Convertir", null, (s, e) => Afficher());
            menu.Items.Add("Ouvrir le dossier surveillé", null, (s, e) => OuvrirSurveille_Click(null, null));
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add("Quitter", null, (s, e) => Quitter());
            _zone = new WinForms.NotifyIcon { Text = "Rsolve Convertir", Icon = icone, ContextMenuStrip = menu, Visible = false };
            _zone.DoubleClick += (s, e) => Afficher();
            _zone.BalloonTipClicked += (s, e) => Afficher();
        }

        public void ReduireDansLaZone(bool bulle)
        {
            Hide();
            _zone.Visible = true;
            if (bulle && !_bulleMontree)
            {
                _bulleMontree = true;
                _zone.ShowBalloonTip(3000, "Rsolve Convertir", "Toujours actif ici pour le dossier surveillé.", WinForms.ToolTipIcon.Info);
            }
        }

        void Afficher()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Topmost = true;
            Topmost = false;
            _zone.Visible = DossierSurveille.Actif;
        }

        void Notifier(string titre, string texte, bool erreur)
        {
            if (_zone == null) return;
            _zone.Visible = true;
            _zone.ShowBalloonTip(4000, titre, texte, erreur ? WinForms.ToolTipIcon.Warning : WinForms.ToolTipIcon.Info);
        }

        void Quitter()
        {
            _quitter = true;
            Close();
        }

        void Fenetre_Closing(object sender, CancelEventArgs e)
        {
            if (!_quitter && DossierSurveille.Actif)
            {
                e.Cancel = true;
                ReduireDansLaZone(true);
                return;
            }
            if (_occupe && !_quitter)
            {
                if (MessageBox.Show("Une conversion est en cours. Quitter quand même ?", "Rsolve Convertir",
                        MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
            }
            try { _annulation?.Cancel(); } catch { }
            DossierSurveille.Arreter();
            try { _zone.Visible = false; _zone.Dispose(); } catch { }
            Application.Current.Shutdown();
        }
    }
}
