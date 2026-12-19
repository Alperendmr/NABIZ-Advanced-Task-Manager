using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Nabiz
{
    // Tabloda adını yazarak satır bulma (Dosya Gezgini gibi):
    //  - harfler 1,2 sn içinde birleşir ("st" → steam), Geri tuşu son harfi siler, Esc temizler
    //  - önce adı yazılanla BAŞLAYANLAR, sonra açıklaması başlayanlar, sonra kelime başı, en son içinde geçenler
    //  - aynı harfe tekrar tekrar basmak o harfle başlayanlar arasında sırayla dolaşır ("sss")
    //  - Türkçe harfler sadeleştirilir: "ş" ile "s", "ı/İ" ile "i" eşleşir
    //  - yazılan, tablonun sağ üstünde küçük bir kutuda görünür
    sealed class TypeAhead
    {
        readonly DataGrid g;
        readonly Func<IEnumerable<object>> source;
        readonly Func<object, string> nameOf;
        readonly Func<object, string[]> extrasOf;
        readonly Func<object, int> prefOf;
        readonly Action<object> select;
        string buf = "";
        DateTime at = DateTime.MinValue;
        Popup pop;
        TextBlock popText;
        DispatcherTimer hide;

        public TypeAhead(DataGrid grid, Func<IEnumerable<object>> source, Func<object, string> nameOf,
                         Func<object, string[]> extrasOf, Func<object, int> prefOf, Action<object> select)
        {
            g = grid;
            this.source = source ?? (() => grid.Items.Cast<object>());
            this.nameOf = nameOf;
            this.extrasOf = extrasOf;
            this.prefOf = prefOf;
            this.select = select ?? DefaultSelect;
            g.PreviewTextInput += OnText;
            g.PreviewKeyDown += OnKey;
        }

        public bool Active { get { return buf.Length > 0 && (DateTime.UtcNow - at).TotalMilliseconds <= 1200; } }

        void DefaultSelect(object o)
        {
            g.SelectedItem = o;
            g.ScrollIntoView(o);
            try { if (g.Columns.Count > 0) g.CurrentCell = new DataGridCellInfo(o, g.Columns[0]); } catch { }
        }

        void OnText(object sender, TextCompositionEventArgs e)
        {
            if (e.OriginalSource is TextBoxBase) return;                 // ayrıntı alanındaki yazı kutularına dokunma
            if (string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
            if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) return;
            var now = DateTime.UtcNow;
            if ((now - at).TotalMilliseconds > 1200) buf = "";
            if (buf.Length == 0 && e.Text == " ") return;                // boşluk tek başına arama başlatmaz
            at = now;
            buf += e.Text;
            e.Handled = true;
            Run();
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            if (e.OriginalSource is TextBoxBase) return;
            if (e.Key == Key.Back && Active)
            {
                buf = buf.Substring(0, buf.Length - 1);
                at = DateTime.UtcNow;
                if (buf.Length > 0) Run(); else HidePop();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && buf.Length > 0)
            {
                buf = "";
                HidePop();
            }
        }

        void Run()
        {
            object hit = Best(source(), buf, nameOf, extrasOf, prefOf, g.SelectedItem);
            ShowPop(buf, hit != null);
            if (hit != null) select(hit);
        }

        // ---- Eşleştirme ----
        public static string Fold(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (char c0 in s)
            {
                char c = c0;
                switch (c)
                {
                    case 'I': case 'İ': case 'ı': c = 'i'; break;
                    case 'Ş': case 'ş': c = 's'; break;
                    case 'Ğ': case 'ğ': c = 'g'; break;
                    case 'Ü': case 'ü': c = 'u'; break;
                    case 'Ö': case 'ö': c = 'o'; break;
                    case 'Ç': case 'ç': c = 'c'; break;
                    default: c = char.ToLowerInvariant(c); break;
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        static int Rank(string qf, string name, string[] extras)
        {
            string nf = Fold(name);
            if (nf.StartsWith(qf, StringComparison.Ordinal)) return 0;
            if (extras != null)
                foreach (var x in extras) if (!string.IsNullOrEmpty(x) && Fold(x).StartsWith(qf, StringComparison.Ordinal)) return 1;
            int i = nf.IndexOf(qf, StringComparison.Ordinal);
            while (i > 0)
            {
                if (!char.IsLetterOrDigit(nf[i - 1])) return 2;            // kelime başı: "microsoft edge" → "edge"
                i = nf.IndexOf(qf, i + 1, StringComparison.Ordinal);
            }
            if (nf.IndexOf(qf, StringComparison.Ordinal) >= 0) return 3;
            return -1;
        }

        public static object Best(IEnumerable<object> items, string q, Func<object, string> nameOf,
                                  Func<object, string[]> extrasOf, Func<object, int> prefOf, object current)
        {
            if (string.IsNullOrEmpty(q)) return null;
            string qf = Fold(q);
            bool cycle = qf.Length > 1 && qf.All(c => c == qf[0]);
            if (cycle) qf = qf.Substring(0, 1);
            var list = new List<Tuple<object, int, int, string, int>>();
            int idx = 0;
            foreach (var o in items)
            {
                string n = nameOf(o) ?? "";
                int r = Rank(qf, n, extrasOf == null ? null : extrasOf(o));
                if (r >= 0 && (!cycle || r == 0)) list.Add(Tuple.Create(o, r, prefOf == null ? 0 : prefOf(o), Fold(n), idx));
                idx++;
            }
            if (list.Count == 0)
            {
                // "sss" gibi tekrarlarda o harfle başlayan yoksa düz aramaya dön
                if (cycle) return Best(items, q.Substring(0, 1), nameOf, extrasOf, prefOf, null);
                return null;
            }
            var ordered = list.OrderBy(t => t.Item2).ThenBy(t => t.Item3).ThenBy(t => t.Item4, StringComparer.Ordinal).ThenBy(t => t.Item5).ToList();
            if (!cycle) return ordered[0].Item1;
            int ci = ordered.FindIndex(t => ReferenceEquals(t.Item1, current));
            // Aynı adı taşıyan satırları (ör. 10 Chrome) atlayarak bir sonraki farklı ada geç
            string curName = ci >= 0 ? ordered[ci].Item4 : null;
            for (int k = 1; k <= ordered.Count; k++)
            {
                var t = ordered[(Math.Max(ci, -1) + k + ordered.Count) % ordered.Count];
                if (curName == null || t.Item4 != curName) return t.Item1;
            }
            return ordered[0].Item1;
        }

        // ---- Yazılan metni gösteren küçük kutu ----
        void ShowPop(string text, bool found)
        {
            if (pop == null)
            {
                popText = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold };
                var b = new Border
                {
                    Child = popText, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 6, 12, 7),
                    BorderThickness = new Thickness(1.5), MinWidth = 90
                };
                b.SetResourceReference(Border.BackgroundProperty, "CardBg");
                b.SetResourceReference(Border.BorderBrushProperty, "Accent");
                b.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.35 };
                pop = new Popup
                {
                    Child = b, PlacementTarget = g, Placement = PlacementMode.Relative, AllowsTransparency = true,
                    StaysOpen = true, IsHitTestVisible = false, Focusable = false
                };
                hide = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
                hide.Tick += (s, e) => HidePop();
            }
            popText.Text = "⌕  " + text + (found ? "" : "   —  " + Loc.T("eşleşme yok"));
            popText.SetResourceReference(TextBlock.ForegroundProperty, found ? "TextStrong" : "Danger");
            pop.Child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            pop.HorizontalOffset = Math.Max(8, g.ActualWidth - pop.Child.DesiredSize.Width - 24);
            pop.VerticalOffset = 40;
            pop.IsOpen = true;
            hide.Stop();
            hide.Start();
        }

        void HidePop()
        {
            if (hide != null) hide.Stop();
            if (pop != null) pop.IsOpen = false;
        }
    }
}
