using System;
using System.Threading;
using RsolveConvertir.Core;

namespace RsolveConvertir.Local
{
    /// <summary>Le dessin WPF (filigrane, caviardage) doit se faire sur un fil STA.</summary>
    public static class Sta
    {
        public static void Executer(Action action, string contexte)
        {
            Exception erreur = null;
            var fil = new Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { erreur = ex; }
            });
            fil.SetApartmentState(ApartmentState.STA);
            fil.IsBackground = true;
            fil.Start();
            fil.Join();
            if (erreur is ErreurRsolve) throw erreur;
            if (erreur != null) throw new ErreurRsolve(contexte + " : " + erreur.Message, erreur);
        }
    }
}
