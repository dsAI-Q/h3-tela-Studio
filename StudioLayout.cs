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
        readonly Dictionary<Control, Size> designParent = new Dictionary<Control, Size>();
        readonly Dictionary<string, Font> fontCache = new Dictionary<string, Font>();
        readonly Dictionary<string, Font> fitFontCache = new Dictionary<string, Font>();   // 「放不下就缩字号」用的小字号，也按 族|字号|样式 缓存，免得每次布局都新建
        const int BaseW = 1340, BaseH = 940;      // 设计稿尺寸（所有坐标按它写）
        const int PageW = 1010, PageH = 347;      // 页签里那块的设计尺寸
        System.Windows.Forms.Timer resizeTimer;
        SmokeSurface footPanel;
        Control headBar;                          // 顶栏（区域定位用）
        Control paramPanel;                       // 参数区（区域定位用）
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
            // 四周各盖 5px 并往内多压 1px：系统的 1px 线正好落在边界上，少 1px 就漏
            tabCover[0].Bounds = new Rectangle(tabs.Left, tabs.Top, tabs.Width, Math.Max(6, d.Top + 1));
            tabCover[1].Bounds = new Rectangle(t.Left - 4, t.Top - 4, 5, t.Height + 8);
            tabCover[2].Bounds = new Rectangle(t.Right - 1, t.Top - 4, 5, t.Height + 8);
            tabCover[3].Bounds = new Rectangle(t.Left - 4, t.Bottom - 1, t.Width + 8, 5);
            foreach (Control c in tabCover) { c.Visible = tabs.Visible; c.BringToFront(); }
        }

        void InitResponsive()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            SnapshotLayout(this, new Size(BaseW, BaseH));
            layoutReady = true;
            Resize += delegate
            {
                if (!layoutReady) return;
                if (resizeTimer == null)
                {
                    resizeTimer = new System.Windows.Forms.Timer();
                    resizeTimer.Interval = 30;
                    resizeTimer.Tick += delegate { resizeTimer.Stop(); ApplyLayout(); };
                }
                resizeTimer.Stop();
                resizeTimer.Start();
            };
            ApplyLayout();
        }
        bool layoutReady;

        /// <summary>开发/测试用：直接指定客户区尺寸（验证布局在各种窗口大小下不裁切）。</summary>
        public void SetClientSizeForTest(int w, int h)
        {
            try { ClientSize = new Size(w, h); ApplyLayout(); } catch { }
        }

        /// <summary>开发/测试用：设百万像素（验证"= W×H · MP"这行在各种宽度下都排得下）。</summary>
        public void SetMpForTest(double mp)
        {
            try
            {
                if (numMP == null) return;
                decimal v = (decimal)mp;
                if (v < numMP.Minimum) v = numMP.Minimum;
                if (v > numMP.Maximum) v = numMP.Maximum;
                numMP.Value = v;
                ApplyAspectChoice();
            }
            catch { }
        }

        /// <summary>诊断用：页签显示区和每个页的实际尺寸。</summary>
        public string DiagLayout()
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            if (tabs == null) return "";
            sb.Append("tabs=" + tabs.Bounds + " disp=" + tabs.DisplayRectangle);
            foreach (TabPage p in tabs.TabPages) sb.Append(" | " + p.Name + "=" + p.Bounds);
            return sb.ToString();
        }

        /// <summary>默认 1920×1080；屏幕放不下就按工作区留出边框，不超出屏幕。</summary>
        void ApplyWindowSize()
        {
            try
            {
                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                Size frame = new Size(Width - ClientSize.Width, Height - ClientSize.Height);
                int w = Math.Min(1920, wa.Width - frame.Width - 8);
                int h = Math.Min(1080, wa.Height - frame.Height - 8);
                w = Math.Max(w, 920);
                h = Math.Max(h, 660);
                MinimumSize = new Size(Math.Min(1180, w), Math.Min(780, h));
                ClientSize = new Size(w, h);
            }
            catch { }
        }

        /// <summary>标题栏跟着走深色（Win11/Win10 2004+ 支持，老系统忽略）。</summary>
        void ApplyDarkTitle()
        {
            try
            {
                int one = 1;
                DwmSetWindowAttribute(Handle, 20, ref one, 4);      // DWMWA_USE_IMMERSIVE_DARK_MODE
                DwmSetWindowAttribute(Handle, 19, ref one, 4);      // 旧编号，两个都试
                int caption = 0x004E4A0C;                            // COLORREF = 0x00BBGGRR（顶栏墨青）
                DwmSetWindowAttribute(Handle, 35, ref caption, 4);   // DWMWA_CAPTION_COLOR
                int border = 0x0014100C;
                DwmSetWindowAttribute(Handle, 34, ref border, 4);    // DWMWA_BORDER_COLOR
                int text = 0x00E6F2F0;
                DwmSetWindowAttribute(Handle, 36, ref text, 4);      // DWMWA_TEXT_COLOR
            }
            catch { }
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyDarkTitle();
        }

        /// <summary>TabControl 的 Controls 只枚举当前页，其它页必须从 TabPages 里拿，否则它们永远不缩放。</summary>
        public static System.Collections.Generic.IEnumerable<Control> Kids(Control c)
        {
            foreach (Control k in c.Controls) yield return k;
            TabControl tc = c as TabControl;
            if (tc != null)
                foreach (TabPage p in tc.TabPages)
                    if (!c.Controls.Contains(p)) yield return p;
        }

        /// <summary>把当前坐标记为设计坐标（之后按窗口大小缩放它）。</summary>
        void SnapshotLayout(Control root, Size designSize)
        {
            foreach (Control c in Kids(root))
            {
                if ((c.Tag as string) == "ov") continue;   // 自绘覆盖层不参与缩放
                // 自动宽度的 Label 会无视 SetBounds 的宽度，缩放后就按原字号撑开、盖住右边内容；
                // 统一改成固定宽度，按设计宽度缩放
                Label lb = c as Label;
                if (lb != null && lb.AutoSize) lb.AutoSize = false;
                designParent[c] = designSize;
                if (c is TabPage)
                {
                    // 页签的矩形由 TabControl 管理；MAGI-2 页更高（参考图/视频/音频区），其余页 1010×347
                    int ph = (c == tabMagi) ? Magi2PageDesignH : PageH;
                    designBounds[c] = new Rectangle(0, 0, PageW, ph);
                    SnapshotLayout(c, new Size(PageW, ph));
                    continue;
                }
                designBounds[c] = c.Bounds;
                designFonts[c] = c.Font;
                c.Anchor = AnchorStyles.None;   // 缩放由我们接管，锚定会打架
                if (IsContainer(c)) SnapshotLayout(c, c.Size);
            }
        }

        static bool IsContainer(Control c)
        {
            return c is Panel || c is GroupBox || c is TabControl || c is TabPage
                || c is UserControl || c is FlowLayoutPanel || c is TableLayoutPanel;
        }

        static int Clampi(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }

        /// <summary>输入框/下拉框获得焦点时的一圈浅绿描边（点击穿透，不挡操作）。</summary>
        public class FocusRing : Control
        {
            readonly Control target;
            public FocusRing(Control parent, Control target)
            {
                this.target = target;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                    | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
                BackColor = Color.Transparent;
                Tag = "ov";
                parent.Controls.Add(this);
                Visible = false;
                Place();
                target.LocationChanged += delegate { Place(); };
                target.SizeChanged += delegate { Place(); };
                target.VisibleChanged += delegate { if (!target.Visible) Visible = false; };
                target.Enter += delegate { Visible = true; Place(); BringToFront(); Invalidate(); };
                target.Leave += delegate { Visible = false; };
            }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= 0x20;   // WS_EX_TRANSPARENT：鼠标事件穿过去
                    return cp;
                }
            }

            void Place()
            {
                try
                {
                    Bounds = new Rectangle(target.Left - 3, target.Top - 3, target.Width + 6, target.Height + 6);
                    // 关键：控件区域要挖掉中间，只留外面 3px 的描边。
                    // WinForms 的「透明」只重画父容器背景，不会画兄弟控件；不挖空的话
                    // 输入框一获得焦点，描边层就把整块输入框盖成背景色 —— 提示词看着就像凭空没了。
                    int w = Math.Max(4, Width - 1), h = Math.Max(4, Height - 1);
                    int rad = Math.Min(9, Math.Max(4, h / 2));
                    int iw = Math.Max(1, Width - 6), ih = Math.Max(1, Height - 6);
                    using (System.Drawing.Drawing2D.GraphicsPath outer = SmokeFx.RoundRect(new Rectangle(0, 0, w, h), rad))
                    using (System.Drawing.Drawing2D.GraphicsPath inner = SmokeFx.RoundRect(new Rectangle(3, 3, iw, ih), Math.Max(2, rad - 3)))
                    {
                        Region reg = new Region(outer);
                        reg.Exclude(inner);
                        Region old = Region;
                        Region = reg;
                        if (old != null) old.Dispose();
                    }
                }
                catch { }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(1, 1, Math.Max(4, Width - 3), Math.Max(4, Height - 3));
                int rad = Math.Min(9, Math.Max(4, r.Height / 2));
                using (System.Drawing.Drawing2D.GraphicsPath path = SmokeFx.RoundRect(r, rad))
                using (Pen glow = new Pen(Color.FromArgb(60, 146, 236, 178), 3f))
                    g.DrawPath(glow, path);
                using (System.Drawing.Drawing2D.GraphicsPath path = SmokeFx.RoundRect(r, rad))
                using (Pen line = new Pen(Color.FromArgb(170, 160, 240, 190), 1.4f))
                    g.DrawPath(line, path);
            }
        }

        /// <summary>按区域摆好顶栏/底栏/导航/广告/内容，再按设计比例铺容器内部的控件。
        /// 内容列永远在导航右边、广告列左边，不会互相压住；窗口怎么拉都不会裁切。</summary>
        void ApplyLayout()
        {
            if (!layoutReady) return;
            if (headBar == null || paramPanel == null || navPanel == null || adPanel == null
                || footPanel == null || txtLog == null || tabs == null) return;
            int W = ClientSize.Width, H = ClientSize.Height;
            if (W < 400 || H < 300) return;

            float k = Math.Min(W / (float)BaseW, H / (float)BaseH);
            k = Math.Max(0.80f, Math.Min(1.35f, k));

            int headH = (int)Math.Round(66 * k);
            int footH = (int)Math.Round(70 * k);
            int padX = (int)Math.Round(10 * k);
            int gap = (int)Math.Round(8 * k);
            int top = headH + gap;
            int bottom = H - footH - gap;
            int navW = Clampi((int)Math.Round(168 * k), 158, 216);
            int adW = Clampi((int)Math.Round(118 * k), 112, 172);
            int adX = W - adW - padX;
            int cx = padX + navW + gap;
            int cw = adX - gap - cx;
            if (cw < 420) cw = Math.Max(300, adX - cx - 2);

            // 竖向按设计稿 356 : 226 : 168 的比例分配剩下的高度
            int avail = bottom - top;
            int g1 = (int)Math.Round(6 * k);
            int g2 = (int)Math.Round(8 * k);
            float vy = Math.Max(0.70f, (avail - g1 - g2) / 750f);
            int tabsH = (int)Math.Round(356 * vy);
            int paramH = (int)Math.Round(226 * vy);
            int logH = Math.Max(60, avail - g1 - g2 - tabsH - paramH);

            // MAGI-2 页签用自己的参数控件：下面那块 H3 的「宽高比 / 百万像素 / 模型 …」整块不要。
            // 参考图/视频/音频区要更多高度：从日志/预览那里让出一段给页签（用户要求）。
            bool noParams = tabMagi != null && tabs.SelectedTab == tabMagi;
            if (noParams)
            {
                int wantTabs = (int)Math.Round((Magi2PageDesignH + 9) * vy);
                int maxTabs = Math.Max(80, avail - g1 - g2 - 60);
                if (wantTabs > maxTabs) wantTabs = maxTabs;
                tabsH = wantTabs;
                logH = Math.Max(60, avail - g1 - g2 - tabsH);
                paramH = 0;
            }

            bool old = layoutReady;
            layoutReady = false;              // 摆的过程中别被自己的 Resize 再叫一遍
            SuspendLayout();
            try
            {
                headBar.SetBounds(0, 0, W, headH);
                navPanel.SetBounds(padX, top, navW, bottom - top);
                adPanel.SetBounds(adX, top, adW, bottom - top);
                int py = top + tabsH + g1;
                tabs.SetBounds(cx, top, cw, tabsH);
                paramPanel.Visible = !noParams;
                paramPanel.SetBounds(cx, py, cw, paramH);
                // 底部一行分左右：左＝广告/日志框（缩短靠左），右＝画面预览框
                int bottomGap = (int)Math.Round(10 * k);
                int previewW = (int)Math.Round((cw - bottomGap) * 0.40f);
                if (previewW < 240) previewW = 240;
                int logW = cw - bottomGap - previewW;
                if (logW < 300)
                {
                    // 极窄时先保日志框，预览框跟着缩
                    logW = 300;
                    previewW = Math.Max(160, cw - bottomGap - logW);
                    logW = Math.Max(200, cw - bottomGap - previewW);
                }
                int bottomY = py + paramH + g2;
                txtLog.SetBounds(cx, bottomY, logW, logH);
                if (previewPane != null)
                    previewPane.SetBounds(cx + logW + bottomGap, bottomY, previewW, logH);
                RefreshAdScale();
                footPanel.SetBounds(0, H - footH, W, footH);

                PlaceChildren(headBar, new Size(BaseW, 66));
                PlaceChildren(navPanel, new Size(168, 780));
                PlaceChildren(adPanel, new Size(118, 780));
                if (!noParams)
                {
                    PlaceChildren(paramPanel, new Size(1018, 226));
                    FlowRows(paramPanel);
                }
                PlaceChildren(footPanel, new Size(BaseW, 70));
                PlaceQr();
            }
            finally
            {
                ResumeLayout(true);
                layoutReady = old;
            }
            // 页签尺寸必须在布局跑完之后再同步：SuspendLayout 期间 DisplayRectangle 还是旧值，
            // 照它设会把页签缩回上一个尺寸，里面的控件就被裁掉了
            SyncTabPages();
            UpdateTints();
            PlaceTabCover();
        }

        /// <summary>把所有页签同步成显示区大小，变了的页再铺一遍里面的控件。</summary>
        void SyncTabPages()
        {
            if (tabs == null) return;
            Rectangle disp = tabs.DisplayRectangle;
            bool changed = false;
            foreach (TabPage p in tabs.TabPages)
            {
                if (p.IsDisposed) continue;
                if (p.Width != disp.Width || p.Height != disp.Height)
                {
                    p.SetBounds(disp.Left, disp.Top, disp.Width, disp.Height);
                    changed = true;
                }
            }
            if (!changed) return;
            foreach (TabPage p in tabs.TabPages)
                if (!p.IsDisposed) PlaceChildren(p, new Size(PageW, p == tabMagi ? Magi2PageDesignH : PageH));
        }

        /// <summary>已经压到底层的标签（只压一次，别每次布局都重排队列）。</summary>
        readonly System.Collections.Generic.HashSet<Control> sentBack = new System.Collections.Generic.HashSet<Control>();

        /// <summary>扫一遍补挂：启动时那次遍历偶尔会漏掉个别下拉框（右侧露白色按钮），这里兜底。
        /// 注意：只在遍历结束后才 Apply —— 挂自绘控件会往 Controls 里加东西，
        /// 边遍历边加会漏掉后面的控件，标签就会被摆到别人的位置上（0.6.0 的"百万像素"错位就是这个）。</summary>
        readonly System.Collections.Generic.HashSet<Control> themedCtl = new System.Collections.Generic.HashSet<Control>();

        bool NeedThemed(Control c)
        {
            if (c == null || c.IsDisposed) return false;
            bool want = c is ComboBox || c is NumericUpDown || c is ListBox
                || c is RichTextBox || (c is TextBox && ((TextBox)c).Multiline);
            return want && !themedCtl.Contains(c);
        }

        void ApplyThemed(Control c)
        {
            if (c == null || c.IsDisposed || themedCtl.Contains(c)) return;
            themedCtl.Add(c);
            try { DarkScroll.Apply(c); } catch { }
            // 聚焦时的一圈浅绿描边（GDI+ 自绘；点击穿透，不影响输入）
            try
            {
                if (c.Parent != null && (c is ComboBox || c is NumericUpDown || c is TextBox))
                    new FocusRing(c.Parent, c);
            }
            catch { }
        }

        /// <summary>容器内：把设计坐标按容器实际尺寸缩放。字体跟着放大，但不超过 1.3 倍。</summary>
        void PlaceChildren(Control parent, Size designSize)
        {
            try { PlaceChildrenCore(parent, designSize); }
            catch { }   // 单个容器排布失败不要让整窗布局中断（否则后面的控件会停在旧坐标）
        }

        void PlaceChildrenCore(Control parent, Size designSize)
        {
            float sx = parent.ClientSize.Width / (float)Math.Max(1, designSize.Width);
            float sy = parent.ClientSize.Height / (float)Math.Max(1, designSize.Height);
            float fs = (parent == headBar) ? Math.Min(sx, 1.28f) : Math.Min(sx, sy);
            fs = Math.Max(0.88f, Math.Min(1.30f, fs));

            System.Collections.Generic.List<Control> toBack = null;
            System.Collections.Generic.List<Control> pendingTheme = null;
            foreach (Control c in Kids(parent))
            {
                if ((c.Tag as string) == "ov") continue;
                Rectangle r;
                if (!designBounds.TryGetValue(c, out r)) continue;
                int x = (int)Math.Round(r.X * sx);
                int y = (int)Math.Round(r.Y * sy);
                int w = Math.Max(4, (int)Math.Round(r.Width * sx));
                int h = Math.Max(4, (int)Math.Round(r.Height * sy));
                // 导航底部的版本/环境信息始终贴底，不随窗口变高而浮在中间
                if (parent == navPanel && r.Y >= 560)
                    y = Math.Max(0, parent.ClientSize.Height - (int)Math.Round((designSize.Height - r.Y) * sy));
                Font f;
                if (designFonts.TryGetValue(c, out f) && f != null)
                {
                    Font want = ScaledFont(f, fs);
                    // 小窗口/扁窗口下多行说明会被裁掉：框按 sx/sy 缩了，字号却只跟着 fs 走（还有 0.88 的下限）。
                    // 对「设计上就占两行以上」的 Label 和 CheckBox 再量一次，放不下就单独降字号——
                    // 只降字号、不撑高，免得把下面一行的控件压掉。
                    if (((c is Label && r.Height >= 30) || c is CheckBox) && !string.IsNullOrEmpty(c.Text))
                    {
                        float k = FitTextScale(want, c.Text, w - (c is CheckBox ? 20 : 0), h);
                        if (k < 0.999f) want = FitFont(want, k);
                    }
                    // 只有字号真的变了才赋值：每次布局都换 Font 会触发重排，拖窗口会卡
                    Font cur = c.Font;
                    if (cur == null || cur.Size != want.Size || cur.Style != want.Style
                        || cur.FontFamily.Name != want.FontFamily.Name)
                        c.Font = want;
                }
                c.SetBounds(x, y, w, h);
                if (NeedThemed(c))
                {
                    if (pendingTheme == null) pendingTheme = new System.Collections.Generic.List<Control>();
                    pendingTheme.Add(c);
                }
                if (c is Label && !sentBack.Contains(c))
                {
                    // 文字标签压到最底层（只做一次）：透明 Label 会用自己的背景盖住右边的数字框
                    if (toBack == null) toBack = new System.Collections.Generic.List<Control>();
                    toBack.Add(c);
                }
                if (IsContainer(c) && designBounds.ContainsKey(c))
                    PlaceChildren(c, r.Size);
            }
            // 注意：不能在遍历 Controls 的过程中改集合（SendToBack 会重排、挂自绘覆盖层会新增），
            // 否则会漏掉后面的控件、把它们摆到别人的位置上。统一放到遍历之后做。
            if (pendingTheme != null)
                foreach (Control t in pendingTheme) ApplyThemed(t);
            if (toBack != null)
                for (int i = toBack.Count - 1; i >= 0; i--)
                {
                    Control t = toBack[i];
                    try { t.SendToBack(); sentBack.Add(t); } catch { }
                }
        }

        /// <summary>参数区按行重排：同一行的控件按设计顺序排，标签按文字实际宽度占位，
        /// 后面的控件依次右移。这样不管窗口多宽、字体放大多少，标签和数字框都不会叠在一起。</summary>
        void FlowRows(Control panel)
        {
            if (panel == null || !designBounds.ContainsKey(panel)) return;
            float sx = panel.ClientSize.Width / 1018f;
            System.Collections.Generic.List<Control> all = new System.Collections.Generic.List<Control>();
            foreach (Control c in Kids(panel))
            {
                if ((c.Tag as string) == "ov" || !c.Visible) continue;
                Rectangle r;
                if (!designBounds.TryGetValue(c, out r)) continue;
                all.Add(c);
            }
            if (all.Count == 0) return;
            all.Sort(delegate(Control a, Control b) { return designBounds[a].Y.CompareTo(designBounds[b].Y); });

            int i = 0;
            while (i < all.Count)
            {
                // 同一行：设计 Y 相差 10px 以内算一行
                int bandY = designBounds[all[i]].Y;
                System.Collections.Generic.List<Control> row = new System.Collections.Generic.List<Control>();
                while (i < all.Count && designBounds[all[i]].Y - bandY <= 10)
                {
                    row.Add(all[i]);
                    i++;
                }
                row.Sort(delegate(Control a, Control b) { return designBounds[a].X.CompareTo(designBounds[b].X); });
                int prevRight = 0, prevDesignRight = 0;
                bool first = true;
                foreach (Control c in row)
                {
                    Rectangle r = designBounds[c];
                    int gap = Math.Max(0, r.X - prevDesignRight);
                    int x = first ? (int)Math.Round(r.X * sx) : prevRight + (int)Math.Round(gap * sx);
                    int w = Math.Max(4, (int)Math.Round(r.Width * sx));
                    if (c is Label && !string.IsNullOrEmpty(c.Text))
                    {
                        int need = TextRenderer.MeasureText(c.Text, c.Font).Width + 6;
                        if (need > w) w = need;
                    }
                    c.SetBounds(x, c.Top, w, c.Height);
                    prevRight = x + w;
                    prevDesignRight = r.X + r.Width;
                    first = false;
                }
            }
        }

        /// <summary>日志框右侧两张二维码：贴日志区右边，不参与整体缩放。</summary>
        void PlaceQr()
        {
            if (picQr1 == null || picQr2 == null || txtLog == null) return;
            try
            {
                float k = Math.Min(ClientSize.Width / (float)BaseW, ClientSize.Height / (float)BaseH);
                k = Math.Max(0.85f, Math.Min(1.30f, k));
                int side1 = (int)Math.Round(98 * k);
                int side2 = (int)Math.Round(96 * k);
                int right = txtLog.Right - (int)Math.Round(10 * k);
                int y = txtLog.Top + (int)Math.Round(6 * k);
                picQr2.SetBounds(right - side2, y, side2, side2);
                picQr1.SetBounds(right - side2 - (int)Math.Round(8 * k) - side1, y, side1, side1);
                picQr1.BringToFront();
                picQr2.BringToFront();
            }
            catch { }
        }

        /// <summary>滚动条刷黑 + 绿色箭头（原生控件只能这样处理）。</summary>
        void HookDarkScroll(Control root)
        {
            // 先收集、后挂：DarkScroll.Apply 会往 Controls 里加自绘覆盖层，
            // 边遍历边加会漏掉后面的控件（下拉框右侧就露白按钮）
            System.Collections.Generic.List<Control> targets = new System.Collections.Generic.List<Control>();
            CollectScrollTargets(root, targets);
            foreach (Control c in targets) DarkScroll.Apply(c);
        }

        void CollectScrollTargets(Control root, System.Collections.Generic.List<Control> targets)
        {
            foreach (Control c in Kids(root))
            {
                if ((c.Tag as string) == "ov") continue;
                if (c is ListBox || c is RichTextBox || c is TextBox || c is ComboBox || c is NumericUpDown)
                    targets.Add(c);
                CollectScrollTargets(c, targets);
            }
        }

        /// <summary>所有普通按钮改画圆角玻璃（RoundLink 有自己的一套，跳过）。</summary>
        void HookGlassButtons(Control root)
        {
            foreach (Control c in Kids(root))
            {
                if (c is Button && !(c is RoundLink) && !(c is NavButton))
                {
                    Button b = (Button)c;
                    b.UseVisualStyleBackColor = false;
                    b.FlatStyle = FlatStyle.Flat;
                    b.FlatAppearance.BorderSize = 0;
                    b.Paint += GlassBtnPaint;
                    SmokeFx.HookButton(b);       // hover 亮边 / 按下内阴影
                }
                HookGlassButtons(c);
            }
        }

        void GlassBtnPaint(object s, PaintEventArgs e)
        {
            SmokeFx.DrawButton(e.Graphics, (Button)s);
        }

        /// <summary>告诉背景层：哪块区域用什么底色（其余地方用全局深色）。</summary>
        string tintSig = "";
        void UpdateTints()
        {
            List<SmokeFx.TintBand> list = new List<SmokeFx.TintBand>();
            if (headBar != null) list.Add(new SmokeFx.TintBand(headBar.Bounds, Color.FromArgb(12, 74, 78)));
            if (navPanel != null) list.Add(new SmokeFx.TintBand(navPanel.Bounds, Color.FromArgb(17, 21, 25)));
            if (adPanel != null) list.Add(new SmokeFx.TintBand(adPanel.Bounds, Color.FromArgb(17, 21, 25)));
            if (footPanel != null) list.Add(new SmokeFx.TintBand(footPanel.Bounds, Color.FromArgb(14, 19, 23)));
            // 色块位置没变就别重建整张背景位图（SetTints 会让 1920×1080 的底图重新合成，很贵）
            string sig = "";
            foreach (SmokeFx.TintBand t in list) sig += t.Rect.X + "," + t.Rect.Y + "," + t.Rect.Width + "," + t.Rect.Height + ";";
            if (sig == tintSig) return;
            tintSig = sig;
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

        /// <summary>「放不下就缩字号」专用：ScaledFont 的缩放系数有 0.85 的下限（保证正常界面可读），
        /// 这里要能再往下走到 0.70，所以单独做一份缓存。</summary>
        Font FitFont(Font baseFont, float scale)
        {
            if (baseFont == null) return null;
            if (scale < 0.70f) scale = 0.70f;
            float size = (float)Math.Round(baseFont.Size * scale * 2) / 2f;
            if (size < 6f) size = 6f;
            string key = baseFont.FontFamily.Name + "|" + size + "|" + baseFont.Style;
            Font cached;
            if (fitFontCache.TryGetValue(key, out cached)) return cached;
            Font nf = new Font(baseFont.FontFamily, size, baseFont.Style);
            fitFontCache[key] = nf;
            return nf;
        }

        /// <summary>文字放不进 w×h 时的字号系数（1 = 放得下，不用动）。逐档往下试，
        /// 试到 0.70 还放不下就返回 0.70：宁可字小一点，也别把说明文字整行裁掉。</summary>
        float FitTextScale(Font font, string text, int w, int h)
        {
            if (font == null || string.IsNullOrEmpty(text) || w < 40 || h < 12) return 1f;
            try
            {
                TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding;
                Size need = TextRenderer.MeasureText(text, font, new Size(w, 4096), flags);
                if (need.Width <= w && need.Height <= h) return 1f;
                for (float k = 0.95f; k >= 0.70f; k -= 0.05f)
                {
                    using (Font f = new Font(font.FontFamily, font.Size * k, font.Style))
                    {
                        Size s = TextRenderer.MeasureText(text, f, new Size(w, 4096), flags);
                        if (s.Width <= w && s.Height <= h) return k;
                    }
                }
            }
            catch { }
            return 0.70f;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            SmokeFx.Paint(e.Graphics, this);
        }
    }

    /// <summary>自绘：深绿滚动条（浅绿箭头/滑块）、下拉框箭头、数字框上下箭头。</summary>
    public static class DarkScroll
    {
        [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr h, string subApp, string subId);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int GetWindowLong(IntPtr h, int index);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int SetWindowLong(IntPtr h, int index, int value);

        public static readonly Color Track = Color.FromArgb(18, 48, 34);        // 深绿轨道
        public static readonly Color Thumb = Color.FromArgb(42, 112, 80);        // 滑块
        public static readonly Color ArrowGreen = Color.FromArgb(146, 236, 178);  // 浅绿箭头

        static readonly System.Collections.Generic.HashSet<Control> attached = new System.Collections.Generic.HashSet<Control>();
        static readonly System.Collections.Generic.HashSet<Control> hiddenOverlay = new System.Collections.Generic.HashSet<Control>();

        /// <summary>广告名片状态内容短，别显示滚动条；开始跑日志时恢复。</summary>
        public static void SetScrollBarHidden(Control c, bool hidden)
        {
            if (c == null) return;
            lock (hiddenOverlay)
            {
                if (hidden) hiddenOverlay.Add(c); else hiddenOverlay.Remove(c);
            }
        }

        static bool IsScrollBarHidden(Control c)
        {
            lock (hiddenOverlay) return hiddenOverlay.Contains(c);
        }

        /// <summary>只挂自绘滚动条/箭头（可在控件创建时直接调用，不依赖遍历）。</summary>
        public static void Attach(Control c)
        {
            if (c == null) return;
            if (c.Parent == null)
            {
                // 还没加到父级：等加进去再挂
                c.ParentChanged += delegate { Attach(c); };
                return;
            }
            lock (attached) { if (attached.Contains(c)) return; attached.Add(c); }
            try
            {
                bool multi = c is RichTextBox || (c is TextBox && ((TextBox)c).Multiline);
                if (multi)
                {
                    if (c is RichTextBox) ((RichTextBox)c).ScrollBars = RichTextBoxScrollBars.None;
                    else ((TextBox)c).ScrollBars = ScrollBars.None;
                    if (c.Parent != null) new ScrollBarOverlay(c.Parent, c);
                }
                else if (c is ListBox)
                {
                    try
                    {
                        if (!c.IsHandleCreated) c.HandleCreated += delegate { HideNativeBar(c); };
                        else HideNativeBar(c);
                    }
                    catch { }
                    if (c.Parent != null) new ScrollBarOverlay(c.Parent, c);
                }
                else if (c is ComboBox && c.Parent != null) new ArrowOverlay(c.Parent, c, false);
                else if (c is NumericUpDown && c.Parent != null)
                {
                    new ArrowOverlay(c.Parent, c, true);   // 自绘绿色上下箭头盖住系统白色按钮
                }
            }
            catch { }
        }

        public static void Apply(Control c)
        {
            string theme = (c is ComboBox) ? "DarkMode_CFD" : "DarkMode_Explorer";
            try
            {
                if (c.IsHandleCreated) SetWindowTheme(c.Handle, theme, null);
                else c.HandleCreated += delegate { try { SetWindowTheme(c.Handle, theme, null); } catch { } };
            }
            catch { }
            if (c is ComboBox || c is NumericUpDown || c is RichTextBox) NativeCtl.StripBorder(c);
            Attach(c);
        }

        static void HideNativeBar(Control c)
        {
            try
            {
                int style = GetWindowLong(c.Handle, -16);
                SetWindowLong(c.Handle, -16, style & ~0x00200000);   // WS_VSCROLL
                SetWindowPos(c.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0027);
            }
            catch { }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
        static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        // 方法名不是 SendMessage，必须显式 EntryPoint，否则 DllImport 找 "SendMessageInt" 直接抛
        // EntryPointNotFoundException（以前被 catch{} 吞了 → 行数永远是 -1 → 滚动条完全失效）
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
        static extern int SendMessageInt(IntPtr h, int msg, IntPtr w, IntPtr l);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
        static extern IntPtr SendMessageRect(IntPtr h, int msg, IntPtr w, ref RECT l);

        // 自绘滚动条盖在控件右侧 16px 上：文字排版区必须同步让出这段宽度，
        // 否则多行文本框每一行最后 1~2 个字会被滚动条挡住（实测可见）。
        public const int TextInset = 20;

        static void ReserveRightInset(Control c)
        {
            try
            {
                if (c == null || !c.IsHandleCreated) return;
                if (c is RichTextBox)
                {
                    // RichEdit：EM_SETMARGINS，低 16 位左边距、高 16 位右边距
                    int m = (int)SendMessage(c.Handle, 0xD4 /*EM_GETMARGINS*/, IntPtr.Zero, IntPtr.Zero);
                    int right = (m >> 16) & 0xFFFF;
                    if (right != TextInset)
                        SendMessage(c.Handle, 0xD3, (IntPtr)3, (IntPtr)(TextInset << 16));
                }
                else if (c is TextBox)
                {
                    // 多行 Edit 不认 EM_SETMARGINS，要用 EM_GETRECT / EM_SETRECT 改排版矩形
                    RECT rc = new RECT();
                    SendMessageRect(c.Handle, 0xB2 /*EM_GETRECT*/, IntPtr.Zero, ref rc);
                    int want = c.ClientSize.Width - TextInset;
                    if (want < rc.Left + 8) want = rc.Left + 8;
                    if (rc.Right != want)
                    {
                        rc.Right = want;
                        SendMessageRect(c.Handle, 0xB3 /*EM_SETRECT*/, (IntPtr)1, ref rc);
                    }
                }
            }
            catch { }
        }

        /// <summary>贴在控件右边的自绘滚动条。</summary>
        class ScrollBarOverlay : Control
        {
            readonly Control target;
            readonly Timer timer;
            int first = -1, total = -1, visible = 1;
            bool dragging; int dragOffset;

            const int W = 16;
            public ScrollBarOverlay(Control parent, Control target)
            {
                this.target = target;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
                BackColor = Track;
                Tag = "ov";
                parent.Controls.Add(this);
                BringToFront();
                Place();
                target.LocationChanged += delegate { Place(); };
                target.SizeChanged += delegate { ReserveRightInset(target); Sync(); Invalidate(); };
                target.VisibleChanged += delegate { UpdateVisibility(); };
                target.TextChanged += delegate { Sync(); Invalidate(); };
                target.HandleCreated += delegate { ReserveRightInset(target); };
                // 换字体（窗口缩放时 PlaceChildren 会重设 Font）会把 EM_SETRECT 的排版矩形冲回默认，
                // 所以字体变了也要补一次；否则缩放窗口后文字又会钻到滚动条底下
                target.FontChanged += delegate { ReserveRightInset(target); };
                // 文本框关掉原生滚动条后，鼠标滚轮/箭头键都不会自己滚（WM_MOUSEWHEEL 没滚动条就不处理），
                // 这里自己接住滚轮：一格滚 3 行
                target.MouseWheel += delegate(object s, MouseEventArgs e)
                {
                    int step = -Math.Sign(e.Delta) * 3;
                    if (step != 0) ScrollBy(step);
                    HandledMouseEventArgs h = e as HandledMouseEventArgs;
                    if (h != null) h.Handled = true;
                };
                target.MouseDown += delegate { Sync(); Invalidate(); };
                target.KeyUp += delegate { Sync(); Invalidate(); };
                timer = new Timer();
                timer.Interval = 200;
                timer.Tick += delegate
                {
                    if (IsDisposed || target.IsDisposed || Parent == null) { timer.Stop(); return; }
                    Sync(); Invalidate();
                };
                timer.Start();
                Sync();
                ReserveRightInset(target);
                Sync();
                UpdateVisibility();
            }

            /// <summary>内容装得下就藏起来，别摆一条点不动的假滚动条。</summary>
            void UpdateVisibility()
            {
                try
                {
                    bool show = target != null && target.Visible && NeedBar() && !IsScrollBarHidden(target);
                    if (Visible != show) Visible = show;
                }
                catch { }
            }

            void Place()
            {
                try
                {
                    Bounds = new Rectangle(target.Left + target.Width - W, target.Top, W, target.Height);
                    BringToFront();
                }
                catch { }
            }

            void Sync()
            {
                try
                {
                    if (target is ListBox)
                    {
                        ListBox lb = (ListBox)target;
                        total = lb.Items.Count;
                        first = lb.TopIndex;
                        visible = Math.Max(1, target.ClientSize.Height / Math.Max(1, lb.ItemHeight));
                    }
                    else if (target is TextBox || target is RichTextBox)
                    {
                        ReserveRightInset(target);   // 以原生排版矩形为准，任何情况下被冲掉都能自动补回
                        // RichTextBox 以前没进这个分支：total 一直是 0，滑块画满整条、拖也拖不动
                        total = SendMessageInt(target.Handle, 0xBA, IntPtr.Zero, IntPtr.Zero);   // EM_GETLINECOUNT
                        first = SendMessageInt(target.Handle, 0xCE, IntPtr.Zero, IntPtr.Zero);   // EM_GETFIRSTVISIBLELINE
                        // 行距按「字高 + 2」估：直接用 Font.Height 会把可显示行数估多，刚好差一行时点箭头就不动
                        int lineH = Math.Max(1, target.Font.Height + 2);
                        visible = Math.Max(1, (target.ClientSize.Height - 4) / lineH);
                    }
                    if (total < 0) total = 0;
                    if (first < 0) first = 0;
                }
                catch { }
                UpdateVisibility();
            }

            Rectangle ThumbRect()
            {
                int up = 16, dn = 16;
                int trackH = Math.Max(10, Height - up - dn);
                int maxFirst = Math.Max(0, total - visible);
                int th = Math.Min(trackH, Math.Max(18, trackH * visible / Math.Max(1, total)));
                int ty = up;
                if (maxFirst > 0) ty += (trackH - th) * Math.Min(first, maxFirst) / maxFirst;
                return new Rectangle(3, ty, W - 6, th);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(Track);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (SolidBrush b = new SolidBrush(Thumb))
                    g.FillRectangle(b, ThumbRect());
                using (SolidBrush b = new SolidBrush(ArrowGreen))
                {
                    g.FillPolygon(b, new Point[] { new Point(4, 12), new Point(W - 4, 12), new Point(W / 2, 4) });
                    g.FillPolygon(b, new Point[] { new Point(4, Height - 12), new Point(W - 4, Height - 12), new Point(W / 2, Height - 4) });
                }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                Sync();                       // 先取最新行数/首行，别拿 200ms 前的旧值
                Invalidate();
                if (e.Y < 16) { ScrollBy(-1); return; }
                if (e.Y > Height - 16) { ScrollBy(1); return; }
                Rectangle th = ThumbRect();
                if (th.Contains(e.Location)) { dragging = true; dragOffset = e.Y - th.Y; }
                else
                {
                    int trackH = Math.Max(10, Height - 32);
                    int maxFirst = Math.Max(0, total - visible);
                    int want = (e.Y - 16) * maxFirst / Math.Max(1, trackH);
                    ScrollTo(want);
                }
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                if (!dragging) return;
                Rectangle th = ThumbRect();
                int trackH = Math.Max(10, Height - 32);
                int maxFirst = Math.Max(0, total - visible);
                int y = e.Y - dragOffset - 16;
                int want = trackH <= th.Height ? 0 : y * maxFirst / Math.Max(1, trackH - th.Height);
                ScrollTo(want);
            }

            protected override void OnMouseUp(MouseEventArgs e) { dragging = false; }

            bool NeedBar()
            {
                if (target is ListBox) return ((ListBox)target).Items.Count > Math.Max(3, target.ClientSize.Height / Math.Max(1, ((ListBox)target).ItemHeight));
                if (target is TextBox || target is RichTextBox) return total > visible;
                return true;
            }

            void ScrollBy(int lines)
            {
                ScrollTo(first + lines);
            }

            void ScrollTo(int line)
            {
                try
                {
                    if (line < 0) line = 0;
                    int maxFirst = Math.Max(0, total - visible);
                    if (line > maxFirst) line = maxFirst;
                    if (target is ListBox)
                    {
                        ((ListBox)target).TopIndex = line;
                    }
                    else if (target is TextBox || target is RichTextBox)
                    {
                        int delta = line - first;
                        if (delta != 0)
                            SendMessage(target.Handle, 0xB6 /*EM_LINESCROLL*/, IntPtr.Zero, (IntPtr)delta);
                    }
                    Sync();
                    Invalidate();
                }
                catch { }
            }
        }

        /// <summary>下拉框 / 数字框右侧的小箭头（盖掉系统白箭头）。</summary>
        class ArrowOverlay : Control
        {
            readonly Control target;
            readonly bool spin;

            public ArrowOverlay(Control parent, Control target, bool spin)
            {
                this.target = target; this.spin = spin;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
                BackColor = Track;
                Cursor = Cursors.Hand;
                Tag = "ov";
                parent.Controls.Add(this);
                BringToFront();
                Place();
                target.LocationChanged += delegate { Place(); };
                target.SizeChanged += delegate { Place(); };
                target.VisibleChanged += delegate { Visible = target.Visible; };
            }

            void Place()
            {
                try
                {
                    int w = spin ? 16 : 22;
                    Bounds = new Rectangle(target.Left + target.Width - w, target.Top, w, target.Height);
                    BringToFront();
                }
                catch { }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(Track);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (SolidBrush b = new SolidBrush(ArrowGreen))
                {
                    int cx = Width / 2;
                    if (!spin)
                        g.FillPolygon(b, new Point[] { new Point(cx - 5, Height / 2 - 3), new Point(cx + 5, Height / 2 - 3), new Point(cx, Height / 2 + 3) });
                    else
                    {
                        // 小高度下别让两个三角粘成一个菱形：以中线为界，上下各画一个小三角
                        int mid = Height / 2;
                        int a = Math.Max(3, Math.Min(5, Height / 6));
                        g.FillPolygon(b, new Point[] { new Point(cx - a, mid - 2), new Point(cx + a, mid - 2), new Point(cx, mid - 2 - a) });
                        g.FillPolygon(b, new Point[] { new Point(cx - a, mid + 2), new Point(cx + a, mid + 2), new Point(cx, mid + 2 + a) });
                    }
                }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                try
                {
                    if (!target.Enabled) return;      // 被禁用的下拉框/数字框点箭头不应该响应
                    if (!spin)
                    {
                        ComboBox cb = (ComboBox)target;
                        cb.DroppedDown = !cb.DroppedDown;
                    }
                    else
                    {
                        NumericUpDown n = (NumericUpDown)target;
                        bool up = e.Y < Height / 2;
                        decimal v = up ? Math.Min(n.Maximum, n.Value + n.Increment) : Math.Max(n.Minimum, n.Value - n.Increment);
                        n.Value = v;
                    }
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
