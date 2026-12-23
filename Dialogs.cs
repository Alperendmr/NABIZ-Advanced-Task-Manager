using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Nabiz
{
    // ---- Temaya uyan iletişim kutuları (4.1) ----
    // Windows'un kendi mesaj kutusu koyu temada bembeyaz açılıyor, düğmeleri de NABIZ'in değil Windows'un dilinde geliyordu.
    static class Dlg
    {
        // Ortak pencere: tema renkleri, koyu başlık çubuğu, Esc ile kapanma
        public static Window Make(Window owner, string title, double width, bool sizeToContent = true, double height = 0)
        {
            double sc = AppSettings.Scale / 100.0;              // arayüz ölçeği kutularda da geçerli
            var w = new Window
            {
                Title = title,
                Width = width * sc,
                ShowInTaskbar = false,
                UseLayoutRounding = true,
                SnapsToDevicePixels = true,
                ResizeMode = sizeToContent ? ResizeMode.NoResize : ResizeMode.CanResize,
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            if (owner != null && owner.IsVisible)
            {
                w.Owner = owner;
                w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                w.FontFamily = owner.FontFamily;
                w.FontSize = owner.FontSize;
                w.Topmost = owner.Topmost;
            }
            if (sizeToContent) w.SizeToContent = SizeToContent.Height;
            else { w.Height = height * sc; w.MinWidth = 420; w.MinHeight = 260; }
            if (sc == 1) TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);        // ana penceredeki gibi net yazı
            w.SetResourceReference(Control.BackgroundProperty, "Bg");
            w.SetResourceReference(Control.ForegroundProperty, "Text");
            w.SourceInitialized += (a, b) =>
            {
                var body = w.Content as FrameworkElement;
                if (sc != 1 && body != null) body.LayoutTransform = new ScaleTransform(sc, sc);
                try
                {
                    int dark = Th.IsDark ? 1 : 0, round = 2;
                    IntPtr h = new WindowInteropHelper(w).Handle;
                    Native.DwmSetWindowAttribute(h, 20, ref dark, 4);
                    Native.DwmSetWindowAttribute(h, 33, ref round, 4);
                }
                catch { }
            };
            w.PreviewKeyDown += (a, b) => { if (b.Key == Key.Escape) { b.Handled = true; w.Close(); } };
            return w;
        }

        public static TextBlock Text(string t, string color = "Text2", double size = 0, bool bold = false)
        {
            var tb = new TextBlock { Text = t, TextWrapping = TextWrapping.Wrap };
            if (size > 0) tb.FontSize = size;
            if (bold) tb.FontWeight = FontWeights.SemiBold;
            tb.SetResourceReference(TextBlock.ForegroundProperty, color);
            return tb;
        }

        // Kutu boşken içinde silik bir ipucu görünür
        public static Grid Hinted(TextBox box, string hint)
        {
            var t = Text(hint, "TextFaint", 12.5);
            t.IsHitTestVisible = false;
            t.TextWrapping = TextWrapping.NoWrap;
            t.TextTrimming = TextTrimming.CharacterEllipsis;
            t.VerticalAlignment = VerticalAlignment.Center;
            t.Margin = new Thickness(14, 0, 10, 0);
            box.TextChanged += (a, b) => t.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var g = new Grid { Margin = box.Margin };
            box.Margin = new Thickness(0);
            g.Children.Add(box);
            g.Children.Add(t);
            return g;
        }

        public static Button Btn(string text, string style, RoutedEventHandler click)
        {
            var b = new Button { Content = Loc.Label(text), Margin = new Thickness(8, 0, 0, 0), MinWidth = 84 };
            if (style != null) b.SetResourceReference(FrameworkElement.StyleProperty, style);
            if (click != null) b.Click += click;
            return b;
        }

        // Windows mesaj kutusuyla aynı kullanım
        public static MessageBoxResult Show(Window owner, string text, string title, MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None)
        {
            var res = buttons == MessageBoxButton.YesNo ? MessageBoxResult.No : buttons == MessageBoxButton.OK ? MessageBoxResult.OK : MessageBoxResult.Cancel;
            var w = Make(owner, title, 470);
            string glyph = image == MessageBoxImage.Question ? "?" : image == MessageBoxImage.None || image == MessageBoxImage.Information ? "i" : "!";
            string color = image == MessageBoxImage.Error ? "hRed" : image == MessageBoxImage.Warning ? "hAmber" : "Accent";

            var badge = new Grid { Width = 36, Height = 36, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 16, 0) };
            var ring = new System.Windows.Shapes.Ellipse { Opacity = 0.16 };
            ring.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, color);
            var g = Text(glyph, color, 19, true);
            g.HorizontalAlignment = HorizontalAlignment.Center;
            g.VerticalAlignment = VerticalAlignment.Center;
            badge.Children.Add(ring);
            badge.Children.Add(g);

            var body = new StackPanel();
            body.Children.Add(Text(title, "TextStrong", 15.5, true));
            var msg = Text(text, "Text2", 13);
            msg.Margin = new Thickness(0, 7, 0, 0);
            msg.LineHeight = 19;
            body.Children.Add(new ScrollViewer { Content = msg, MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

            var top = new DockPanel { Margin = new Thickness(22, 20, 22, 18) };
            DockPanel.SetDock(badge, Dock.Left);
            top.Children.Add(badge);
            top.Children.Add(body);

            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Action<string, MessageBoxResult, string, bool> add = (t, r, style, def) =>
            {
                var b = Btn(Loc.T(t), style, (a, c) => { res = r; w.Close(); });
                b.IsDefault = def;
                row.Children.Add(b);
                if (def) w.Loaded += (a, c) => b.Focus();
            };
            bool risky = image == MessageBoxImage.Warning && buttons != MessageBoxButton.OK;
            if (buttons == MessageBoxButton.OK) add("Tamam", MessageBoxResult.OK, "AccentBtn", true);
            else if (buttons == MessageBoxButton.OKCancel)
            {
                add("Tamam", MessageBoxResult.OK, risky ? "DangerBtn" : "AccentBtn", !risky);
                add("İptal", MessageBoxResult.Cancel, null, risky);
            }
            else
            {
                add("Evet", MessageBoxResult.Yes, risky ? "DangerBtn" : "AccentBtn", !risky);
                add("Hayır", MessageBoxResult.No, null, risky);               // tehlikeli işlemde Enter "Hayır" demektir
                if (buttons == MessageBoxButton.YesNoCancel) add("İptal", MessageBoxResult.Cancel, null, false);
            }
            var foot = new Border { Child = row, Padding = new Thickness(22, 13, 22, 14), BorderThickness = new Thickness(0, 1, 0, 0) };
            foot.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
            foot.SetResourceReference(Border.BackgroundProperty, "SideBg");

            var root = new DockPanel();
            DockPanel.SetDock(foot, Dock.Bottom);
            root.Children.Add(foot);
            root.Children.Add(top);
            w.Content = root;
            if (AppSettings.Anim != 0)
            {
                root.Opacity = 0;
                w.Loaded += (a, b) => root.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(130 * AppSettings.AnimSpeed)));
            }
            w.ShowDialog();
            return res;
        }
    }
}
