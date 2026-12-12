// StudioLook.cs - v0.5.1 深色界面 + 飘烟背景 + 等比缩放
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace TelaStudio
{
    /// <summary>
    /// 参考 blog 的 WebGL 流体背景，用 GDI+ 做轻量版：低分辨率缓冲区里画烟团，
    /// 上飘 + 缓慢左右摆，再放大铺到窗口。每帧只画 1~2 个烟团，开销很小。
    /// </summary>
    public static class SmokeFx
    {
        public static bool Enabled = true;
        public static Color Tint = Color.FromArgb(200, 226, 240);   // 偏冷白，贴近 blog 的烟
        public static int BaseAlpha = 46;                            // 单团最浓处的不透明度

        const int BW = 480, BH = 270;
        static Bitmap cur, next;
        static Bitmap puff;
        static Bitmap full;                  // 整窗合成图（不透明），面板直接贴它
        static int fullW = -1, fullH = -1;
        static Form host;
        static Timer timer;
        static readonly Random rnd = new Random(20261212);
        static float t;

        public class TintBand
        {
            public Rectangle Rect;
            public Color Color;
            public TintBand(Rectangle r, Color c) { Rect = r; Color = c; }
        }
        static readonly List<TintBand> tints = new List<TintBand>();

        /// <summary>由窗体在布局变化时调用：告诉背景哪些区域要什么底色（顶栏青、导航/广告深色、底栏）。</summary>
        public static void SetTints(IEnumerable<TintBand> list)
        {
            tints.Clear();
            if (list != null) tints.AddRange(list);
            fullW = -1;   // 逼下一帧重合成
        }

        class Puff
        {
            public float X, Y, R, VY, VX, Life, Age, Seed;
        }
        static readonly List<Puff> puffs = new List<Puff>();

        public static void Attach(Form f)
        {
            host = f;
            if (cur != null) return;
            cur = new Bitmap(BW, BH);
            next = new Bitmap(BW, BH);
            puff = MakePuff(128);
            for (int i = 0; i < 10; i++) puffs.Add(NewPuff(true));
            Compose();
            timer = new Timer();
            timer.Interval = 220;                      // ≈4.5fps：烟很慢，够看且 CPU 低
            timer.Tick += delegate
            {
                if (!Enabled) return;
                Step();
                try { host.Refresh(); } catch { }       // 同步整窗重绘，避免帧错位出现色块
            };
            timer.Start();
        }

        static Puff NewPuff(bool anywhere)
        {
            Puff p = new Puff();
            p.X = (float)rnd.NextDouble() * BW;
            p.Y = anywhere ? (float)rnd.NextDouble() * BH : BH + 30;
            p.R = 60 + (float)rnd.NextDouble() * 90;
            p.VY = 6 + (float)rnd.NextDouble() * 10;
            p.VX = (float)(rnd.NextDouble() * 2 - 1) * 3f;
            p.Life = 8 + (float)rnd.NextDouble() * 10;
            p.Seed = (float)rnd.NextDouble() * 6.28f;
            return p;
        }

        static Bitmap MakePuff(int size)
        {
            Bitmap b = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddEllipse(0, 0, size, size);
                using (PathGradientBrush br = new PathGradientBrush(path))
                {
                    br.CenterColor = Color.FromArgb(255, Tint);
                    br.SurroundColors = new Color[] { Color.FromArgb(0, Tint) };
                    br.CenterPoint = new PointF(size * 0.5f, size * 0.5f);
                    g.FillEllipse(br, 0, 0, size, size);
                }
            }
            return b;
        }

        static void Step()
        {
            t += 0.055f;
            using (Graphics g = Graphics.FromImage(next))
            {
                g.Clear(Color.Transparent);
                g.CompositingQuality = CompositingQuality.HighSpeed;
                g.InterpolationMode = InterpolationMode.Bilinear;

                // 上一帧整体上移一点点 + 变淡，形成拖尾
                using (ImageAttributes ia = new ImageAttributes())
                {
                    ColorMatrix cm = new ColorMatrix();
                    cm.Matrix33 = 0.92f;
                    ia.SetColorMatrix(cm);
                    int dx = (int)(Math.Sin(t * 0.5) * 2.2);
                    Rectangle dest = new Rectangle(dx, -2, BW, BH);
                    g.DrawImage(cur, dest, 0, 0, BW, BH, GraphicsUnit.Pixel, ia);
                }

                // 从底部补新烟
                for (int i = 0; i < puffs.Count; i++)
                {
                    Puff p = puffs[i];
                    p.Age += 0.055f;
                    p.X += (p.VX + (float)Math.Sin(t + p.Seed) * 2.4f) * 0.9f;
                    p.Y -= p.VY * 0.55f;
                    p.R += 0.9f;
                    if (p.Y < -p.R || p.Age > p.Life)
                    {
                        puffs[i] = NewPuff(false);
                        continue;
                    }
                    float life = 1f - p.Age / p.Life;
                    float a = life * life * 0.35f;
                    if (a <= 0.01f) continue;
                    int sz = (int)(p.R * 2);
                    using (ImageAttributes ia2 = new ImageAttributes())
                    {
                        ColorMatrix cm2 = new ColorMatrix();
                        cm2.Matrix33 = a;
                        ia2.SetColorMatrix(cm2);
                        g.DrawImage(puff, new Rectangle((int)(p.X - p.R), (int)(p.Y - p.R), sz, sz),
                            0, 0, puff.Width, puff.Height, GraphicsUnit.Pixel, ia2);
                    }
                }
            }
            Bitmap tmp = cur; cur = next; next = tmp;
            Compose();
        }

        /// <summary>把底色、色带和烟合成一张不透明的整窗底图；所有面板都画同一张，避免透明控件重绘时颜色对不上。</summary>
        static void Compose()
        {
            if (host == null) return;
            int w = host.ClientSize.Width, h = host.ClientSize.Height;
            if (w <= 0 || h <= 0) return;
            if (full == null || w != fullW || h != fullH)
            {
                try { if (full != null) full.Dispose(); } catch { }
                full = new Bitmap(w, h);
                fullW = w; fullH = h;
            }
            using (Graphics g = Graphics.FromImage(full))
            {
                g.Clear(Theme.Bg);
                foreach (TintBand t in tints)
                {
                    using (SolidBrush br = new SolidBrush(t.Color))
                        g.FillRectangle(br, t.Rect);
                }
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                using (ImageAttributes ia = new ImageAttributes())
                {
                    ColorMatrix cm = new ColorMatrix();
                    cm.Matrix33 = 0.32f;      // 烟只做很淡的一层，别把深色底洗白
                    ia.SetColorMatrix(cm);
                    g.DrawImage(cur, new Rectangle(0, 0, w, h), 0, 0, cur.Width, cur.Height, GraphicsUnit.Pixel, ia);
                }
            }
        }

        /// <summary>在控件背景里贴整窗合成图（只贴控件自己那一小块，避免每个标签都重绘整窗）。</summary>
        public static void Paint(Graphics g, Control c)
        {
            if (!Enabled || full == null || host == null) return;
            try
            {
                Point p = host.PointToClient(c.PointToScreen(Point.Empty));
                Rectangle src = new Rectangle(p.X, p.Y, c.ClientSize.Width, c.ClientSize.Height);
                Rectangle dst = new Rectangle(0, 0, c.ClientSize.Width, c.ClientSize.Height);
                g.DrawImage(full, dst, src, GraphicsUnit.Pixel);
            }
            catch { }
        }

        public static void Stop()
        {
            try { if (timer != null) timer.Stop(); } catch { }
            try { if (cur != null) cur.Dispose(); } catch { }
            try { if (next != null) next.Dispose(); } catch { }
            cur = null; next = null;
        }
    }

    /// <summary>深色底 + 烟的面板。</summary>
    public class SmokeSurface : Panel
    {
        public SmokeSurface()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            SmokeFx.Paint(e.Graphics, this);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            SmokeFx.Paint(e.Graphics, this);   // 双保险：背景没画到的区域在这里补齐
        }
    }

    /// <summary>深色底 + 烟的页签。</summary>
    public class SmokeTabPage : TabPage
    {
        public SmokeTabPage(string text) : base(text)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            SmokeFx.Paint(e.Graphics, this);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            SmokeFx.Paint(e.Graphics, this);
        }
    }

    /// <summary>深色主题：递归给控件换配色（保留已经明确指定、且不是黑/白/灰的强调色）。</summary>
    public static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(11, 15, 18);
        public static readonly Color PanelBg = Color.FromArgb(15, 20, 24);
        public static readonly Color Field = Color.FromArgb(18, 24, 29);
        public static readonly Color Ink = Color.FromArgb(208, 222, 229);
        public static readonly Color Muted = Color.FromArgb(126, 143, 151);
        public static readonly Color Line = Color.FromArgb(38, 52, 60);
        public static readonly Color BtnBg = Color.FromArgb(23, 32, 38);

        public static void Apply(Control root)
        {
            Walk(root);
            if (root is Form) root.BackColor = Bg;
        }

        static bool IsLight(Color c) { return c.GetBrightness() > 0.75f; }
        static bool IsDefaultText(Color c) { return c.ToArgb() == Color.Black.ToArgb() || c.ToArgb() == SystemColors.ControlText.ToArgb(); }

        /// <summary>取最近的实心底色（父级可能是深色面板或页签）。</summary>
        static Color Opaque(Control c)
        {
            Control p = c;
            while (p != null)
            {
                Color b = p.BackColor;
                if (b.A == 255 && !IsLight(b)) return b;
                p = p.Parent;
            }
            return PanelBg;
        }

        static void Walk(Control c)
        {
            StyleOne(c);
            foreach (Control k in c.Controls) Walk(k);
        }

        static void StyleOne(Control c)
        {
            if (c is Label)
            {
                Label l = (Label)c;
                if (IsDefaultText(l.ForeColor)) l.ForeColor = Ink;
                else if (l.ForeColor.GetBrightness() < 0.55f) l.ForeColor = ControlPaint.Light(l.ForeColor, 0.45f);
                // 透明：让文字直接坐在烟上；父级（页签/面板）会把同一帧底图再画一遍，不会错位
                l.BackColor = Color.Transparent;
                return;
            }
            if (c is CheckBox || c is RadioButton)
            {
                c.ForeColor = Ink;
                c.BackColor = Color.Transparent;
                return;
            }
            if (c is TextBox || c is RichTextBox)
            {
                c.BackColor = Field;
                c.ForeColor = Ink;
                return;
            }
            if (c is ComboBox)
            {
                ComboBox cb = (ComboBox)c;
                cb.FlatStyle = FlatStyle.Flat;
                cb.BackColor = Field;
                cb.ForeColor = Ink;
                return;
            }
            if (c is ListBox)
            {
                c.BackColor = Field;
                c.ForeColor = Ink;
                return;
            }
            if (c is NumericUpDown)
            {
                c.BackColor = Field;
                c.ForeColor = Ink;
                return;
            }
            if (c is Button)
            {
                Button b = (Button)c;
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderSize = 1;
                b.FlatAppearance.BorderColor = Line;
                if (IsLight(b.BackColor) || b.BackColor == SystemColors.Control)
                {
                    b.BackColor = BtnBg;
                    b.ForeColor = Ink;
                }
                else if (b.ForeColor.GetBrightness() < 0.4f) b.ForeColor = Ink;
                return;
            }
            if (c is PictureBox)
            {
                c.BackColor = PanelBg;
                return;
            }
            if (c is Panel || c is TabPage || c is TabControl || c is Form)
            {
                if (IsLight(c.BackColor)) c.BackColor = PanelBg;
                return;
            }
        }
    }
}
