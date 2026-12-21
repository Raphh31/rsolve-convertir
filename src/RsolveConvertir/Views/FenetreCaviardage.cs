using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace RsolveConvertir.Views
{
    /// <summary>
    /// Écran de caviardage : on dessine des rectangles sur ce qu'il faut cacher, page par page.
    /// Les zones sont gardées en proportions de la page (0 à 1).
    /// </summary>
    public class FenetreCaviardage : Window
    {
        readonly List<string> _pages;
        readonly Dictionary<int, List<Rect>> _zones = new Dictionary<int, List<Rect>>();
        readonly Image _image = new Image { Stretch = Stretch.Fill };
        readonly Canvas _calque = new Canvas { Background = Brushes.Transparent, Cursor = Cursors.Cross };
        readonly Grid _surface = new Grid();
        readonly TextBlock _numero = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
        readonly Button _precedente, _suivante, _valider;
        int _page;
        Point _debut;
        Rectangle _enCours;

        public Dictionary<int, List<Rect>> Zones => _zones.Where(z => z.Value.Count > 0).ToDictionary(z => z.Key, z => z.Value);

        public FenetreCaviardage(string nomFichier, List<string> pages)
        {
            _pages = pages;
            Title = "Caviarder : " + nomFichier;
            Width = 1100;
            Height = 780;
            MinWidth = 760;
            MinHeight = 520;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = Res("BgBrush");
            Foreground = Res("TextBrush");
            FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
            FontSize = 13;
            try { Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/rsolve.ico")); } catch { }

            var racine = new DockPanel { Background = Res("BgBrush") };
            var barre = new Border
            {
                Background = Res("SurfaceBrush"),
                BorderBrush = Res("BorderBrush"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(18, 12, 18, 12),
            };
            DockPanel.SetDock(barre, Dock.Top);
            var ligne = new DockPanel();
            var droite = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(droite, Dock.Right);
            var effacer = Bouton("Retirer la dernière", "SecondaryButton", (s, e) => RetirerDerniere());
            var annuler = Bouton("Annuler", "SecondaryButton", (s, e) => { DialogResult = false; });
            _valider = Bouton("Caviarder", "PrimaryButton", (s, e) => { DialogResult = true; });
            effacer.Margin = new Thickness(0, 0, 8, 0);
            annuler.Margin = new Thickness(0, 0, 8, 0);
            droite.Children.Add(effacer);
            droite.Children.Add(annuler);
            droite.Children.Add(_valider);
            ligne.Children.Add(droite);

            var gauche = new StackPanel { Orientation = Orientation.Horizontal };
            _precedente = Bouton("‹", "SecondaryButton", (s, e) => Afficher(_page - 1));
            _suivante = Bouton("›", "SecondaryButton", (s, e) => Afficher(_page + 1));
            _precedente.Padding = _suivante.Padding = new Thickness(12, 5, 12, 5);
            gauche.Children.Add(_precedente);
            gauche.Children.Add(_numero);
            gauche.Children.Add(_suivante);
            ligne.Children.Add(gauche);
            barre.Child = ligne;
            racine.Children.Add(barre);
            var aide = new TextBlock
            {
                Text = "Dessine un rectangle sur ce qu'il faut cacher. Clic sur un rectangle pour le retirer.",
                Style = (Style)Application.Current.FindResource("Muted"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(24, 14, 24, 0),
            };
            DockPanel.SetDock(aide, Dock.Top);
            racine.Children.Add(aide);

            _surface.Children.Add(_image);
            _surface.Children.Add(_calque);
            var cadre = new Border
            {
                Child = new Viewbox { Child = _surface, Stretch = Stretch.Uniform },
                Margin = new Thickness(24, 12, 24, 24),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 0, Opacity = 0.45 },
            };
            racine.Children.Add(cadre);
            Content = racine;

            _calque.MouseLeftButtonDown += Debut;
            _calque.MouseMove += Deplacement;
            _calque.MouseLeftButtonUp += Fin;
            Afficher(0);
        }

        static Brush Res(string cle) => (Brush)Application.Current.FindResource(cle);

        static Button Bouton(string texte, string style, RoutedEventHandler clic)
        {
            var b = new Button { Content = texte, Style = (Style)Application.Current.FindResource(style) };
            b.Click += clic;
            return b;
        }

        void Afficher(int page)
        {
            if (page < 0 || page >= _pages.Count) return;
            _page = page;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(_pages[page]);
            bmp.EndInit();
            bmp.Freeze();
            _image.Source = bmp;
            _surface.Width = bmp.PixelWidth;
            _surface.Height = bmp.PixelHeight;
            _numero.Text = "Page " + (page + 1) + " / " + _pages.Count;
            _precedente.IsEnabled = page > 0;
            _suivante.IsEnabled = page < _pages.Count - 1;
            Redessiner();
        }

        List<Rect> ZonesPage
        {
            get
            {
                if (!_zones.TryGetValue(_page, out var l)) _zones[_page] = l = new List<Rect>();
                return l;
            }
        }

        void Redessiner()
        {
            _calque.Children.Clear();
            foreach (var z in ZonesPage) _calque.Children.Add(Dessin(z));
            var total = _zones.Values.Sum(l => l.Count);
            _valider.Content = total > 0 ? "Caviarder (" + total + (total > 1 ? " zones)" : " zone)") : "Caviarder";
            _valider.IsEnabled = total > 0;
        }

        Rectangle Dessin(Rect z)
        {
            var w = _surface.Width;
            var h = _surface.Height;
            var r = new Rectangle
            {
                Width = z.Width * w,
                Height = z.Height * h,
                Fill = new SolidColorBrush(Color.FromArgb(235, 0, 0, 0)),
                Stroke = Res("AccentBrush"),
                StrokeThickness = Math.Max(2, w / 600),
                Cursor = Cursors.Hand,
                Tag = z,
                ToolTip = "Clic pour retirer cette zone",
            };
            Canvas.SetLeft(r, z.X * w);
            Canvas.SetTop(r, z.Y * h);
            r.MouseLeftButtonDown += (s, e) =>
            {
                ZonesPage.Remove((Rect)((Rectangle)s).Tag);
                Redessiner();
                e.Handled = true;
            };
            return r;
        }

        /// <summary>Ajoute une zone par le code (captures d'écran automatiques).</summary>
        internal void AjouterZone(int page, Rect zone)
        {
            if (!_zones.TryGetValue(page, out var l)) _zones[page] = l = new List<Rect>();
            l.Add(zone);
            if (page == _page) Redessiner();
        }

        void Debut(object sender, MouseButtonEventArgs e)
        {
            _debut = e.GetPosition(_calque);
            _enCours = new Rectangle
            {
                Fill = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)),
                Stroke = Res("AccentBrush"),
                StrokeThickness = Math.Max(2, _surface.Width / 600),
                StrokeDashArray = new DoubleCollection { 3, 2 },
            };
            Canvas.SetLeft(_enCours, _debut.X);
            Canvas.SetTop(_enCours, _debut.Y);
            _calque.Children.Add(_enCours);
            _calque.CaptureMouse();
        }

        void Deplacement(object sender, MouseEventArgs e)
        {
            if (_enCours == null) return;
            var p = Borner(e.GetPosition(_calque));
            Canvas.SetLeft(_enCours, Math.Min(p.X, _debut.X));
            Canvas.SetTop(_enCours, Math.Min(p.Y, _debut.Y));
            _enCours.Width = Math.Abs(p.X - _debut.X);
            _enCours.Height = Math.Abs(p.Y - _debut.Y);
        }

        void Fin(object sender, MouseButtonEventArgs e)
        {
            if (_enCours == null) return;
            _calque.ReleaseMouseCapture();
            var p = Borner(e.GetPosition(_calque));
            var x = Math.Min(p.X, _debut.X);
            var y = Math.Min(p.Y, _debut.Y);
            var w = Math.Abs(p.X - _debut.X);
            var h = Math.Abs(p.Y - _debut.Y);
            _enCours = null;
            if (w >= 4 && h >= 4)
                ZonesPage.Add(new Rect(x / _surface.Width, y / _surface.Height, w / _surface.Width, h / _surface.Height));
            Redessiner();
        }

        Point Borner(Point p) => new Point(Math.Max(0, Math.Min(_surface.Width, p.X)), Math.Max(0, Math.Min(_surface.Height, p.Y)));

        void RetirerDerniere()
        {
            var l = ZonesPage;
            if (l.Count > 0) l.RemoveAt(l.Count - 1);
            Redessiner();
        }
    }
}
