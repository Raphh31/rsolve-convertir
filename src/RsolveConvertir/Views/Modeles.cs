using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;
using RsolveConvertir.Core;
using RsolveConvertir.Infra;

namespace RsolveConvertir.Views
{
    public enum EtatFichier { EnAttente, EnCours, Termine, Erreur }

    /// <summary>Un fichier de la liste, tel qu'affiché.</summary>
    public class FichierVM : ObservableObject
    {
        public FichierVM(string chemin)
        {
            Chemin = chemin;
            try { Taille = new FileInfo(chemin).Length; } catch { }
        }

        public string Chemin { get; }
        public long Taille { get; }
        public bool EstDossier => Directory.Exists(Chemin);
        public string Nom => Path.GetFileName(Chemin.TrimEnd('\\'));
        public string Ext => EstDossier ? "" : Formats.Ext(Chemin);
        public Famille Famille => EstDossier ? Famille.Inconnue : Formats.FamilleDe(Chemin);
        public string Badge => EstDossier ? "DOS" : (Ext.Length > 4 ? Ext.Substring(0, 4).ToUpperInvariant() : (Ext.Length == 0 ? "?" : Ext.ToUpperInvariant()));
        public string Infos => EstDossier ? "Dossier" : Formats.NomFamille(Famille) + " · " + Format.Taille(Taille);

        BitmapSource _miniature;
        public BitmapSource Miniature
        {
            get => _miniature;
            set { if (Set(ref _miniature, value)) OnPropertyChanged(nameof(AMiniature)); }
        }
        public bool AMiniature => _miniature != null;

        EtatFichier _etat = EtatFichier.EnAttente;
        public EtatFichier Etat
        {
            get => _etat;
            set
            {
                if (!Set(ref _etat, value)) return;
                OnPropertyChanged(nameof(EnCours));
                OnPropertyChanged(nameof(Termine));
                OnPropertyChanged(nameof(EnErreur));
                OnPropertyChanged(nameof(PeutRetirer));
            }
        }
        public bool EnCours => _etat == EtatFichier.EnCours;
        public bool Termine => _etat == EtatFichier.Termine;
        public bool EnErreur => _etat == EtatFichier.Erreur;
        public bool PeutRetirer => _etat != EtatFichier.EnCours;

        double _progression;
        public double Progression { get => _progression; set => Set(ref _progression, value); }

        bool _indetermine = true;
        public bool Indetermine { get => _indetermine; set => Set(ref _indetermine, value); }

        string _message = "";
        public string Message { get => _message; set => Set(ref _message, value); }

        string _resultat = "";
        public string Resultat
        {
            get => _resultat;
            set { if (Set(ref _resultat, value)) OnPropertyChanged(nameof(AResultat)); }
        }
        public bool AResultat => !string.IsNullOrEmpty(_resultat);

        public void Reinitialiser()
        {
            Etat = EtatFichier.EnAttente;
            Message = "";
            Resultat = "";
            Progression = 0;
            Indetermine = true;
        }
    }

    /// <summary>Pastille « Convertir en … ».</summary>
    public class ChoixFormat
    {
        public string Ext { get; set; }
        public string Libelle => Formats.Libelle(Ext);
        public bool ViaLab { get; set; }
        public string Aide => ViaLab ? "Passe par Rsolve Lab" : "Fait sur ce PC";
    }

    public class ListeFichiers : ObservableCollection<FichierVM>
    {
        public bool Contient(string chemin) => this.Any(f => string.Equals(f.Chemin, chemin, StringComparison.OrdinalIgnoreCase));
    }
}
