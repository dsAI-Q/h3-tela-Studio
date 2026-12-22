// StudioLook.cs - v0.5.3 暗调渐变背景 + 无边框磨砂卡片 + 黑体
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace TelaStudio
{
    /// <summary>暗调渐变背景（静态），给卡片提供磨砂底图。</summary>
    public static class SmokeFx
    {
        public static bool Enabled { get { return true; } set { } }

        static Bitmap full, blur;
        static int fullW = -1, fullH = -1;
        static Form host;

        public class TintBand
        {
            public Rectangle Rect;
            public Color Color;
            public TintBand(Rectangle r, Color c) { Rect = r; Color = c; }
        }
        static readonly List<TintBand> tints = new List<TintBand>();

        // 按钮的 hover / 按下状态（自绘用；GDI+ 没有 :hover，只能自己记）
        static readonly Dictionary<Control, int> hoverCtl = new Dictionary<Control, int>();
        static readonly Dictionary<Control, int> downCtl = new Dictionary<Control, int>();
        static readonly HashSet<Control> hookedBtn = new HashSet<Control>();

        /// <summary>给按钮挂 hover/按下状态：进入变亮、按下压一层内阴影。</summary>
        public static void HookButton(Button b)
        {
            if (b == null) return;
            lock (hookedBtn)
            {
                if (hookedBtn.Contains(b)) return;
                hookedBtn.Add(b);
            }
            b.MouseEnter += delegate { hoverCtl[b] = 1; b.Invalidate(); };
            b.MouseLeave += delegate { hoverCtl[b] = 0; downCtl[b] = 0; b.Invalidate(); };
            b.MouseDown += delegate { if (b.Enabled) { downCtl[b] = 1; b.Invalidate(); } };
            b.MouseUp += delegate { downCtl[b] = 0; b.Invalidate(); };
            b.EnabledChanged += delegate { hoverCtl[b] = 0; downCtl[b] = 0; b.Invalidate(); };
        }

        static bool IsHover(Control c) { int v; return hoverCtl.TryGetValue(c, out v) && v > 0; }
        static bool IsDown(Control c) { int v; return downCtl.TryGetValue(c, out v) && v > 0; }

        public static void SetTints(IEnumerable<TintBand> list)
        {
            tints.Clear();
            if (list != null) tints.AddRange(list);
            full = null;
            fullW = -1; fullH = -1;
        }

        public static void Attach(Form f)
        {
            host = f;
            full = null;          // 下一帧按新尺寸合成
        }

        static void Ensure()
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

                using (Graphics g = Graphics.FromImage(full))
                {
                    // 主渐变：顶部高级深灰 → 底部近黑
                    using (LinearGradientBrush lg = new LinearGradientBrush(
                        new Rectangle(0, 0, w, h), Color.FromArgb(44, 50, 60), Color.FromArgb(4, 6, 9), 90f))
                        g.FillRectangle(lg, 0, 0, w, h);

                    // 两团很淡的光，避免纯平
                    DrawGlow(g, (int)(w * 0.18), (int)(h * 0.10), (int)(w * 0.55), Color.FromArgb(38, 60, 120, 180));
                    DrawGlow(g, (int)(w * 0.86), (int)(h * 0.82), (int)(w * 0.50), Color.FromArgb(30, 120, 70, 160));

                    foreach (TintBand tb in tints)
                    {
                        using (SolidBrush br = new SolidBrush(Color.FromArgb(tb.Color.A, tb.Color)))
                            g.FillRectangle(br, tb.Rect);
                    }
                }
                using (Graphics gb = Graphics.FromImage(blur))
                {
                    gb.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    gb.DrawImage(full, new Rectangle(0, 0, blur.Width, blur.Height));
                }
            }
        }

        static void DrawGlow(Graphics g, int cx, int cy, int r, Color c)
        {
            if (r <= 0) return;
            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddEllipse(cx - r, cy - r, r * 2, r * 2);
                using (PathGradientBrush br = new PathGradientBrush(path))
                {
                    br.CenterColor = c;
                    br.SurroundColors = new Color[] { Color.FromArgb(0, c) };
                    g.FillEllipse(br, cx - r, cy - r, r * 2, r * 2);
                }
            }
        }

        public static void Paint(Graphics g, Control c)
        {
            if (host == null) return;
            Ensure();
            if (full == null) return;
            try
            {
                Point p = host.PointToClient(c.PointToScreen(Point.Empty));
                Rectangle src = new Rectangle(p.X, p.Y, c.ClientSize.Width, c.ClientSize.Height);
                g.DrawImage(full, new Rectangle(0, 0, c.ClientSize.Width, c.ClientSize.Height), src, GraphicsUnit.Pixel);
            }
            catch { }
        }

        /// <summary>圆角磨砂卡片：模糊底图 + 半透明深色，无边框。</summary>
        public static void DrawGlass(Graphics g, Control c, Rectangle rect, int radius)
        {
            if (host == null) return;
            Ensure();
            if (full == null || blur == null) return;
            try
            {
                Point p = host.PointToClient(c.PointToScreen(Point.Empty));
                using (GraphicsPath path = RoundRect(rect, radius))
                {
                    GraphicsState st = g.Save();
                    g.SetClip(path, CombineMode.Intersect);
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    Rectangle src = new Rectangle(p.X + rect.X, p.Y + rect.Y, rect.Width, rect.Height);
                    Rectangle srcB = new Rectangle(src.X / 14, src.Y / 14,
                        Math.Max(1, src.Width / 14 + 2), Math.Max(1, src.Height / 14 + 2));
                    g.DrawImage(blur, rect, srcB, GraphicsUnit.Pixel);
                    g.Restore(st);
                    g.SetClip(path, CombineMode.Intersect);
                    using (SolidBrush dark = new SolidBrush(Color.FromArgb(120, 9, 13, 19)))
                        g.FillRectangle(dark, rect);
                    g.ResetClip();
                    // 1px 渐变描边：深青 → 深绿，给卡片一层"玻璃边"，不用白色
                    using (GraphicsPath edge = RoundRect(rect, radius))
                    using (LinearGradientBrush lg = new LinearGradientBrush(rect,
                        Color.FromArgb(64, 120, 210, 226), Color.FromArgb(18, 90, 190, 140), 45f))
                    using (Pen pen = new Pen(lg, 1f))
                        g.DrawPath(pen, edge);
                }
            }
            catch { }
        }

        /// <summary>圆角按钮（无边框；深色半透明或强调色）。hover 亮边、按下压内阴影。</summary>
        public static void DrawButton(Graphics g, Button b)
        {
            try
            {
                Paint(g, b);
                Rectangle r = new Rectangle(0, 0, b.Width - 1, b.Height - 1);
                int radius = Math.Min(14, Math.Max(7, b.Height / 2 - 2));
                bool isNav = (b.Tag as string) == "nav";
                Color back = b.BackColor;
                int mx = Math.Max(back.R, Math.Max(back.G, back.B));
                int mn = Math.Min(back.R, Math.Min(back.G, back.B));
                bool accent = (mx - mn) > 45;
                bool hot = b.Enabled && IsHover(b);
                bool press = b.Enabled && IsDown(b);
                if (isNav)
                {
                    // 和导航卡片同一层底色，避免每个按钮出现一块"方底"
                    using (SolidBrush under = new SolidBrush(Color.FromArgb(120, 9, 13, 19)))
                        g.FillRectangle(under, r);
                }
                // 导航项：只有选中（绿色）才画底，其他项不画，避免一排"框"
                if (!isNav || accent)
                {
                    int alpha = accent ? 235 : (hot ? 178 : 150);
                    using (GraphicsPath path = RoundRect(r, radius))
                    using (SolidBrush fill = new SolidBrush(accent
                        ? Color.FromArgb(alpha, back)
                        : Color.FromArgb(alpha, 30, 41, 54)))
                        g.FillPath(fill, path);
                    if (hot)
                    {
                        using (GraphicsPath path = RoundRect(r, radius))
                        using (Pen glow = new Pen(Color.FromArgb(accent ? 150 : 110, 120, 235, 180), 2f))
                            g.DrawPath(glow, path);
                    }
                    if (press)
                    {
                        using (GraphicsPath path = RoundRect(r, radius))
                        using (SolidBrush shade = new SolidBrush(Color.FromArgb(70, 0, 0, 0)))
                            g.FillPath(shade, path);
                        using (Pen top = new Pen(Color.FromArgb(90, 0, 0, 0), 2f))
                            g.DrawLine(top, r.Left + 4, r.Top + 2, r.Right - 4, r.Top + 2);
                    }
                    // 1px 渐变描边（深青 → 深绿），不用白色
                    using (GraphicsPath path = RoundRect(r, radius))
                    using (LinearGradientBrush lg = new LinearGradientBrush(r,
                        Color.FromArgb(accent ? 120 : 46, 130, 225, 200),
                        Color.FromArgb(accent ? 60 : 18, 90, 180, 210), 45f))
                    using (Pen pen = new Pen(lg, 1f))
                        g.DrawPath(pen, path);
                }
                // 导航选中项：左侧高亮条 + 光晕（文字仍从 18px 起排）
                if (isNav && accent)
                {
                    int bh = Math.Max(12, b.Height / 2);
                    Rectangle bar = new Rectangle(8, (b.Height - bh) / 2, 4, bh);
                    try
                    {
                        using (GraphicsPath gp = RoundRect(new Rectangle(bar.X - 3, bar.Y - 3, bar.Width + 6, bar.Height + 6), 5))
                        using (PathGradientBrush pgb = new PathGradientBrush(gp))
                        {
                            pgb.CenterColor = Color.FromArgb(120, 146, 236, 178);
                            pgb.SurroundColors = new Color[] { Color.FromArgb(0, 146, 236, 178) };
                            g.FillPath(pgb, gp);
                        }
                    }
                    catch { }
                    using (SolidBrush bb = new SolidBrush(Color.FromArgb(146, 236, 178)))
                        g.FillRectangle(bb, bar);
                }
                Color txt = b.Enabled ? b.ForeColor : Color.FromArgb(110, 120, 130);
                if (isNav)
                {
                    Rectangle tr = new Rectangle(18, 0, b.Width - 24, b.Height);
                    TextRenderer.DrawText(g, b.Text, b.Font, tr, txt,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                }
                else
                {
                    TextRenderer.DrawText(g, b.Text, b.Font, r, txt,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                }
            }
            catch { }
        }

        public static GraphicsPath RoundRect(Rectangle r, int radius)
        {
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
            try { if (full != null) full.Dispose(); } catch { }
            try { if (blur != null) blur.Dispose(); } catch { }
            full = null; blur = null;
        }
    }

    /// <summary>暗底 + 圆角卡片的容器。</summary>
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
            SmokeFx.DrawGlass(e.Graphics, this, new Rectangle(0, 0, Width - 1, Height - 1), Radius);
        }
    }

    /// <summary>暗底 + 圆角卡片的页签。</summary>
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

    /// <summary>深色主题 + 全界面黑体。</summary>
    public static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(8, 11, 16);
        public static readonly Color PanelBg = Color.FromArgb(16, 21, 28);
        public static readonly Color Field = Color.FromArgb(28, 37, 49);
        public static readonly Color Ink = Color.FromArgb(230, 238, 244);
        public static readonly Color Muted = Color.FromArgb(146, 162, 174);
        public static readonly Color Line = Color.FromArgb(60, 82, 98);
        public static readonly Color BtnBg = Color.FromArgb(32, 44, 57);

        public static readonly string Family = "Microsoft YaHei UI";

        public static void Apply(Control root)
        {
            if (root is Form) root.BackColor = Bg;
            StyleOne(root);
            foreach (Control k in MainForm.Kids(root)) Apply(k);
        }

        /// <summary>裁掉控件最外 1px（用于 FlatStyle 自绘边框）。</summary>
        static void ClampBorder(Control c)
        {
            EventHandler apply = delegate
            {
                try
                {
                    c.Region = new Region(new Rectangle(1, 1, Math.Max(1, c.Width - 2), Math.Max(1, c.Height - 2)));
                }
                catch { }
            };
            apply(null, null);
            c.SizeChanged += apply;
        }

        static bool IsLight(Color c) { return c.GetBrightness() > 0.75f; }        static bool IsDefaultText(Color c) { return c.ToArgb() == Color.Black.ToArgb() || c.ToArgb() == SystemColors.ControlText.ToArgb(); }

        static void ApplyFont(Control c)
        {
            Font f = c.Font;
            if (f == null) return;
            try
            {
                float size = f.Size;
                FontStyle style = f.Style;
                if (c is Button)
                {
                    size = size + 1.5f;             // 按钮字再大一号
                    style |= FontStyle.Bold;        // 加粗
                }
                if (f.FontFamily.Name == Family && Math.Abs(f.Size - size) < 0.01f && f.Style == style) return;
                c.Font = new Font(Family, size, style);
            }
            catch { }
        }

        static void StyleOne(Control c)
        {
            ApplyFont(c);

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
                // FlatStyle 会在客户区里画一圈 1px 边框：把外圈 1px 裁掉
                ClampBorder(cb);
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
            // ListView 默认是白底白表头，落在深色界面上就是一块白板（列表/画廊页原来就是这样）
            if (c is ListView)
            {
                ListView lv = (ListView)c;
                lv.BorderStyle = BorderStyle.None;
                lv.BackColor = Field;
                lv.ForeColor = Ink;
                return;
            }
            if (c is NumericUpDown)
            {
                NumericUpDown n = (NumericUpDown)c;
                n.BorderStyle = BorderStyle.None;
                n.BackColor = Field;
                n.ForeColor = Ink;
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

    /// <summary>深色进度条（系统的 ProgressBar 底色是白的，在暗色界面上像一块白板）。</summary>
    public class DarkBar : Control
    {
        int val, max = 100, min;
        int speed;
        int offset;
        Timer t;

        public DarkBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Color.FromArgb(16, 22, 27);
        }

        public int Maximum { get { return max; } set { max = Math.Max(1, value); Invalidate(); } }
        public int Minimum { get { return min; } set { min = value; Invalidate(); } }
        public int Value { get { return val; } set { val = value; Invalidate(); } }
        public ProgressBarStyle Style { get; set; }

        public int MarqueeAnimationSpeed
        {
            get { return speed; }
            set
            {
                speed = value;
                if (value > 0) StartTimer();
                else { if (t != null) t.Stop(); offset = 0; Invalidate(); }
            }
        }

        void StartTimer()
        {
            if (t == null)
            {
                t = new Timer();
                t.Interval = 33;
                t.Tick += delegate { offset = (offset + 5) % Math.Max(1, Width + 80); Invalidate(); };
            }
            t.Start();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            int w = Width, h = Height;
            using (SolidBrush track = new SolidBrush(Color.FromArgb(18, 40, 32)))
                g.FillRectangle(track, 0, 0, w, h);
            using (SolidBrush fill = new SolidBrush(Color.FromArgb(72, 200, 132)))
            {
                if (Style == ProgressBarStyle.Marquee && speed > 0)
                {
                    int bw = Math.Max(40, w / 4);
                    int x0 = offset - bw;
                    g.FillRectangle(fill, x0, 0, bw, h);
                }
                else
                {
                    int pw = (int)((long)w * (val - min) / Math.Max(1, max - min));
                    if (pw > 0) g.FillRectangle(fill, 0, 0, pw, h);
                }
            }
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            Invalidate();
        }
    }
}
