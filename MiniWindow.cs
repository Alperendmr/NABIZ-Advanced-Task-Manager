using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Nabiz
{
    // Küçük, her zaman üstte duran özet pencere (Görev Yöneticisi'nin "özet görünüm"ü gibi).
    // Ana pencere gizli olsa da güncellenir; sürükleyerek taşınır, çift tıkla Nabız açılır, sağ tıkla kapanır.
    sealed class MiniWindow : Window
    {
        readonly TextBlock cpu, ram, gpu, disk, net;
        readonly MainWindow main;

        public MiniWindow(MainWindow owner)
        {
            main = owner;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            Title = "NABIZ mini";
            FontFamily = owner.FontFamily;

            var card = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 16, 12), BorderThickness = new Thickness(1) };
            card.SetResourceReference(Border.BackgroundProperty, "CardBg");
            card.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
            // 4.1: gölge ayrı bir katmanda. Efekt yazıların bulunduğu kutuya verilince WPF yazıları resme çevirip bulanıklaştırıyordu.
            var shade = new Border { CornerRadius = new CornerRadius(12), Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 2, Opacity = 0.35 } };
            shade.SetResourceReference(Border.BackgroundProperty, "CardBg");
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            var grid = new Grid { MinWidth = 220 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            cpu = Row(grid, 0, "CPU", "cCpu");
            ram = Row(grid, 1, "RAM", "cRam");
            gpu = Row(grid, 2, "GPU", "cGpu");
            disk = Row(grid, 3, Loc.T("DİSK"), "cDisk");
            net = Row(grid, 4, Loc.T("AĞ"), "cNet");
            card.Child = grid;
            var stack = new Grid { Margin = new Thickness(10) };                    // gölge için boşluk
            stack.Children.Add(shade);
            stack.Children.Add(card);
            Content = stack;

            card.ToolTip = Loc.T("Sürükleyerek taşıyın · çift tık: Nabız'ı aç · sağ tık: kapat");
            MouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount == 2) { main.ShowFromTray(); return; }
                try { DragMove(); } catch { }
                AppSettings.MiniPos = string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0},{1:0}", Left, Top);      // kaldığı yer hatırlanır (4.1)
                AppSettings.Save();
            };
            MouseRightButtonUp += (s, e) => Close();
            Loaded += (s, e) =>
            {
                // En son bırakıldığı yer; yoksa (ya da o ekran artık bağlı değilse) sağ alt köşe, görev çubuğunun üstü
                var wa = SystemParameters.WorkArea;
                double l, t;
                var f = (AppSettings.MiniPos ?? "").Split(',');
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                var ns = System.Globalization.NumberStyles.Float;
                if (f.Length == 2 && double.TryParse(f[0], ns, ci, out l) && double.TryParse(f[1], ns, ci, out t) &&
                    l > SystemParameters.VirtualScreenLeft - 40 && t > SystemParameters.VirtualScreenTop - 40 &&
                    l + ActualWidth < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth + 40 &&
                    t + ActualHeight < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight + 40) { Left = l; Top = t; }
                else { Left = wa.Right - ActualWidth - 8; Top = wa.Bottom - ActualHeight - 8; }
            };
        }

        static TextBlock Row(Grid g, int r, string label, string colorKey)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 3, 14, 3), VerticalAlignment = VerticalAlignment.Center };
            l.SetResourceReference(TextBlock.ForegroundProperty, colorKey);
            var v = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 3, 0, 3), HorizontalAlignment = HorizontalAlignment.Right };
            v.SetResourceReference(TextBlock.ForegroundProperty, "TextStrong");
            Grid.SetRow(l, r); Grid.SetRow(v, r); Grid.SetColumn(v, 1);
            g.Children.Add(l); g.Children.Add(v);
            return v;
        }

        public void Update(string c, string r, string gp, string d, string n)
        {
            if (cpu.Text != c) cpu.Text = c;
            if (ram.Text != r) ram.Text = r;
            if (gpu.Text != gp) gpu.Text = gp;
            if (disk.Text != d) disk.Text = d;
            if (net.Text != n) net.Text = n;
        }
    }
}
