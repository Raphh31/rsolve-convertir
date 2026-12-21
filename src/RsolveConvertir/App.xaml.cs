using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using RsolveConvertir.Core;
using RsolveConvertir.Infra;

namespace RsolveConvertir
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            Reseau.Init();
            MiseAJour.NettoyerApresMiseAJour();
            MenuContextuel.Reparer();
            DispatcherUnhandledException += Erreur;
            base.OnStartup(e);

            try { Aiguillage.Detecter(); }
            catch (Exception ex) { Journal.Erreur("Détection des moteurs", ex); }

            if (Program.DossierCapture != null)
            {
                Views.Capture.Demarrer(this, Program.DossierCapture);
                return;
            }

            var fenetre = new MainWindow();
            MainWindow = fenetre;
            if (DossierSurveille.ActifAuDemarrage)
            {
                try { DossierSurveille.Demarrer(); }
                catch (Exception ex) { Journal.Erreur("Dossier surveillé", ex); }
            }
            if (Program.DemarrageDiscret && DossierSurveille.Actif && !Program.AvecFichiers) fenetre.ReduireDansLaZone(false);
            else fenetre.Show();

            Task.Run(() => Lab.Instance.Actualiser());
        }

        protected override void OnExit(ExitEventArgs e)
        {
            // Derniers objets Windows (WinRT) libérés pendant que tout fonctionne encore
            try
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }
            catch { }
            base.OnExit(e);
        }

        void Erreur(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Journal.Erreur("Interface", e.Exception);
            MessageBox.Show("Une erreur inattendue s'est produite :\n\n" + e.Exception.Message +
                            "\n\nLe détail est dans %LOCALAPPDATA%\\Rsolve\\Convertir\\erreurs.log.", "Rsolve Convertir",
                MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        }
    }
}
