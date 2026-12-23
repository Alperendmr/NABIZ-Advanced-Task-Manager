using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;

namespace Nabiz
{
    // Dil desteği (Türkçe / İngilizce).
    // Programdaki yazılar Türkçe yazılmıştır; İngilizce seçilince sözlükten (LocData.cs) karşılığı bulunur.
    //  • Loc.T("metin")        : kod içinde üretilen yazılar için
    //  • Loc.Walk(pencere)     : XAML'daki sabit yazıları (başlık, düğme, menü…) çevirir
    //  • {local:Tr metin}      : XAML şablonlarının (satır ayrıntısı gibi) içindeki yazılar için
    public class Loc : Notify
    {
        public static readonly Loc Instance = new Loc();
        public static string Lang = "tr";

        int version;
        public int Version { get { return version; } }

        static Dictionary<string, string> toEn, toTr, foldEn, foldTr;

        // Sözlük ilk çeviride bir kez kurulur. 4.1: kilitli; arka plandaki ölçüm ile arayüz ilk çeviriyi aynı anda isterse biri
        // yarım kurulmuş sözlüğü kullanıp hata verebiliyordu.
        static readonly object initGate = new object();
        static volatile bool inited;

        static void Init()
        {
            if (inited) return;
            lock (initGate)
            {
                if (inited) return;
                toEn = LocData.Build();
                toTr = new Dictionary<string, string>(toEn.Count);
                foreach (var kv in toEn) toTr.TryAdd(kv.Value, kv.Key);
                // Büyük/küçük harf farkını yok sayan eşleşme: "Görevi Sonlandır" da "Görevi sonlandır" gibi çevrilir
                foldEn = new Dictionary<string, string>(toEn.Count);
                foldTr = new Dictionary<string, string>(toEn.Count);
                foreach (var kv in toEn) foldEn.TryAdd(TypeAhead.Fold(kv.Key), kv.Value);
                foreach (var kv in toTr) foldTr.TryAdd(TypeAhead.Fold(kv.Key), kv.Value);
                inited = true;
            }
        }

        public static void SetLang(string lang)
        {
            Lang = lang;
            Instance.version++;
            Instance.Raise("Version");
        }

        // Türkçe metni geçerli dile çevirir (bulamazsa aynen bırakır)
        public static string T(string s)
        {
            if (string.IsNullOrEmpty(s) || Lang != "en") return s;
            Init();
            string r;
            if (toEn.TryGetValue(s, out r)) return r;
            // Sözlükte olmayan metinler (sayılar, işlem adları, ölçüm değerleri) her saniye defalarca sorulur;
            // her seferinde büyük/küçük harf katlaması yapıp çöp üretmesin diye "bulunamadı" olarak hatırlanır.
            if (missEn.ContainsKey(s)) return s;
            if (foldEn.TryGetValue(TypeAhead.Fold(s), out r)) return r;
            if (missEn.Count > 4096) missEn.Clear();
            missEn[s] = 0;
            return s;
        }

        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> missEn =
            new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);

        // Biçim metni çevirir, sonra değerleri yerleştirir
        public static string F(string fmt, params object[] args)
        {
            return string.Format(T(fmt), args);
        }

        // Ekranda şu an görünen metni (hangi dilde olursa olsun) geçerli dile çevirir
        static string Conv(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            Init();
            string r;
            if (Lang == "en")
            {
                if (toEn.TryGetValue(s, out r)) return r;
                return foldEn.TryGetValue(TypeAhead.Fold(s), out r) ? r : s;
            }
            if (toTr.TryGetValue(s, out r)) return r;
            return foldTr.TryGetValue(TypeAhead.Fold(s), out r) ? r : s;
        }

        // ---- Büyük harf düzeni ----
        // Kısa etiketlerde (düğme, menü, sütun başlığı, sayfa başlığı) her kelime büyük harfle başlar:
        // "Görevi sonlandır" → "Görevi Sonlandır", "Show in mini window" → "Show in Mini Window".
        // Cümleler (nokta/soru ile biten ya da uzun metinler), bağlaçlar ve parantez içi adlar olduğu gibi kalır.
        static readonly HashSet<string> smallTr = new HashSet<string> { "ve", "ile", "veya", "ya", "da", "de", "ki", "mi", "mı" };
        static readonly HashSet<string> smallEn = new HashSet<string> { "a", "an", "the", "and", "or", "of", "to", "in", "on", "for", "per", "by", "with", "at", "as", "from", "vs" };

        public static string Label(string s)
        {
            if (string.IsNullOrWhiteSpace(s) || s.Length > 48) return s;
            string t = s.TrimEnd();
            if (t.EndsWith(".") || t.EndsWith("?") || t.EndsWith("!") || t.EndsWith(":")) return s;
            var words = s.Split(' ');
            if (words.Length > 7) return s;
            bool en = Lang == "en";
            var ci = CultureInfo.GetCultureInfo(en ? "en-US" : "tr-TR");
            var small = en ? smallEn : smallTr;
            bool first = true, inPar = false;
            for (int i = 0; i < words.Length; i++)
            {
                string w = words[i];
                if (w.Length == 0) continue;
                // Parantez içi birden çok kelimeyse hepsi olduğu gibi kalır: "Duraklat (askıya al)"
                if (inPar) { if (w.IndexOf(')') >= 0) inPar = false; continue; }
                if (w[0] == '(' && w.IndexOf(')') < 0) { inPar = true; first = false; continue; }
                if (w[0] == '(' || w[0] == '<' || w[0] == '"' || w[0] == '\'' ) { first = false; continue; }   // parantez içi: (resmon), (MB/s)
                int k = 0;
                while (k < w.Length && !char.IsLetterOrDigit(w[k])) k++;                         // ▾, ↓, “ gibi işaretleri atla
                if (k >= w.Length) continue;
                char c = w[k];
                if (char.IsDigit(c)) { first = false; continue; }
                if (w.IndexOf('.', k) > k || w.IndexOf('\\') >= 0) { first = false; continue; }  // dosya adı / yol
                string core = w.Substring(k).ToLower(ci);
                if (!first && small.Contains(core)) continue;
                if (char.IsLower(c)) words[i] = w.Substring(0, k) + char.ToUpper(c, ci) + w.Substring(k + 1);
                first = false;
            }
            return string.Join(" ", words);
        }

        public static string L(string s) { return Label(T(s)); }

        // Ağaçtaki düğme, menü, sütun ve sayfa başlıklarına büyük harf düzenini uygular
        public static void Case(DependencyObject d)
        {
            if (d == null) return;
            var mi = d as MenuItem;
            if (mi != null && mi.Header is string) { string h = (string)mi.Header, r = Label(h); if (r != h) mi.Header = r; }
            var bb = d as System.Windows.Controls.Primitives.ButtonBase;
            if (bb != null && !(bb is CheckBox) && bb.Content is string) { string c = (string)bb.Content, r = Label(c); if (r != c) bb.Content = r; }
            var tb = d as TextBlock;
            if (tb != null && tb.Style != null && tb.Inlines.Count <= 1 && !BindingOperations.IsDataBound(tb, TextBlock.TextProperty)
                && ReferenceEquals(tb.Style, Application.Current.TryFindResource("PageTitle")))
            { string t = tb.Text, r = Label(t); if (r != t) tb.Text = r; }
            var dg = d as DataGrid;
            if (dg != null)
                foreach (var col in dg.Columns)
                    if (col.Header is string) { string h = (string)col.Header, r = Label(h); if (r != h) col.Header = r; }
            var fe = d as FrameworkElement;
            if (fe != null && fe.ContextMenu != null) Case(fe.ContextMenu);
            var kids = new List<object>();
            foreach (object o in LogicalTreeHelper.GetChildren(d)) kids.Add(o);
            foreach (object o in kids)
            {
                var child = o as DependencyObject;
                if (child != null) Case(child);
            }
        }

        // Run / Span parçalarını tek tek çevirir (veriye bağlı parçalar atlanır)
        static void WalkInlines(System.Windows.Documents.InlineCollection inl)
        {
            // Önce kopyası alınır: bir parçanın yazısını değiştirmek TextBlock'un içeriğini değiştirir ve
            // doğrudan dolaşılan koleksiyon "Koleksiyon değiştirildi" hatası verir (3.20'de dil değişince çıkan hata).
            foreach (var x in new List<System.Windows.Documents.Inline>(inl))
            {
                var run = x as System.Windows.Documents.Run;
                if (run != null)
                {
                    if (BindingOperations.IsDataBound(run, System.Windows.Documents.Run.TextProperty)) continue;
                    string t = run.Text, r = Conv(t);
                    if (r != t) run.Text = r;
                    continue;
                }
                var sp = x as System.Windows.Documents.Span;
                if (sp != null) WalkInlines(sp.Inlines);
            }
        }

        // Ağaçtaki tüm sabit yazıları geçerli dile çevirir
        public static void Walk(DependencyObject d)
        {
            if (d == null) return;

            var win = d as Window;
            if (win != null) win.Title = Conv(win.Title);

            var tb = d as TextBlock;
            if (tb != null && tb.Inlines.Count <= 1 && !BindingOperations.IsDataBound(tb, TextBlock.TextProperty))
            {
                string t = tb.Text;
                string r = Conv(t);
                if (r != t) tb.Text = r;
            }
            else if (tb != null && tb.Inlines.Count > 1)
                WalkInlines(tb.Inlines);       // 3.20: birden çok parçalı yazılar ("İŞLEMCİ · MANTIKSAL İŞLEMCİLER" gibi) da çevrilir

            var hd = d as HeaderedItemsControl;
            if (hd != null)
            {
                string h = hd.Header as string;
                if (h != null)
                {
                    string r = Conv(h);
                    if (r != h) hd.Header = r;
                }
            }

            var cc = d as ContentControl;
            if (cc != null)
            {
                string c = cc.Content as string;
                if (c != null)
                {
                    string r = Conv(c);
                    if (r != c) cc.Content = r;
                }
            }

            var fe = d as FrameworkElement;
            if (fe != null)
            {
                string tt = fe.ToolTip as string;
                if (tt != null)
                {
                    string r = Conv(tt);
                    if (r != tt) fe.ToolTip = r;
                }
                else if (fe.ToolTip is DependencyObject)
                    Walk((DependencyObject)fe.ToolTip);   // yazı yerine kutu / TextBlock olan ipuçları
                if (fe.ContextMenu != null) Walk(fe.ContextMenu);
            }

            var dg = d as DataGrid;
            if (dg != null)
            {
                foreach (var col in dg.Columns)
                {
                    string h = col.Header as string;
                    if (h != null)
                    {
                        string r = Conv(h);
                        if (r != h) col.Header = r;
                    }
                }
            }

            // Alt öğeler de kopya üzerinden dolaşılır (çeviri sırasında ağaç değişirse hata vermesin)
            var kids = new List<object>();
            foreach (object o in LogicalTreeHelper.GetChildren(d)) kids.Add(o);
            foreach (object o in kids)
            {
                var child = o as DependencyObject;
                if (child != null) Walk(child);
            }
        }
    }

    // XAML'da şablon içinde kullanılır:  Text="{local:Tr Açıklama}"
    public class TrExtension : MarkupExtension
    {
        public string Key { get; set; }

        public TrExtension() { }
        public TrExtension(string key) { Key = key; }

        public override object ProvideValue(IServiceProvider serviceProvider)
        {
            // Yalnızca düğme içeriği ve menü başlıkları "etiket" sayılır (her kelime büyük harfle);
            // ipuçları ve metinler olduğu gibi çevrilir.
            bool label = false;
            var pvt = serviceProvider == null ? null : serviceProvider.GetService(typeof(IProvideValueTarget)) as IProvideValueTarget;
            var dp = pvt == null ? null : pvt.TargetProperty as DependencyProperty;
            if (dp != null) label = dp.Name == "Content" || dp.Name == "Header";
            var b = new Binding("Version")
            {
                Source = Loc.Instance,
                Mode = BindingMode.OneWay,
                Converter = new TrConverter { Label = label },
                ConverterParameter = Key
            };
            return b.ProvideValue(serviceProvider);
        }
    }

    public class TrConverter : IValueConverter
    {
        public bool Label;

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return Label ? Loc.L(parameter as string) : Loc.T(parameter as string);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
