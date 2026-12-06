// MaskDialog.cs - 在底图上拖一个矩形生成蒙版（白色=要重绘的区域）
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace TelaStudio
{
    public class MaskDialog : Form
    {
        Image src;
        Bitmap preview;
        PictureBox pic;
        CheckBox chkInvert;
        NumericUpDown numFeather;
        Button btnSave, btnFull, btnCancel;
        Label lblHint;

        Rectangle sel = Rectangle.Empty;      // 图像坐标下的选区
        Point dragStart = Point.Empty;
        bool dragging;
        double scale = 1.0;

        /// <summary>生成好的蒙版文件（保存时才有效）。</summary>
        public string MaskPath = "";
        /// <summary>直接拼进 mask=path 后面的修饰，如 ":feather=8" 或 ":invert:feather=8"。</summary>
        public string MaskSuffix = "";

        public MaskDialog(string canvasPath)
        {
            Text = "框选重绘区域";
            ClientSize = new Size(780, 620);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = Color.FromArgb(245, 247, 247);

            src = Image.FromFile(canvasPath);

            // 缩放到能放进 740x470
            double sw = 740.0 / src.Width, sh = 470.0 / src.Height;
            scale = Math.Min(1.0, Math.Min(sw, sh));
            int w = Math.Max(32, (int)(src.Width * scale));
            int h = Math.Max(32, (int)(src.Height * scale));

            preview = new Bitmap(src, w, h);
            pic = new PictureBox();
            pic.Image = preview;
            pic.SetBounds(20, 20, w, h);
            pic.BackColor = Color.Black;
            pic.Cursor = Cursors.Cross;
            pic.MouseDown += delegate(object s, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                dragging = true;
                dragStart = e.Location;
                sel = new Rectangle(e.Location, new Size(0, 0));
                pic.Invalidate();
            };
            pic.MouseMove += delegate(object s, MouseEventArgs e)
            {
                if (!dragging) return;
                int x = Math.Min(dragStart.X, e.X), y = Math.Min(dragStart.Y, e.Y);
                int w2 = Math.Abs(e.X - dragStart.X), h2 = Math.Abs(e.Y - dragStart.Y);
                sel = new Rectangle(x, y, w2, h2);
                pic.Invalidate();
            };
            pic.MouseUp += delegate(object s, MouseEventArgs e)
            {
                dragging = false;
                lblHint.Text = sel.Width < 4 || sel.Height < 4
                    ? "选区太小了，拖一个大点的框（或点「整图重绘」）"
                    : "已选区：" + ToImageRect().Width + " × " + ToImageRect().Height + " 像素（白色区域会被重绘）";
            };
            pic.Paint += delegate(object s, PaintEventArgs e)
            {
                if (sel.Width <= 0 || sel.Height <= 0) return;
                using (Pen p = new Pen(Color.FromArgb(0, 200, 255), 2))
                {
                    p.DashStyle = DashStyle.Dash;
                    e.Graphics.DrawRectangle(p, sel);
                }
            };
            Controls.Add(pic);

            lblHint = new Label();
            lblHint.SetBounds(20, pic.Bottom + 8, 740, 22);
            lblHint.ForeColor = Color.FromArgb(60, 80, 80);
            lblHint.Text = "在图上拖一个框，框里的内容会被重新生成。加帽子/发饰时，框要往头顶上方多留一圈空间";
            Controls.Add(lblHint);

            chkInvert = new CheckBox();
            chkInvert.Text = "反选（框外面重绘，框里保留）";
            chkInvert.SetBounds(20, pic.Bottom + 34, 300, 24);
            Controls.Add(chkInvert);

            Label lf = new Label();
            lf.Text = "边缘羽化(像素)";
            lf.SetBounds(340, pic.Bottom + 37, 110, 20);
            Controls.Add(lf);

            numFeather = new NumericUpDown();
            numFeather.SetBounds(452, pic.Bottom + 34, 60, 24);
            numFeather.Minimum = 0;
            numFeather.Maximum = 128;
            numFeather.Value = 12;
            Controls.Add(numFeather);

            btnFull = new Button();
            btnFull.Text = "整图重绘";
            btnFull.SetBounds(530, pic.Bottom + 33, 90, 26);
            btnFull.Click += delegate
            {
                sel = new Rectangle(0, 0, preview.Width, preview.Height);
                pic.Invalidate();
                lblHint.Text = "整张图都重绘（不选框）——相当于用同一张图 + 新提示词做变体";
            };
            Controls.Add(btnFull);

            btnSave = new Button();
            btnSave.Text = "生成蒙版并确定";
            btnSave.SetBounds(470, ClientSize.Height - 46, 150, 32);
            btnSave.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            btnSave.BackColor = Color.FromArgb(22, 130, 110);
            btnSave.ForeColor = Color.White;
            btnSave.Click += delegate { SaveMask(); };
            Controls.Add(btnSave);

            btnCancel = new Button();
            btnCancel.Text = "取消";
            btnCancel.SetBounds(630, ClientSize.Height - 46, 90, 32);
            btnCancel.Click += delegate { Close(); };
            Controls.Add(btnCancel);
        }

        Rectangle ToImageRect()
        {
            if (sel.Width <= 0 || sel.Height <= 0) return Rectangle.Empty;
            int x = (int)Math.Round(sel.X / scale), y = (int)Math.Round(sel.Y / scale);
            int w = (int)Math.Round(sel.Width / scale), h = (int)Math.Round(sel.Height / scale);
            return new Rectangle(
                Math.Max(0, Math.Min(src.Width - 1, x)),
                Math.Max(0, Math.Min(src.Height - 1, y)),
                Math.Max(1, Math.Min(src.Width, w)),
                Math.Max(1, Math.Min(src.Height, h)));
        }

        void SaveMask()
        {
            Rectangle r = ToImageRect();
            if (r.Width < 2 || r.Height < 2)
            {
                lblHint.Text = "还没框选：请先在图上拖一个框，或点「整图重绘」";
                lblHint.ForeColor = Color.FromArgb(190, 40, 40);
                return;
            }
            try
            {
                using (Bitmap mask = new Bitmap(src.Width, src.Height))
                using (Graphics g = Graphics.FromImage(mask))
                {
                    bool invert = chkInvert.Checked;
                    g.Clear(invert ? Color.White : Color.Black);
                    using (SolidBrush b = new SolidBrush(invert ? Color.Black : Color.White))
                        g.FillRectangle(b, r);

                    Directory.CreateDirectory(AppInfo.MasksDir);
                    string path = Path.Combine(AppInfo.MasksDir,
                        "mask_" + DateTime.Now.ToString("HHmmssfff") + "_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".png");
                    mask.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                    MaskPath = path;
                }
                int f = (int)numFeather.Value;
                MaskSuffix = (chkInvert.Checked ? ":invert" : "") + (f > 0 ? ":feather=" + f : "");
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                lblHint.Text = "生成蒙版失败：" + ex.Message;
                lblHint.ForeColor = Color.FromArgb(190, 40, 40);
            }
        }

        protected override void Dispose(bool disposing)
        {
            try { if (preview != null) preview.Dispose(); } catch { }
            try { if (src != null) src.Dispose(); } catch { }
            base.Dispose(disposing);
        }
    }
}
