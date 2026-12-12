// StudioLook.cs - v0.5.2 彩色流体背景（鼠标跟随）+ 圆角磨砂玻璃 + 深色主题
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace TelaStudio
{
    /// <summary>
    /// 参考 blog 的 WebGL 流体：低分辨率缓冲里养一批彩色烟团，缓慢漂移，
    /// 鼠标移动时在指针处补几团高饱和色；再合成整窗底图和一张模糊图给卡片做磨砂。
    /// </summary>
    public static class SmokeFx
    {
        public static bool Enabled = true;

        const int BW = 320, BH = 180;
        static Bitmap cur, next, puff, full, blur;
        static int fullW = -1, fullH = -1;
        static Form host;
        static Timer timer;
        static readonly Random rnd = new Random(20261212);
        static float t;
        static Point lastMouse = new Point(-9999, -9999);

        static readonly Color[] Palette = new Color[]
        {
            Color.FromArgb(190, 60, 255),   // 紫
            Color.FromArgb(0, 200, 255),    // 青
            Color.FromArgb(255, 60, 160),   // 洋红
            Color.FromArgb(60, 255, 190),   // 青绿
            Color.FromArgb(255, 160, 60),   // 橙
        };

        public class TintBand
        {
            public Rectangle Rect;
            public Color Color;
            public TintBand(Rectangle r, Color c) { Rect = r; Color = c; }
        }
        static readonly List<TintBand> tints = new List<TintBand>();

        public static void SetTints(IEnumerable<TintBand> list)
        {
            tints.Clear();
            if (list != null) tints.AddRange(list);
            full = null;   // 尺寸/色带变了，下一帧重合成
            fullW = -1; fullH = -1;
        }

        class Puff
        {
            public float X, Y, R, VX, VY, Life, Age;
            public Color C;
        }
        static readonly List<Puff> puffs = new List<Puff>();

        public static void Attach(Form f)
        {
            host = f;
            if (cur != null) return;
            cur = new Bitmap(BW, BH);
            next = new Bitmap(BW, BH);
            puff = MakePuff(96);
            for (int i = 0; i < 14; i++) puffs.Add(NewPuff(true));
            Compose();
            timer = new Timer();
            timer.Interval = 200;                      // ≈5fps：流体够顺滑，CPU 只占单核一半以内
            timer.Tick += delegate
            {
                if (!Enabled) return;
                FollowMouse();
                Step();
                try { host.Refresh(); } catch { }
            };
            timer.Start();
        }

        static Puff NewPuff(bool anywhere)
        {
            Puff p = new Puff();
            p.X = (float)rnd.NextDouble() * BW;
            p.Y = anywhere ? (float)rnd.NextDouble() * BH : (float)rnd.NextDouble() * BH;
            p.R = 28 + (float)rnd.NextDouble() * 52;
            p.VX = (float)(rnd.NextDouble() * 2 - 1) * 5f;
            p.VY = (float)(rnd.NextDouble() * 2 - 1) * 4f;
            p.Life = 14 + (float)rnd.NextDouble() * 16;
            p.C = Palette[rnd.Next(Palette.Length)];
            return p;
        }

        static void FollowMouse()
        {
            if (host == null) return;
            try
            {
                Point sp = Cursor.Position;
                Point cp = host.PointToClient(sp);
                int dx = cp.X - lastMouse.X, dy = cp.Y - lastMouse.Y;
                if (Math.Abs(dx) + Math.Abs(dy) > 3 && cp.X >= 0 && cp.Y >= 0 && cp.X < BW * 4 && cp.Y < BH * 4)
                {
                    float sx = BW / (float)Math.Max(1, host.ClientSize.Width);
                    float sy = BH / (float)Math.Max(1, host.ClientSize.Height);
                    float px = cp.X * sx, py = cp.Y * sy;
                    for (int i = 0; i < 2; i++)
                    {
                        Puff p = new Puff();
                        p.X = px + (float)(rnd.NextDouble() * 18 - 9);
                        p.Y = py + (float)(rnd.NextDouble() * 18 - 9);
                        p.R = 22 + (float)rnd.NextDouble() * 34;
                        p.VX = dx * 0.12f + (float)(rnd.NextDouble() * 2 - 1) * 6;
                        p.VY = dy * 0.12f + (float)(rnd.NextDouble() * 2 - 1) * 6;
                        p.Life = 12 + (float)rnd.NextDouble() * 10;
                        p.Age = 3;                       // 出生就亮一点
                        p.C = Palette[rnd.Next(Palette.Length)];
                        puffs.Add(p);
                    }
                    lastMouse = cp;
                }
            }
            catch { }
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
                    br.CenterColor = Color.FromArgb(255, 255, 255, 255);
                    br.SurroundColors = new Color[] { Color.FromArgb(0, 255, 255, 255) };
                    br.CenterPoint = new PointF(size * 0.5f, size * 0.5f);
                    g.FillEllipse(br, 0, 0, size, size);
                }
            }
            return b;
        }

        static void Step()
        {
            t += 0.05f;
            using (Graphics g = Graphics.FromImage(next))
            {
                g.Clear(Color.Transparent);
                g.CompositingMode = CompositingMode.SourceOver;
                g.InterpolationMode = InterpolationMode.Bilinear;

                using (ImageAttributes ia = new ImageAttributes())
                {
                    ColorMatrix cm = new ColorMatrix();
                    cm.Matrix33 = 0.94f;
                    ia.SetColorMatrix(cm);
                    g.DrawImage(cur, new Rectangle(0, 0, BW, BH), 0, 0, BW, BH, GraphicsUnit.Pixel, ia);
                }

                for (int i = puffs.Count - 1; i >= 0; i--)
                {
                    Puff p = puffs[i];
                    p.Age += 0.05f;
                    p.X += (p.VX + (float)Math.Sin(t * 0.7 + i) * 4f) * 0.9f;
                    p.Y += (p.VY + (float)Math.Cos(t * 0.5 + i) * 3f) * 0.9f;
                    if (p.X < -60) p.X = BW + 40;
                    if (p.X > BW + 60) p.X = -40;
                    if (p.Y < -60) p.Y = BH + 40;
                    if (p.Y > BH + 60) p.Y = -40;
                    if (p.Age > p.Life) { puffs.RemoveAt(i); continue; }
                    float life = 1f - p.Age / p.Life;
                    float a = life * 0.78f;
                    int sz = (int)(p.R * 2);
                    using (ImageAttributes ia2 = new ImageAttributes())
                    {
                        ColorMatrix cm2 = new ColorMatrix();
                        cm2.Matrix00 = p.C.R / 255f;
                        cm2.Matrix11 = p.C.G / 255f;
                        cm2.Matrix22 = p.C.B / 255f;
                        cm2.Matrix33 = a;
                        ia2.SetColorMatrix(cm2);
                        g.DrawImage(puff, new Rectangle((int)(p.X - p.R), (int)(p.Y - p.R), sz, sz),
                            0, 0, puff.Width, puff.Height, GraphicsUnit.Pixel, ia2);
                    }
                }
                while (puffs.Count < 16) puffs.Add(NewPuff(false));
            }
            Bitmap tmp = cur; cur = next; next = tmp;
            Compose();
        }

        static void Compose()
        {
            if (host == null) return;
            int w = host.ClientSize.Width, h = host.ClientSize.Height;
            if (w <= 0 || h <= 0) return;
            if (full == null || w != fullW || h != fullH)
            {
                try { if (full != null) full.Dispose(); } catch { }
                try { if (blur != null) blur.Dispose(); } catch { }
                full = new Bitmap(w, h);
                blur = new Bitmap(Math.Max(1, w / 14), Math.Max(1, h / 14));
                fullW = w; fullH = h;
            }
            using (Graphics g = Graphics.FromImage(full))
            {
                g.Clear(Theme.Bg);
                using (LinearGradientBrush lg = new LinearGradientBrush(
                    new Rectangle(0, 0, w, h), Color.FromArgb(12, 16, 22), Color.FromArgb(6, 8, 12), 90f))
                    g.FillRectangle(lg, 0, 0, w, h);
                foreach (TintBand tb in tints)
                {
                    using (SolidBrush br = new SolidBrush(tb.Color))
                        g.FillRectangle(br, tb.Rect);
                }
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                using (ImageAttributes ia = new ImageAttributes())
                {
                    ColorMatrix cm = new ColorMatrix();
                    cm.Matrix33 = 1.0f;            // 彩色流体整体浓度
                    ia.SetColorMatrix(cm);
                    g.DrawImage(cur, new Rectangle(0, 0, w, h), 0, 0, cur.Width, cur.Height, GraphicsUnit.Pixel, ia);
                }
            }
            using (Graphics gb = Graphics.FromImage(blur))
            {
                gb.InterpolationMode = InterpolationMode.HighQualityBilinear;
                gb.DrawImage(full, new Rectangle(0, 0, blur.Width, blur.Height));
            }
        }

        public static void Paint(Graphics g, Control c)
        {
            if (full == null || host == null) return;
            try
            {
                Point p = host.PointToClient(c.PointToScreen(Point.Empty));
                Rectangle src = new Rectangle(p.X, p.Y, c.ClientSize.Width, c.ClientSize.Height);
                g.DrawImage(full, new Rectangle(0, 0, c.ClientSize.Width, c.ClientSize.Height), src, GraphicsUnit.Pixel);
            }
            catch { }
        }

        /// <summary>圆角磨砂卡片：背后模糊图 + 半透明深色 + 细亮边。</summary>
        public static void DrawGlass(Graphics g, Control c, Rectangle rect, int radius)
        {
            if (full == null || blur == null || host == null) return;
            try
            {
                Point p = host.PointToClient(c.PointToScreen(Point.Empty));
                using (GraphicsPath path = RoundRect(rect, radius))
                {
                    GraphicsState st = g.Save();
                    g.SetClip(path, CombineMode.Intersect);
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    // 只取卡片覆盖的那一小块模糊图，避免每张卡片都重绘整窗
                    Rectangle src = new Rectangle(p.X + rect.X, p.Y + rect.Y, rect.Width, rect.Height);
                    Rectangle srcB = new Rectangle(src.X / 14, src.Y / 14, Math.Max(1, src.Width / 14 + 2), Math.Max(1, src.Height / 14 + 2));
                    g.DrawImage(blur, rect, srcB, GraphicsUnit.Pixel);
                    g.Restore(st);
                    g.SetClip(path, CombineMode.Intersect);
                    using (SolidBrush dark = new SolidBrush(Color.FromArgb(142, 9, 14, 20)))
                        g.FillRectangle(dark, rect);
                    using (LinearGradientBrush sheen = new LinearGradientBrush(
                        new Rectangle(rect.X, rect.Y, rect.Width, Math.Max(1, rect.Height / 2)),
                        Color.FromArgb(20, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                        g.FillRectangle(sheen, new Rectangle(rect.X, rect.Y, rect.Width, rect.Height / 2));
                    g.ResetClip();
                    using (Pen pen = new Pen(Color.FromArgb(64, 150, 190, 210), 1f))
                        g.DrawPath(pen, path);
                }
            }
            catch { }
        }

        /// <summary>圆角玻璃按钮（在按钮的 Paint 事件里调用，先铺底图再画圆角，四角才不会露出黑方块）。</summary>
        public static void DrawButton(Graphics g, Button b)
        {
            try
            {
                Paint(g, b);
                Rectangle r = new Rectangle(0, 0, b.Width - 1, b.Height - 1);
                int radius = Math.Min(12, Math.Max(6, b.Height / 2 - 2));
                Color back = b.BackColor;
                int mx = Math.Max(back.R, Math.Max(back.G, back.B));
                int mn = Math.Min(back.R, Math.Min(back.G, back.B));
                bool accent = (mx - mn) > 45;            // 绿色/彩色按钮保留强调色
                using (GraphicsPath path = RoundRect(r, radius))
                {
                    using (SolidBrush fill = new SolidBrush(accent
                        ? Color.FromArgb(230, back)
                        : Color.FromArgb(170, 26, 36, 47)))
                        g.FillPath(fill, path);
                    using (Pen pen = new Pen(Color.FromArgb(accent ? 120 : 70, 160, 200, 220), 1f))
                        g.DrawPath(pen, path);
                }
                Color txt = b.Enabled ? b.ForeColor : Color.FromArgb(110, 120, 130);
                TextRenderer.DrawText(g, b.Text, b.Font, r, txt,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
            catch { }
        }

        public static GraphicsPath RoundRect(Rectangle r, int radius)        {
            GraphicsPath p = new GraphicsPath();
            int d = Math.Max(2, radius * 2);
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Stop()
        {
            try { if (timer != null) timer.Stop(); } catch { }
            try { if (full != null) full.Dispose(); } catch { }
            try { if (blur != null) blur.Dispose(); } catch { }
            full = null; blur = null;
        }
    }

    /// <summary>深色底 + 圆角玻璃卡片的面板。</summary>
    public class SmokeSurface : Panel
    {
        public int Radius = 16;

        public SmokeSurface()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            SmokeFx.Paint(e.Graphics, this);
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            SmokeFx.DrawGlass(e.Graphics, this, r, Radius);
        }
    }

    /// <summary>深色底 + 圆角玻璃卡片的页签。</summary>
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
            SmokeFx.DrawGlass(e.Graphics, this, new Rectangle(0, 0, Width - 1, Height - 1), 14);
        }
    }

    /// <summary>深色主题（配合彩色流体底，控件用柔和的玻璃色而不是纯黑）。</summary>
    public static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(8, 11, 16);
        public static readonly Color PanelBg = Color.FromArgb(16, 21, 28);
        public static readonly Color Field = Color.FromArgb(26, 35, 46);
        public static readonly Color Ink = Color.FromArgb(226, 236, 243);
        public static readonly Color Muted = Color.FromArgb(140, 158, 170);
        public static readonly Color Line = Color.FromArgb(60, 82, 98);
        public static readonly Color BtnBg = Color.FromArgb(30, 42, 54);

        public static void Apply(Control root)
        {
            if (root is Form) root.BackColor = Bg;
            StyleOne(root);
            foreach (Control k in root.Controls) Apply(k);
        }

        static bool IsLight(Color c) { return c.GetBrightness() > 0.75f; }
        static bool IsDefaultText(Color c) { return c.ToArgb() == Color.Black.ToArgb() || c.ToArgb() == SystemColors.ControlText.ToArgb(); }

        static void StyleOne(Control c)
        {
            if (c is Label)
            {
                Label l = (Label)c;
                if (IsDefaultText(l.ForeColor)) l.ForeColor = Ink;
                else if (l.ForeColor.GetBrightness() < 0.55f) l.ForeColor = ControlPaint.Light(l.ForeColor, 0.45f);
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
                if (c is TextBox) ((TextBox)c).BorderStyle = BorderStyle.None;
                if (c is RichTextBox) ((RichTextBox)c).BorderStyle = BorderStyle.None;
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
                ListBox lb = (ListBox)c;
                lb.BorderStyle = BorderStyle.None;
                lb.BackColor = Field;
                lb.ForeColor = Ink;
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
                b.FlatAppearance.BorderSize = 0;
                if (IsLight(b.BackColor) || b.BackColor == SystemColors.Control) b.BackColor = BtnBg;
                if (b.ForeColor.GetBrightness() < 0.4f) b.ForeColor = Ink;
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
