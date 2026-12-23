using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Nabiz
{
    // Tema yardımcıları: açık / koyu tema arasında geçiş ve tema renklerine kod içinden erişim
    public static class Th
    {
        public static bool IsDark = true;

        // 4.0: tema fırçaları önbellekte. Tablolardaki renk dönüştürücüler her değer değişiminde (saniyede yüzlerce kez)
        // fırçayı uygulamanın tüm kaynak sözlüklerinde arıyordu. Tema / vurgu rengi / kart görünümü değişince önbellek
        // boşaltılır (Invalidate). Yalnızca arayüz iş parçacığında önbellek kullanılır.
        static readonly Dictionary<string, Brush> bcache = new Dictionary<string, Brush>(StringComparer.Ordinal);

        public static void Invalidate() { bcache.Clear(); }

        public static Brush B(string key)
        {
            var app = Application.Current;
            if (app == null) return Brushes.Gray;
            bool ui = app.Dispatcher.CheckAccess();
            Brush b;
            if (ui && bcache.TryGetValue(key, out b)) return b;
            b = app.TryFindResource(key) as Brush ?? Brushes.Gray;
            if (ui && bcache.Count < 512) bcache[key] = b;
            return b;
        }

        // Temanın kendi rengi (uygulama düzeyindeki geçersiz kılmalar yok sayılır)
        public static Color Raw(string key)
        {
            var md = Application.Current.Resources.MergedDictionaries;
            if (md.Count > 0 && md[0].Contains(key))
            {
                var b = md[0][key] as SolidColorBrush;
                if (b != null) return b.Color;
            }
            return C(key);
        }

        public static Color C(string key)
        {
            var b = Application.Current.TryFindResource(key) as SolidColorBrush;
            return b == null ? Colors.Gray : b.Color;
        }

        // mode: "dark", "light" veya "system"
        public static void Apply(string mode)
        {
            bool dark = true;
            if (mode == "light") dark = false;
            else if (mode == "system") dark = !SystemUsesLight();
            IsDark = dark;

            var uri = new Uri("/Nabiz;component/Themes/" + (dark ? "Dark" : "Light") + ".xaml", UriKind.Relative);
            var dict = new ResourceDictionary { Source = uri };
            var md = Application.Current.Resources.MergedDictionaries;
            if (md.Count > 0) md[0] = dict; else md.Add(dict);
            Invalidate();
        }

        internal static bool SystemUsesLight()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k == null ? null : k.GetValue("AppsUseLightTheme");
                    return v != null && Convert.ToInt32(v) == 1;
                }
            }
            catch { return false; }
        }

        // Color -> Windows COLORREF (BGR)
        public static int Bgr(Color c)
        {
            return c.R | (c.G << 8) | (c.B << 16);
        }
    }

    // Pencere genelindeki görsel efekt anahtarları. Pencereye bir kez yazılır, tüm alt öğelere kendiliğinden geçer;
    // stillerdeki tetikleyiciler bunlara bakar (ör. animasyonlar kapalıyken menü kayması olmaz, satır vurgusu
    // kapalıyken şeritli satırların rengi silinmez).
    public static class Fx
    {
        public static readonly DependencyProperty AnimProperty = DependencyProperty.RegisterAttached(
            "Anim", typeof(bool), typeof(Fx), new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.Inherits));
        public static bool GetAnim(DependencyObject d) { return (bool)d.GetValue(AnimProperty); }
        public static void SetAnim(DependencyObject d, bool v) { d.SetValue(AnimProperty, v); }

        public static readonly DependencyProperty RowHoverProperty = DependencyProperty.RegisterAttached(
            "RowHover", typeof(bool), typeof(Fx), new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.Inherits));
        public static bool GetRowHover(DependencyObject d) { return (bool)d.GetValue(RowHoverProperty); }
        public static void SetRowHover(DependencyObject d, bool v) { d.SetValue(RowHoverProperty, v); }
    }

    // "%72" / "72%" gibi yüzde yazısını sayıya çevirir (doluluk çubukları)
    public class PctConv : IValueConverter
    {
        public static readonly PctConv I = new PctConv();

        public static double Parse(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            double v;
            string t = s.Trim().Trim('%').Trim();
            if (!double.TryParse(t, NumberStyles.Float, CultureInfo.CurrentCulture, out v) &&
                !double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return 0;
            return Math.Max(0, Math.Min(100, v));
        }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) { return Parse(value as string); }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) { return Binding.DoNothing; }
    }

    // Doluluğa göre çubuk rengi: normal disk rengi, %75 üstü sarı, %90 üstü kırmızı
    public class UsageBrushConv : IValueConverter
    {
        public static readonly UsageBrushConv I = new UsageBrushConv();

        public static Brush For(double pct)
        {
            return Th.B(pct >= 90 ? "hRed" : pct >= 75 ? "hAmber" : "cDisk");
        }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return For(value is double ? (double)value : PctConv.Parse(value as string));
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) { return Binding.DoNothing; }
    }

    // Değere göre renk verir: düşük = sönük, orta = yeşil/sarı, yüksek = kırmızı (tema rengine uyar)
    public class HeatConverter : IValueConverter
    {
        public static Brush CpuBrush(double v)
        {
            if (v >= 60) return Th.B("hRed");
            if (v >= 25) return Th.B("hAmber");
            if (v >= 3) return Th.B("hGreen");
            return Th.B("hDim");
        }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            double v = value is double ? (double)value : 0;
            if (!AppSettings.Heat) return Th.B("Text");
            switch (parameter as string)
            {
                case "mem":
                    if (v >= 1500) return Th.B("hRed");
                    if (v >= 500) return Th.B("hAmber");
                    if (v >= 100) return Th.B("hPurple");
                    return Th.B("hDim");
                case "io":
                    if (v >= 10) return Th.B("hRed");
                    if (v >= 1) return Th.B("hAmber");
                    if (v >= 0.05) return Th.B("hGreen");
                    return Th.B("hDim");
                default:
                    return CpuBrush(v);
            }
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }

    // Dosya simgelerini Windows'tan alır (önbellekli, arka plan iş parçacığında da çalışır).
    // Simge bulunamazsa uygulamanın baş harfinden renkli bir simge çizilir; böylece hiçbir satır simgesiz kalmaz.
    public static class Icons
    {
        // 4.1: önce önbelleğe bakılır. Eskiden her istekte (saniyede yüzlerce) önce diskte dosya var mı diye soruluyor ve yol
        // küçük harfe çevriliyordu.
        static readonly ConcurrentDictionary<string, ImageSource> byPath = new ConcurrentDictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        static readonly ConcurrentDictionary<string, ImageSource> byName = new ConcurrentDictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        public static ImageSource Get(string path, string name)
        {
            ImageSource ic;
            if (!string.IsNullOrEmpty(path))
            {
                if (byPath.TryGetValue(path, out ic)) return ic;
                bool exists = false;
                try { exists = File.Exists(path); } catch { }
                if (exists) return byPath[path] = FromExe(path) ?? Badge(name);
            }
            if (name == null) name = "";
            if (byName.TryGetValue(name, out ic)) return ic;
            return byName[name] = (name.Length == 0 ? Generic() : null) ?? Badge(name);
        }

        static ImageSource FromExe(string path)
        {
            try
            {
                var small = new IntPtr[1];
                uint n = Native.ExtractIconEx(path, 0, null, small, 1);
                if (n > 0 && small[0] != IntPtr.Zero)
                {
                    try { return FromHIcon(small[0]); }
                    finally { Native.DestroyIcon(small[0]); }
                }
            }
            catch { }
            // 4.1: Mağaza uygulamalarının (Hesap Makinesi, Ayarlar, Fotoğraflar ...) exe dosyasında simge yoktur; logosu paketindedir
            var pk = PackageIcon(path);
            if (pk != null) return pk;
            try
            {
                var fi = new Native.SHFILEINFO();
                Native.SHGetFileInfo(path, 0x80, ref fi, (uint)Marshal.SizeOf(typeof(Native.SHFILEINFO)), Native.SHGFI_ICON | 0x1);
                if (fi.hIcon != IntPtr.Zero)
                {
                    try { return FromHIcon(fi.hIcon); }
                    finally { Native.DestroyIcon(fi.hIcon); }
                }
            }
            catch { }
            return null;
        }

        static ImageSource PackageIcon(string path)
        {
            if (path.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) < 0 && path.IndexOf(@"\SystemApps\", StringComparison.OrdinalIgnoreCase) < 0) return null;
            try
            {
                // Paket klasörü: exe'nin bulunduğu klasörden yukarı doğru, AppxManifest.xml olan ilk klasör
                string dir = Path.GetDirectoryName(path);
                for (int i = 0; i < 5 && dir != null && !File.Exists(Path.Combine(dir, "AppxManifest.xml")); i++) dir = Path.GetDirectoryName(dir);
                if (dir == null || !File.Exists(Path.Combine(dir, "AppxManifest.xml"))) return null;
                string rel = Path.GetRelativePath(dir, path), logo = null, any = null;
                bool mine = false;
                using (var x = System.Xml.XmlReader.Create(Path.Combine(dir, "AppxManifest.xml")))
                    while (logo == null && x.Read())
                    {
                        if (x.NodeType != System.Xml.XmlNodeType.Element) continue;
                        if (x.LocalName == "Application") mine = string.Equals((x.GetAttribute("Executable") ?? "").Replace('/', '\\'), rel, StringComparison.OrdinalIgnoreCase);
                        else if (x.LocalName == "VisualElements")
                        {
                            string l = x.GetAttribute("Square44x44Logo") ?? x.GetAttribute("Square30x30Logo") ?? x.GetAttribute("Square150x150Logo");
                            if (mine) logo = l;
                            if (any == null) any = l;
                        }
                    }
                logo = logo ?? any;
                if (string.IsNullOrEmpty(logo)) return null;
                // "Assets\Logo.png" → gerçek dosyalar: Logo.targetsize-32_altform-unplated.png, Logo.scale-200.png ...
                string full = Path.Combine(dir, logo), ld = Path.GetDirectoryName(full), ln = Path.GetFileNameWithoutExtension(full);
                string best = null;
                int bs = -1;
                foreach (string f in Directory.EnumerateFiles(ld, ln + "*.png"))
                {
                    string q = Path.GetFileNameWithoutExtension(f).Substring(ln.Length).ToLowerInvariant();
                    if (q.Contains("contrast-") || (q.Length > 0 && q[0] != '.')) continue;
                    int sc = (q.Contains("targetsize-32") ? 40 : q.Contains("targetsize-24") ? 34 : q.Contains("targetsize-48") ? 32 : q.Contains("targetsize-16") ? 30 : q.Contains("targetsize-") ? 20
                        : q.Contains("scale-100") ? 14 : q.Contains("scale-") ? 12 : 10) + (q.Contains("altform-unplated") ? 5 : q.Contains("altform-") ? -5 : 0);
                    if (sc > bs) { bs = sc; best = f; }
                }
                if (best == null) return null;
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bi.DecodePixelWidth = 32;
                bi.UriSource = new Uri(best);
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            catch { return null; }
        }

        // Windows'un genel "uygulama" simgesi
        static ImageSource Generic()
        {
            try
            {
                var fi = new Native.SHFILEINFO();
                Native.SHGetFileInfo(".exe", 0x80, ref fi, (uint)Marshal.SizeOf(typeof(Native.SHFILEINFO)),
                    Native.SHGFI_ICON | 0x1 | Native.SHGFI_USEFILEATTRIBUTES);
                if (fi.hIcon != IntPtr.Zero)
                {
                    try { return FromHIcon(fi.hIcon); }
                    finally { Native.DestroyIcon(fi.hIcon); }
                }
            }
            catch { }
            return null;
        }

        static ImageSource FromHIcon(IntPtr h)
        {
            var bs = Imaging.CreateBitmapSourceFromHIcon(h, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            bs.Freeze();
            return bs;
        }

        // Baş harfli renkli simge (renk addan türetilir, her seferinde aynı)
        static ImageSource Badge(string name)
        {
            try
            {
                string t = string.IsNullOrEmpty(name) ? "?" : name.Substring(0, 1).ToUpperInvariant();
                int hash = 17;
                foreach (char c in name ?? "") hash = hash * 31 + c;
                double hue = (hash & 0x7FFFFFFF) % 360;
                Color col = Hsv(hue, 0.55, 0.78);

                var dg = new DrawingGroup();
                dg.Children.Add(new GeometryDrawing(new SolidColorBrush(col), null, new RectangleGeometry(new Rect(0, 0, 16, 16), 4, 4)));
                var ft = new FormattedText(t, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 10.5, Brushes.White, 1.0);
                var geo = ft.BuildGeometry(new Point((16 - ft.Width) / 2, (16 - ft.Height) / 2));
                dg.Children.Add(new GeometryDrawing(Brushes.White, null, geo));
                dg.Freeze();
                var di = new DrawingImage(dg);
                di.Freeze();
                return di;
            }
            catch { return null; }
        }

        static Color Hsv(double h, double s, double v)
        {
            double c = v * s, x = c * (1 - Math.Abs((h / 60.0) % 2 - 1)), m = v - c;
            double r = 0, g = 0, b = 0;
            if (h < 60) { r = c; g = x; }
            else if (h < 120) { r = x; g = c; }
            else if (h < 180) { g = c; b = x; }
            else if (h < 240) { g = x; b = c; }
            else if (h < 300) { r = x; b = c; }
            else { r = c; b = x; }
            return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
        }
    }

    // Seçilen vurgu rengini temaya uygular (tema değişse de korunur)
    public static class Accent
    {
        public static void Apply(string hex)
        {
            Th.Invalidate();                    // önbellekteki fırçalar yeni renklerle yeniden okunsun
            var res = Application.Current.Resources;
            string[] keys = { "Accent", "AccentBtnBg", "CardHoverBorder", "SelBarBorder", "MenuHover", "AccentSoft", "NavChecked", "TitleFg" };
            if (string.IsNullOrEmpty(hex))
            {
                foreach (string k in keys) res.Remove(k);
                return;
            }
            Color c;
            try { c = (Color)ColorConverter.ConvertFromString(hex); }
            catch { return; }

            bool dark = Th.IsDark;
            // Okunabilirlik: vurgu rengi yazı olarak da kullanılır. Açık temada beyaz zemine karşı,
            // koyu temada koyu zemine karşı en az 4.5:1 kontrast olana kadar koyulaştırılır / açılır
            // (ör. sarı ya da açık mavi vurgu, açık temada okunmaz hale gelmez).
            Color txt = dark ? Readable(c, Color.FromRgb(0x0D, 0x11, 0x17), Colors.White)
                             : Readable(c, Colors.White, Colors.Black);
            Color btn = Readable(dark ? Mix(c, Colors.Black, 0.25) : c, Colors.White, Colors.Black);   // üstünde beyaz yazı var
            res["Accent"] = Frozen(txt);
            res["AccentBtnBg"] = Frozen(btn);
            res["CardHoverBorder"] = Frozen(Mix(c, dark ? Colors.Black : Colors.White, 0.15));
            res["SelBarBorder"] = Frozen(Mix(c, dark ? Colors.Black : Colors.White, 0.35));
            res["MenuHover"] = Frozen(Mix(c, dark ? Color.FromRgb(0x1A, 0x22, 0x30) : Colors.White, dark ? 0.7 : 0.78));
            res["AccentSoft"] = Frozen(Mix(c, dark ? Color.FromRgb(0x0D, 0x11, 0x17) : Colors.White, dark ? 0.62 : 0.8));
            res["NavChecked"] = Frozen(Mix(c, dark ? Color.FromRgb(0x0F, 0x14, 0x1B) : Colors.White, dark ? 0.68 : 0.82));
            // Sayfa başlıkları: tek renk; güçlü yazı rengine seçilen vurgudan çok hafif bir ton katılır (okunurluk korunur)
            Color t0 = dark ? Color.FromRgb(0xF4, 0xF8, 0xFD) : Color.FromRgb(0x0F, 0x1B, 0x2D);
            res["TitleFg"] = Frozen(Mix(t0, txt, dark ? 0.14 : 0.18));
        }

        static double Lum(Color c)
        {
            Func<double, double> f = v => { v /= 255.0; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); };
            return 0.2126 * f(c.R) + 0.7152 * f(c.G) + 0.0722 * f(c.B);
        }

        public static double Contrast(Color a, Color b)
        {
            double la = Lum(a), lb = Lum(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        // c rengini, bg zeminine karşı 4.5:1 kontrasta ulaşana dek "toward" rengine doğru kaydırır
        static Color Readable(Color c, Color bg, Color toward)
        {
            for (int i = 0; i < 20 && Contrast(c, bg) < 4.5; i++) c = Mix(c, toward, 0.08);
            return c;
        }

        static SolidColorBrush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        // a rengine b rengini t oranında karıştırır
        static Color Mix(Color a, Color b, double t)
        {
            return Color.FromRgb(
                (byte)(a.R + (b.R - a.R) * t),
                (byte)(a.G + (b.G - a.G) * t),
                (byte)(a.B + (b.B - a.B) * t));
        }
    }

    // Izgara sütun genişliği animasyonu (yan menü daralırken / genişlerken akıcı geçiş)
    public class GridLengthAnimation : System.Windows.Media.Animation.AnimationTimeline
    {
        public static readonly DependencyProperty FromProperty =
            DependencyProperty.Register("From", typeof(double), typeof(GridLengthAnimation));
        public static readonly DependencyProperty ToProperty =
            DependencyProperty.Register("To", typeof(double), typeof(GridLengthAnimation));
        public static readonly DependencyProperty EasingProperty =
            DependencyProperty.Register("Easing", typeof(System.Windows.Media.Animation.IEasingFunction), typeof(GridLengthAnimation));

        public double From { get { return (double)GetValue(FromProperty); } set { SetValue(FromProperty, value); } }
        public double To { get { return (double)GetValue(ToProperty); } set { SetValue(ToProperty, value); } }
        public System.Windows.Media.Animation.IEasingFunction Easing
        {
            get { return (System.Windows.Media.Animation.IEasingFunction)GetValue(EasingProperty); }
            set { SetValue(EasingProperty, value); }
        }

        public override Type TargetPropertyType { get { return typeof(GridLength); } }

        protected override Freezable CreateInstanceCore() { return new GridLengthAnimation(); }

        public override object GetCurrentValue(object defaultOrigin, object defaultDestination, System.Windows.Media.Animation.AnimationClock clock)
        {
            double t = clock.CurrentProgress ?? 1.0;
            var e = Easing;
            if (e != null) t = e.Ease(t);
            return new GridLength(Math.Max(0, From + (To - From) * t));
        }
    }
}
