using System;
using System.Runtime.InteropServices;

namespace Nabiz
{
    // Bildirim alanı (saatin yanı) simgesi: tek tıkla aç, sağ tık menüsü, kullanım ipucu ve uyarı balonları
    sealed class Tray : IDisposable
    {
        System.Windows.Forms.NotifyIcon ni;
        readonly MainWindow w;

        public Tray(MainWindow win) { w = win; }

        public bool Visible { get { return ni != null && ni.Visible; } }

        public void Show(bool on)
        {
            if (on && ni == null) Create();
            if (ni != null) ni.Visible = on;
        }

        void Create()
        {
            ni = new System.Windows.Forms.NotifyIcon { Icon = MakeIcon(), Text = "NABIZ" };
            ni.MouseClick += (s, e) =>
            {
                if (e.Button == System.Windows.Forms.MouseButtons.Left) w.ShowFromTray();
            };
            ni.BalloonTipClicked += (s, e) => w.ShowFromTray();
            BuildMenu();
        }

        // Dil değişince menü yeniden kurulur
        public void BuildMenu()
        {
            if (ni == null) return;
            var old = ni.ContextMenuStrip;
            var menu = new System.Windows.Forms.ContextMenuStrip();
            menu.Items.Add(Loc.T("Nabız'ı aç"), null, (s, e) => w.ShowFromTray());
            menu.Items.Add(Loc.T("Güncellemeyi duraklat / sürdür"), null, (s, e) => w.TogglePauseFromTray());
            menu.Items.Add(Loc.T("Mini pencere"), null, (s, e) => w.ToggleMini());
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add(Loc.T("Çıkış"), null, (s, e) => w.ExitFromTray());
            ni.ContextMenuStrip = menu;
            if (old != null) old.Dispose();
        }

        public void SetText(string t)
        {
            if (ni == null || t == null) return;
            if (t.Length > 63) t = t.Substring(0, 63);              // Windows sınırı
            if (ni.Text != t) ni.Text = t;
        }

        // ---- Canlı CPU simgesi ----
        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr h);
        System.Drawing.Icon appIcon, liveIcon;
        int lastLevel = -2;

        // cpu < 0: normal uygulama simgesi
        public void SetLoad(double cpu)
        {
            if (ni == null) return;
            if (appIcon == null) appIcon = ni.Icon;
            int level = cpu < 0 ? -1 : (int)Math.Round(Math.Max(0, Math.Min(100, cpu)) / 5.0);   // %5 adım: gereksiz yeniden çizim yok
            if (level == lastLevel) return;
            lastLevel = level;
            var old = liveIcon;
            if (level < 0) { ni.Icon = appIcon; liveIcon = null; }
            else
            {
                liveIcon = LoadIcon(level * 5);
                ni.Icon = liveIcon;
            }
            if (old != null) { IntPtr h = old.Handle; old.Dispose(); DestroyIcon(h); }
        }

        static System.Drawing.Icon LoadIcon(double pct)
        {
            int sz = System.Windows.Forms.SystemInformation.SmallIconSize.Width;
            using (var bmp = new System.Drawing.Bitmap(sz, sz))
            {
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.Clear(System.Drawing.Color.Transparent);
                    float r = sz * 0.22f;
                    var rect = new System.Drawing.RectangleF(0.5f, 0.5f, sz - 1.5f, sz - 1.5f);
                    using (var path = Rounded(rect, r))
                    {
                        using (var bg = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 28, 34, 48)))
                            g.FillPath(bg, path);
                        // Doluluk: yeşil → sarı → kırmızı
                        var col = pct < 60 ? System.Drawing.Color.FromArgb(255, 46, 160, 255)
                                : pct < 85 ? System.Drawing.Color.FromArgb(255, 245, 180, 40)
                                : System.Drawing.Color.FromArgb(255, 235, 70, 70);
                        float h = (float)(rect.Height * pct / 100.0);
                        var clip = g.Clip;
                        g.SetClip(path);
                        using (var fb = new System.Drawing.SolidBrush(col))
                            g.FillRectangle(fb, rect.X, rect.Bottom - h, rect.Width, h);
                        g.Clip = clip;
                        using (var pen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(200, 255, 255, 255), Math.Max(1f, sz / 16f)))
                            g.DrawPath(pen, path);
                    }
                }
                return System.Drawing.Icon.FromHandle(bmp.GetHicon());
            }
        }

        static System.Drawing.Drawing2D.GraphicsPath Rounded(System.Drawing.RectangleF r, float rad)
        {
            var p = new System.Drawing.Drawing2D.GraphicsPath();
            float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public void Balloon(string title, string text, bool warn)
        {
            if (ni == null) Create();
            ni.Visible = true;
            ni.ShowBalloonTip(6000, title, text, warn ? System.Windows.Forms.ToolTipIcon.Warning : System.Windows.Forms.ToolTipIcon.Info);
        }

        // Uygulamanın kendi simgesi (Nabiz.ico), bildirim alanı boyutunda; okunamazsa çizilen yedek simge
        static System.Drawing.Icon MakeIcon()
        {
            try
            {
                var sri = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Nabiz.ico"));
                if (sri != null)
                    using (var st = sri.Stream)
                        return new System.Drawing.Icon(st, System.Windows.Forms.SystemInformation.SmallIconSize);
            }
            catch { }
            return DrawIcon();
        }

        static System.Drawing.Icon DrawIcon()
        {
            using (var bmp = new System.Drawing.Bitmap(32, 32))
            {
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.Clear(System.Drawing.Color.Transparent);
                    using (var b = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 61, 139, 253)))
                        g.FillEllipse(b, 1, 1, 30, 30);
                    using (var p = new System.Drawing.Pen(System.Drawing.Color.White, 3f))
                    {
                        p.LineJoin = System.Drawing.Drawing2D.LineJoin.Round;
                        g.DrawLines(p, new[]
                        {
                            new System.Drawing.PointF(5, 17), new System.Drawing.PointF(11, 17), new System.Drawing.PointF(14, 8),
                            new System.Drawing.PointF(18, 25), new System.Drawing.PointF(21, 15), new System.Drawing.PointF(27, 15)
                        });
                    }
                }
                // Simge tutamacı uygulama boyunca bir kez oluşturulur
                return System.Drawing.Icon.FromHandle(bmp.GetHicon());
            }
        }

        public void Dispose()
        {
            if (ni == null) return;
            ni.Visible = false;
            if (ni.ContextMenuStrip != null) ni.ContextMenuStrip.Dispose();
            ni.Dispose();
            ni = null;
        }
    }
}
