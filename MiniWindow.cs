using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
            card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 2, Opacity = 0.35 };
            var grid = new Grid { MinWidth = 220 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            cpu = Row(grid, 0, "CPU", "cCpu");
            ram = Row(grid, 1, "RAM", "cRam");
            gpu = Row(grid, 2, "GPU", "cGpu");
            disk = Row(grid, 3, Loc.T("DİSK"), "cDisk");
            net = Row(grid, 4, Loc.T("AĞ"), "cNet");
            card.Child = grid;
            Content = new Border { Padding = new Thickness(10), Child = card };     // gölge için boşluk

            card.ToolTip = Loc.T("Sürükleyerek taşıyın · çift tık: Nabız'ı aç · sağ tık: kapat");
            MouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount == 2) { main.ShowFromTray(); return; }
                try { DragMove(); } catch { }
            };
            MouseRightButtonUp += (s, e) => Close();
            Loaded += (s, e) =>
            {
                // Sağ alt köşe (görev çubuğunun üstü)
                var wa = SystemParameters.WorkArea;
                Left = wa.Right - ActualWidth - 8;
                Top = wa.Bottom - ActualHeight - 8;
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
