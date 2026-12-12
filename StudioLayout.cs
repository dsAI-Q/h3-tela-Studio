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
            }
            catch { }
        }

        /// <summary>所有普通按钮改画圆角玻璃（RoundLink 有自己的一套，跳过）。</summary>
        void HookGlassButtons(Control root)
        {
            foreach (Control c in root.Controls)
            {
                if (c is Button && !(c is RoundLink))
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

        Font ScaledFont(Font baseFont, float scale)
        {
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
}
