// StudioLayout.cs - 响应式：记录设计坐标，按窗口大小等比缩放；窗体背景画烟
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace TelaStudio
{
    public partial class MainForm
    {
        readonly Dictionary<Control, Rectangle> designBounds = new Dictionary<Control, Rectangle>();
        readonly Dictionary<Control, Font> designFonts = new Dictionary<Control, Font>();
        readonly Dictionary<string, Font> fontCache = new Dictionary<string, Font>();
        const int BaseW = 1340, BaseH = 940;
        float curSx = 1f, curSy = 1f;
        System.Windows.Forms.Timer resizeTimer;
        SmokeSurface headPanel, footPanel;
        Control[] tabCover;

        /// <summary>TabControl 的 1px 白边是系统画的，盖四条 2px 背景条最稳。</summary>
        void EnsureTabCover()
        {
            if (tabCover != null || tabs == null) return;
            tabCover = new Control[4];
            for (int i = 0; i < 4; i++)
            {
                BgOverlay o = new BgOverlay();
                o.Parent = this;
                tabCover[i] = o;
            }
            PlaceTabCover();
        }

        void PlaceTabCover()
        {
            if (tabCover == null || tabs == null) return;
            // 白边画在页签显示区（DisplayRectangle）的边上，不是控件外框
            Rectangle d = tabs.DisplayRectangle;
            Rectangle t = new Rectangle(tabs.Left + d.Left, tabs.Top + d.Top, d.Width, d.Height);
            const int w = 3;
            // 顶部整条页签行也盖掉（隐藏了页签标题，这一行本来就是空的，但会画白线）
            tabCover[0].Bounds = new Rectangle(tabs.Left, tabs.Top, tabs.Width, Math.Max(4, d.Top));
            tabCover[1].Bounds = new Rectangle(t.Left - w, t.Top - w, w, t.Height + w * 2);
            tabCover[2].Bounds = new Rectangle(t.Right, t.Top - w, w, t.Height + w * 2);
            tabCover[3].Bounds = new Rectangle(t.Left - w, t.Bottom, t.Width + w * 2, w);
            foreach (Control c in tabCover) { c.Visible = tabs.Visible; c.BringToFront(); }
        }

        void InitResponsive()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            SnapshotLayout(this);
            layoutReady = true;
            Resize += delegate
            {
                if (resizeTimer == null)
                {
                    resizeTimer = new System.Windows.Forms.Timer();
                    resizeTimer.Interval = 60;
                    resizeTimer.Tick += delegate { resizeTimer.Stop(); ApplyLayout(); };
                }
                resizeTimer.Stop();
                resizeTimer.Start();
            };
        }
        bool layoutReady;

        /// <summary>把当前坐标记为设计坐标（之后按窗口大小缩放它）。</summary>
        void SnapshotLayout(Control root)
        {
            foreach (Control c in root.Controls)
            {
                if (c is TabPage)
                {
                    // 页签的矩形由 TabControl 管理，不能手动改，只记里面的控件
                    SnapshotLayout(c);
                    continue;
                }
                designBounds[c] = c.Bounds;
                designFonts[c] = c.Font;
                c.Anchor = AnchorStyles.None;   // 缩放由我们接管，锚定会打架
                SnapshotLayout(c);
            }
        }

        void ApplyLayout()
        {
            if (!layoutReady) return;
            try
            {
                float sx = ClientSize.Width / (float)BaseW;
                float sy = ClientSize.Height / (float)BaseH;
                if (sx < 0.6f) sx = 0.6f;
                if (sy < 0.6f) sy = 0.6f;
                if (Math.Abs(sx - curSx) < 0.004f && Math.Abs(sy - curSy) < 0.004f) return;
                curSx = sx; curSy = sy;
                float fs = Math.Min(sx, sy);

                SuspendLayout();
                foreach (KeyValuePair<Control, Rectangle> kv in designBounds)
                {
                    Control c = kv.Key;
                    if (c == null || c.IsDisposed) continue;
                    Rectangle r = kv.Value;
                    int w = Math.Max(1, (int)Math.Round(r.Width * sx));
                    int h = Math.Max(1, (int)Math.Round(r.Height * sy));
                    c.SetBounds((int)Math.Round(r.X * sx), (int)Math.Round(r.Y * sy), w, h);
                    Font f;
                    if (designFonts.TryGetValue(c, out f))
                        c.Font = ScaledFont(f, fs);
                }
                ResumeLayout(true);
                UpdateTints();
                PlaceTabCover();
            }
            catch { }
        }

        /// <summary>滚动条刷黑 + 绿色箭头（原生控件只能这样处理）。</summary>
        void HookDarkScroll(Control root)
        {
            foreach (Control c in root.Controls)
            {
                if (c is ListBox || c is RichTextBox || c is TextBox || c is ComboBox || c is NumericUpDown)
                    DarkScroll.Apply(c);
                HookDarkScroll(c);
            }
        }

        /// <summary>所有普通按钮改画圆角玻璃（RoundLink 有自己的一套，跳过）。</summary>
        void HookGlassButtons(Control root)
        {
            foreach (Control c in root.Controls)
            {
                if (c is Button && !(c is RoundLink) && !(c is NavButton))
                {
                    Button b = (Button)c;
                    b.UseVisualStyleBackColor = false;
                    b.FlatStyle = FlatStyle.Flat;
                    b.FlatAppearance.BorderSize = 0;
                    b.Paint += GlassBtnPaint;
                }
                HookGlassButtons(c);
            }
        }

        void GlassBtnPaint(object s, PaintEventArgs e)
        {
            SmokeFx.DrawButton(e.Graphics, (Button)s);
        }

        /// <summary>告诉背景层：哪块区域用什么底色（其余地方用全局深色）。</summary>
        void UpdateTints()
        {
            List<SmokeFx.TintBand> list = new List<SmokeFx.TintBand>();
            if (headPanel != null) list.Add(new SmokeFx.TintBand(headPanel.Bounds, Color.FromArgb(12, 74, 78)));
            if (navPanel != null) list.Add(new SmokeFx.TintBand(navPanel.Bounds, Color.FromArgb(17, 21, 25)));
            if (adPanel != null) list.Add(new SmokeFx.TintBand(adPanel.Bounds, Color.FromArgb(17, 21, 25)));
            if (footPanel != null) list.Add(new SmokeFx.TintBand(footPanel.Bounds, Color.FromArgb(14, 19, 23)));
            SmokeFx.SetTints(list);
        }

        Font ScaledFont(Font baseFont, float scale)        {
            if (baseFont == null) return null;
            if (scale < 0.85f) scale = 0.85f;
            if (scale > 2.2f) scale = 2.2f;
            float size = (float)Math.Round(baseFont.Size * scale * 2) / 2f;
            if (size < 6f) size = 6f;
            string key = baseFont.FontFamily.Name + "|" + size + "|" + baseFont.Style;
            Font cached;
            if (fontCache.TryGetValue(key, out cached)) return cached;
            Font nf = new Font(baseFont.FontFamily, size, baseFont.Style);
            fontCache[key] = nf;
            return nf;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            SmokeFx.Paint(e.Graphics, this);
        }
    }

    /// <summary>把原生滚动条刷黑，并在两端盖绿色箭头小块。</summary>
    public static class DarkScroll
    {
        [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr h, string subApp, string subId);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        const int WM_VSCROLL = 0x115;

        public static void Apply(Control c)
        {
            string theme = (c is ComboBox) ? "DarkMode_CFD" : "DarkMode_Explorer";
            try
            {
                if (c.IsHandleCreated) SetWindowTheme(c.Handle, theme, null);
                else c.HandleCreated += delegate { try { SetWindowTheme(c.Handle, theme, null); } catch { } };
            }
            catch { }
            // 下拉框/数字框的 1px 系统边框：剥掉窗口样式，真正去掉
            if (c is ComboBox || c is NumericUpDown || c is RichTextBox) NativeCtl.StripBorder(c);
            // 多行文本框（TextField/RichTextBox）的白色滚动条：关掉，用两端绿色箭头滚
            bool multi = c is RichTextBox || (c is TextBox && ((TextBox)c).Multiline);
            if (multi)
            {
                if (c is RichTextBox) ((RichTextBox)c).ScrollBars = RichTextBoxScrollBars.None;
                else ((TextBox)c).ScrollBars = ScrollBars.None;
                AddArrows(c);
            }
            else if (c is ListBox) AddArrows(c);
        }

        static void AddArrows(Control c)
        {
            Control p = c.Parent;
            if (p == null) return;
            Arrow a1 = new Arrow(p, c, true);
            Arrow a2 = new Arrow(p, c, false);
            Place(c, a1, true); Place(c, a2, false);
            c.SizeChanged += delegate { Place(c, a1, true); Place(c, a2, false); };
            c.LocationChanged += delegate { Place(c, a1, true); Place(c, a2, false); };
            c.VisibleChanged += delegate { a1.Visible = c.Visible; a2.Visible = c.Visible; };
        }

        static void Place(Control c, Arrow a, bool up)
        {
            try
            {
                const int w = 17;
                a.SetBounds(c.Left + c.Width - w, c.Top + (up ? 0 : c.Height - w), w, w);
                a.Visible = NeedScroll(c);
                a.BringToFront();
            }
            catch { }
        }

        static bool NeedScroll(Control c)
        {
            try
            {
                ListBox lb = c as ListBox;
                if (lb != null) return lb.Items.Count > Math.Max(3, c.ClientSize.Height / Math.Max(1, lb.ItemHeight));
                RichTextBox rt = c as RichTextBox;
                if (rt != null) return rt.Lines.Length > Math.Max(3, c.ClientSize.Height / Math.Max(1, rt.Font.Height));
                TextBox tb = c as TextBox;
                if (tb != null && tb.Multiline) return tb.Lines.Length > Math.Max(3, c.ClientSize.Height / Math.Max(1, tb.Font.Height));
            }
            catch { }
            return false;
        }

        class Arrow : Control
        {
            readonly Control target;
            readonly bool up;
            public Arrow(Control parent, Control target, bool up)
            {
                this.target = target; this.up = up;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                    | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
                BackColor = Color.FromArgb(12, 16, 22);
                Cursor = Cursors.Hand;
                parent.Controls.Add(this);
                BringToFront();
            }
            protected override void OnPaintBackground(PaintEventArgs e)
            {
                e.Graphics.Clear(BackColor);
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (SolidBrush b = new SolidBrush(Color.FromArgb(70, 200, 120)))
                {
                    if (up) e.Graphics.FillPolygon(b, new Point[] { new Point(3, 12), new Point(8, 5), new Point(13, 12) });
                    else e.Graphics.FillPolygon(b, new Point[] { new Point(3, 5), new Point(13, 5), new Point(8, 12) });
                }
            }
            protected override void OnMouseDown(MouseEventArgs e)
            {
                try
                {
                    RichTextBox rt = target as RichTextBox;
                    TextBox tb = (target as TextBox);
                    if (rt != null || (tb != null && tb.Multiline))
                        SendMessage(target.Handle, 0xB6 /*EM_LINESCROLL*/, IntPtr.Zero, (IntPtr)(up ? -3 : 3));
                    else
                        SendMessage(target.Handle, WM_VSCROLL, (IntPtr)(up ? 0 : 1), IntPtr.Zero);
                }
                catch { }
            }
        }
    }

    /// <summary>盖掉数字框右侧白色上下箭头，换成绿色小三角（点击照样加减）。</summary>
    public static class SpinFix
    {
        public static void Apply(NumericUpDown n)
        {
            try
            {
                SpinCover c = new SpinCover(n);
                if (n.Parent != null) n.Parent.Controls.Add(c);
                Place(n, c);
                n.LocationChanged += delegate { Place(n, c); };
                n.SizeChanged += delegate { Place(n, c); };
                n.VisibleChanged += delegate { c.Visible = n.Visible; };
                c.BringToFront();
            }
            catch { }
        }

        static void Place(NumericUpDown n, SpinCover c)
        {
            try
            {
                const int w = 16;
                c.SetBounds(n.Left + n.Width - w, n.Top, w, n.Height);
                c.BringToFront();
            }
            catch { }
        }

        class SpinCover : Control
        {
            readonly NumericUpDown box;
            public SpinCover(NumericUpDown n)
            {
                box = n;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                    | ControlStyles.UserPaint, true);
                BackColor = Theme.Field;
                Cursor = Cursors.Hand;
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (SolidBrush b = new SolidBrush(Color.FromArgb(70, 200, 120)))
                {
                    int cx = Width / 2;
                    e.Graphics.FillPolygon(b, new Point[] { new Point(cx - 4, 7), new Point(cx + 4, 7), new Point(cx, 3) });
                    e.Graphics.FillPolygon(b, new Point[] { new Point(cx - 4, Height - 7), new Point(cx + 4, Height - 7), new Point(cx, Height - 3) });
                }
                using (Pen p = new Pen(Color.FromArgb(40, 255, 255, 255)))
                    e.Graphics.DrawLine(p, 0, Height / 2, Width, Height / 2);
            }
            protected override void OnMouseDown(MouseEventArgs e)
            {
                try
                {
                    decimal v = box.Value;
                    v = (e.Y < Height / 2) ? Math.Min(box.Maximum, v + box.Increment) : Math.Max(box.Minimum, v - box.Increment);
                    box.Value = v;
                }
                catch { }
            }
        }
    }

    /// <summary>只有渐变色的小覆盖条（盖掉原生白边）。</summary>
    public class BgOverlay : Control
    {
        public BgOverlay()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            TabStop = false;
        }
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            SmokeFx.Paint(e.Graphics, this);
        }
    }

    /// <summary>去掉原生控件的 1px 边框（TabControl 的白边就靠它）。</summary>
    public static class NativeCtl
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int GetWindowLong(IntPtr h, int index);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int SetWindowLong(IntPtr h, int index, int value);
        [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr h, string subApp, string subId);

        public static void RemoveBorder(Control c)
        {
            if (c == null) return;
            if (!c.IsHandleCreated) { c.HandleCreated += delegate { Do(c); }; return; }
            Do(c);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

        /// <summary>剥掉下拉框/数字框的 1px 系统边框（WS_BORDER / WS_EX_CLIENTEDGE）。</summary>
        public static void StripBorder(Control c)
        {
            if (c == null) return;
            if (!c.IsHandleCreated) { c.HandleCreated += delegate { Strip(c); }; return; }
            Strip(c);
        }

        static void Strip(Control c)
        {
            try
            {
                int style = GetWindowLong(c.Handle, -16);
                SetWindowLong(c.Handle, -16, style & ~0x00800000);
                int ex = GetWindowLong(c.Handle, -20);
                SetWindowLong(c.Handle, -20, ex & ~0x00000200);
                SetWindowPos(c.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0027);  // NOMOVE|NOSIZE|NOZORDER|FRAMECHANGED
            }
            catch { }
        }

        static void Do(Control c)
        {
            try
            {
                int style = GetWindowLong(c.Handle, -16);
                SetWindowLong(c.Handle, -16, style & ~0x00800000);   // WS_BORDER
                int ex = GetWindowLong(c.Handle, -20);
                SetWindowLong(c.Handle, -20, ex & ~0x00000200);      // WS_EX_CLIENTEDGE
                SetWindowTheme(c.Handle, "", "");                    // 去掉主题化边框
            }
            catch { }
        }
    }
}
