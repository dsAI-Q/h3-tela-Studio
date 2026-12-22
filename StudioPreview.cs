// StudioPreview.cs - 画面预览框（内嵌在主界面底部右侧）
// tela 0.5.26 的 /v1/videos 在请求带 preview=on 时持续产出 PNG（GET /v1/videos/{id}/preview），
// 这里把它画在主界面的预览框里；不再单开小窗。
// 生图走 /v1/images/generations 是同步接口，没有过程帧接口，生完直接把成图显示出来。
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace TelaStudio
{
    /// <summary>内嵌预览框：深色卡片 + 画面 + 底部状态行。不创建子控件，避免白底/重绘冲突。</summary>
    public class PreviewPane : SmokeSurface
    {
        Bitmap frame;
        string status = "画面预览：等待生成开始…";
        readonly Font titleFont = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold);
        readonly Font infoFont = new Font("Microsoft YaHei UI", 8f, FontStyle.Regular);

        public PreviewPane()
        {
            Radius = 10;
            BackColor = Color.FromArgb(12, 18, 24);
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw, true);
        }

        /// <summary>换一帧 PNG。bytes 为空/无效时只更新状态文字，保留上一帧。</summary>
        public void SetFrame(byte[] bytes, string info)
        {
            if (IsDisposed) return;
            try
            {
                if (bytes != null && bytes.Length > 64)
                {
                    // 先完整解码再替换：半张图/坏帧只丢这一帧，不影响正在跑的任务
                    using (MemoryStream ms = new MemoryStream(bytes))
                    using (Image tmp = Image.FromStream(ms))
                    {
                        Bitmap next = new Bitmap(tmp);
                        Bitmap old = frame;
                        frame = next;
                        if (old != null) old.Dispose();
                    }
                }
                if (!string.IsNullOrEmpty(info)) status = info;
                Invalidate();
            }
            catch
            {
                // 半张预览 PNG 很常见：忽略
            }
        }

        public void SetImageFile(string path, string info)
        {
            try
            {
                if (File.Exists(path)) SetFrame(File.ReadAllBytes(path), info);
                else if (!string.IsNullOrEmpty(info)) SetStatus(info);
            }
            catch
            {
                if (!string.IsNullOrEmpty(info)) SetStatus(info);
            }
        }

        public void SetStatus(string info)
        {
            if (IsDisposed) return;
            if (!string.IsNullOrEmpty(info)) status = info;
            Invalidate();
        }

        public void ClearFrame(string info)
        {
            if (IsDisposed) return;
            try { if (frame != null) { frame.Dispose(); frame = null; } }
            catch { frame = null; }
            if (!string.IsNullOrEmpty(info)) status = info;
            Invalidate();
        }

        public string Status { get { return status; } }
        public bool HasFrame { get { return frame != null; } }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int W = Width, H = Height;
            if (W < 20 || H < 20) return;
            int pad = 8;
            int titleH = 17, infoH = 16;
            Rectangle titleRect = new Rectangle(pad + 2, 2, Math.Max(10, W - 2 * pad - 4), titleH);
            Rectangle infoRect = new Rectangle(pad + 2, Math.Max(0, H - infoH - 2), Math.Max(10, W - 2 * pad - 4), infoH);
            Rectangle imgRect = new Rectangle(pad, titleH + 2, Math.Max(4, W - 2 * pad), Math.Max(4, H - titleH - infoH - 6));

            TextRenderer.DrawText(g, "画面预览", titleFont, titleRect,
                Color.FromArgb(150, 214, 196), TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, status, infoFont, infoRect,
                Color.FromArgb(176, 198, 204), TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            using (SolidBrush bg = new SolidBrush(Color.FromArgb(8, 12, 16)))
            using (Pen line = new Pen(Color.FromArgb(48, 78, 78)))
            {
                g.FillRectangle(bg, imgRect);
                if (frame != null)
                {
                    float sx = imgRect.Width / (float)frame.Width;
                    float sy = imgRect.Height / (float)frame.Height;
                    float s = Math.Min(sx, sy);
                    int dw = Math.Max(1, (int)Math.Round(frame.Width * s));
                    int dh = Math.Max(1, (int)Math.Round(frame.Height * s));
                    int x = imgRect.X + (imgRect.Width - dw) / 2;
                    int y = imgRect.Y + (imgRect.Height - dh) / 2;
                    InterpolationMode oldInterp = g.InterpolationMode;
                    PixelOffsetMode oldPixel = g.PixelOffsetMode;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    try { g.DrawImage(frame, new Rectangle(x, y, dw, dh)); }
                    finally { g.InterpolationMode = oldInterp; g.PixelOffsetMode = oldPixel; }
                }
                else
                {
                    TextRenderer.DrawText(g, "等待过程画面…", infoFont, imgRect,
                        Color.FromArgb(110, 130, 140),
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                }
                g.DrawRectangle(line, imgRect.X, imgRect.Y, imgRect.Width - 1, imgRect.Height - 1);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { if (frame != null) { frame.Dispose(); frame = null; } } catch { }
                try { titleFont.Dispose(); } catch { }
                try { infoFont.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }
    }

    public partial class MainForm
    {
        PreviewPane previewPane;
        DateTime lastPreviewAt = DateTime.MinValue;

        /// <summary>在 UI 线程安全地执行预览动作（worker 线程会走 BeginInvoke）。</summary>
        void PreviewUi(Action act)
        {
            try
            {
                if (previewPane == null || previewPane.IsDisposed) return;
                if (InvokeRequired) { BeginInvoke(act); return; }
                act();
            }
            catch { }
        }

        /// <summary>新建一次任务前清空上一帧，只留提示文字。</summary>
        void ResetPreview(string info)
        {
            PreviewUi(delegate { previewPane.ClearFrame(info); });
        }

        /// <summary>只改状态，保留当前帧（完成/失败/取消时用）。</summary>
        void ClosePreviewWindow(string info)
        {
            PreviewUi(delegate { previewPane.SetStatus(info); });
        }

        /// <summary>worker 线程调用：切回 UI 线程换图。</summary>
        void PostPreview(byte[] png, string info)
        {
            PreviewUi(delegate { previewPane.SetFrame(png, info); });
        }

        /// <summary>把成图文件显示在预览框（生图完成后用）。</summary>
        void ShowPreviewFile(string path, string info)
        {
            PreviewUi(delegate { previewPane.SetImageFile(path, info); });
        }

        /// <summary>开发/截图验证用：直接往预览框塞一张图。</summary>
        public void ShowPreviewForTest(string path, string info)
        {
            ShowPreviewFile(path, info);
            System.Windows.Forms.Application.DoEvents();
        }

        /// <summary>
        /// 轮询间隙顺手拉一张预览。间隔 1.5 秒：拉太勤会跟渲染抢 IO，反而变慢。
        /// 不按 202 响应里的 preview_available 判断（0.5.26 实测永远是 false），直接拉、拿不到就跳过。
        /// </summary>
        void PollPreview(string baseUrl, string id, int pct)
        {
            if ((DateTime.Now - lastPreviewAt).TotalMilliseconds < 1500) return;
            lastPreviewAt = DateTime.Now;
            try
            {
                byte[] png = Core.HttpGetBytes(baseUrl + "/v1/videos/" + id + "/preview", 8);
                if (png == null || png.Length < 64) return;
                PostPreview(png, "生成中 " + pct + "%　" + (png.Length / 1024) + " KB");
            }
            catch { }
        }
    }
}
