// PlatoKeyForm.cs - Plato Key 管理：导入 / 校验 / 配对 / 选用
// A 方案：不做本机标定（32B 标定要 ~64 GB 显存），只把「别人分享的 key」管好、配对正确、错在哪说清楚。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace TelaStudio
{
    public class PlatoKeyForm : Form
    {
        /// <summary>选中的 key 与它配对的编码器（点「用它并关闭」后回填）。</summary>
        public string SelectedKey = "";
        public string SelectedEncoder = "";

        readonly string modelsDir;
        readonly string keyDir;
        readonly string currentEncoder;

        ListView lv;
        RichTextBox txtDetail;
        Label lblEnc, lblStatus, lblTitle, lblIntro;
        Button btnUse, btnImport, btnDelete, btnOpen, btnRefresh, btnCheck, btnClose;

        List<PlatoKeyProbe> probes = new List<PlatoKeyProbe>();
        List<EncoderInfo> encoders = new List<EncoderInfo>();
        int targetHidden = PlatoKey.H3TargetHiddenDefault;

        public PlatoKeyForm(string modelsDir, string currentKey, string currentEncoder)
        {
            this.modelsDir = modelsDir == null ? "" : modelsDir;
            this.currentEncoder = currentEncoder == null ? "" : currentEncoder;
            keyDir = Path.Combine(this.modelsDir, "plato_keys");
            SelectedKey = currentKey == null ? "" : currentKey;

            Text = "Plato Key 管理";
            ClientSize = new Size(1120, 616);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            Font = new Font("Microsoft YaHei UI", 9F);

            BuildUi();
            Theme.Apply(this);
            StyleList();
            DarkScroll.Attach(txtDetail);

            Reload();
            if (SelectedKey.Length > 0) SelectByPath(SelectedKey);
            if (!btnUse.Enabled && lv.Items.Count > 0) { lv.Items[0].Selected = true; }
        }

        // ---------------- 界面 ----------------

        void BuildUi()
        {
            lblTitle = new Label();
            lblTitle.SetBounds(14, 10, 1000, 26);
            lblTitle.Text = "Plato Key 管理（小编码器 + 投影 key）";
            lblTitle.Font = new Font("Microsoft YaHei UI", 12F, FontStyle.Bold);
            Controls.Add(lblTitle);

            lblIntro = new Label();
            lblIntro.SetBounds(14, 40, 1092, 42);
            lblIntro.ForeColor = Theme.Muted;
            lblIntro.Text = "Plato Key 是 tela 的标定产物（tools/calibrate_plato_key.py）：把 2B/4B/8B 小编码器的隐藏态投影到 32B 空间，"
                + "省下 25.6 GB 常驻内存。\r\n"
                + "它必须和小编码器配套：key 的来源维度 = 小编码器的隐藏维度，目标维度 = 32B 的隐藏维度，否则引擎直接拒。";
            Controls.Add(lblIntro);

            lv = new ListView();
            lv.SetBounds(14, 88, 720, 388);
            lv.View = View.Details;
            lv.FullRowSelect = true;
            lv.HideSelection = false;
            lv.MultiSelect = false;
            lv.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            lv.OwnerDraw = true;
            lv.BorderStyle = BorderStyle.None;
            lv.Columns.Add("文件", 246);
            lv.Columns.Add("大小", 78);
            lv.Columns.Add("维度（来源 → 目标）", 150);
            lv.Columns.Add("配对编码器", 136);
            lv.Columns.Add("结论", 106);
            lv.DrawColumnHeader += DrawColumnHeader;
            lv.DrawItem += DrawRow;
            lv.DrawSubItem += DrawCell;
            lv.SelectedIndexChanged += delegate { ShowDetail(); };
            lv.DoubleClick += delegate { UseSelected(); };
            Controls.Add(lv);

            txtDetail = new RichTextBox();
            txtDetail.SetBounds(750, 88, 356, 388);
            txtDetail.ReadOnly = true;
            txtDetail.BorderStyle = BorderStyle.None;
            txtDetail.DetectUrls = false;
            txtDetail.BackColor = Theme.PanelBg;
            txtDetail.ForeColor = Theme.Ink;
            txtDetail.Font = new Font("Microsoft YaHei UI", 9F);
            Controls.Add(txtDetail);

            lblEnc = new Label();
            lblEnc.SetBounds(14, 484, 1092, 20);
            lblEnc.ForeColor = Theme.Muted;
            Controls.Add(lblEnc);

            lblStatus = new Label();
            lblStatus.SetBounds(14, 508, 1092, 40);
            lblStatus.ForeColor = Color.FromArgb(150, 226, 186);
            Controls.Add(lblStatus);

            btnImport = AddButton("导入…", 14, 556, 96);
            btnImport.Click += delegate { Import(); };
            btnDelete = AddButton("删除…", 118, 556, 96);
            btnDelete.Click += delegate { DeleteSelected(); };
            btnOpen = AddButton("打开文件夹", 222, 556, 112);
            btnOpen.Click += delegate { OpenFolder(); };
            btnCheck = AddButton("重新检查", 342, 556, 100);
            btnCheck.Click += delegate { CheckAll(); };
            btnRefresh = AddButton("刷新", 450, 556, 80);
            btnRefresh.Click += delegate { Reload(); };

            btnUse = AddButton("用它并关闭", 836, 556, 148);
            btnUse.Click += delegate { UseSelected(); };
            btnClose = AddButton("关闭", 992, 556, 106);
            btnClose.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };

            AcceptButton = btnUse;
            CancelButton = btnClose;
        }

        Button AddButton(string text, int x, int y, int w)
        {
            Button b = new Button();
            b.Text = text;
            b.SetBounds(x, y, w, 30);
            Controls.Add(b);
            return b;
        }

        void StyleList()
        {
            lv.BackColor = Theme.Field;
            lv.ForeColor = Theme.Ink;
            lv.Font = new Font("Microsoft YaHei UI", 9F);
            try
            {
                // 列表本体走 Windows 深色滚动条；行/表头自己画
                DarkScroll.Apply(lv);
            }
            catch { }
        }

        void DrawColumnHeader(object s, DrawListViewColumnHeaderEventArgs e)
        {
            using (SolidBrush b = new SolidBrush(Theme.BtnBg)) e.Graphics.FillRectangle(b, e.Bounds);
            using (Pen p = new Pen(Theme.Line))
                e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            Rectangle r = new Rectangle(e.Bounds.X + 7, e.Bounds.Y, e.Bounds.Width - 10, e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, e.Header.Text, lv.Font, r, Theme.Ink,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        void DrawRow(object s, DrawListViewItemEventArgs e)
        {
            Color bg = e.Item.Selected ? Color.FromArgb(34, 74, 58)
                : (e.ItemIndex % 2 == 0 ? Theme.Field : Color.FromArgb(23, 30, 40));
            using (SolidBrush b = new SolidBrush(bg)) e.Graphics.FillRectangle(b, e.Bounds);
        }

        void DrawCell(object s, DrawListViewSubItemEventArgs e)
        {
            Color fg = Theme.Ink;
            if (e.Item.Selected) fg = Color.FromArgb(240, 255, 246);
            if (e.ColumnIndex == 4)
            {
                PlatoKeyProbe p = e.Item.Tag as PlatoKeyProbe;
                bool usable;
                string verdict = PlatoKey.PairVerdict(p, encoders, targetHidden, out usable);
                if (p != null) fg = usable
                    ? (verdict.IndexOf("提醒") >= 0 ? Color.FromArgb(224, 196, 120) : Color.FromArgb(150, 226, 186))
                    : Color.FromArgb(228, 146, 146);
            }
            Rectangle r = new Rectangle(e.Bounds.X + 7, e.Bounds.Y, e.Bounds.Width - 10, e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, e.SubItem.Text, lv.Font, r, fg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        // ---------------- 数据 ----------------

        void Reload()
        {
            encoders = PlatoKey.ListEncoders(modelsDir);
            targetHidden = PlatoKey.H3TargetHidden(modelsDir);
            probes.Clear();
            string err = "";
            try
            {
                Directory.CreateDirectory(keyDir);
                List<string> files = new List<string>(Directory.GetFiles(keyDir, "*.safetensors"));
                files.Sort(StringComparer.OrdinalIgnoreCase);
                foreach (string f in files) probes.Add(PlatoKey.Probe(f));
            }
            catch (Exception ex) { err = ex.Message; }

            string keep = SelectedKey.Length > 0 ? SelectedKey : CurrentPath();
            lv.BeginUpdate();
            try
            {
                lv.Items.Clear();
                foreach (PlatoKeyProbe p in probes)
                {
                    ListViewItem it = new ListViewItem(p.FileName);
                    it.SubItems.Add(p.SizeText);
                    it.SubItems.Add(p.DimText);
                    it.SubItems.Add(PairText(p));
                    bool usable;
                    it.SubItems.Add(PlatoKey.PairVerdict(p, encoders, targetHidden, out usable));
                    it.Tag = p;
                    lv.Items.Add(it);
                }
            }
            finally { lv.EndUpdate(); }

            lblEnc.Text = EncoderSummary();
            if (err.Length > 0) lblStatus.Text = "读 plato_keys 目录失败：" + err;
            else if (probes.Count == 0)
                lblStatus.Text = "这个目录还没有 key：" + keyDir + "（点「导入…」或把文件复制进来再「刷新」）";
            else
            {
                int ok = 0, bad = 0;
                foreach (PlatoKeyProbe p in probes) { if (p.Ok) ok++; else bad++; }
                lblStatus.Text = "共 " + probes.Count + " 个 key：可用 " + ok + "，有问题 " + bad
                    + "；目标隐藏维度 " + targetHidden + "（本地 32B 编码器）";
            }
            if (keep != null && keep.Length > 0) SelectByPath(keep);
            ShowDetail();
        }

        string EncoderSummary()
        {
            if (encoders.Count == 0) return "小编码器：models\\text_encoders 里一个 *.safetensors 都没有";
            List<string> parts = new List<string>();
            foreach (EncoderInfo e in encoders)
            {
                string tag = e.Hidden > 0 ? e.Hidden.ToString() : "?";
                if (e.Is32B) tag += "，目标";
                parts.Add(ShortName(e.Name) + "（" + tag + "）");
            }
            return "小编码器（隐藏维度）：" + string.Join("　", parts.ToArray());
        }

        string PairText(PlatoKeyProbe p)
        {
            if (p == null || !p.Ok || p.SourceDim <= 0) return "—";
            List<EncoderInfo> hit = PlatoKey.MatchingEncoders(encoders, p.SourceDim);
            if (hit.Count == 0) return "没有 " + p.SourceDim + " 维编码器";
            List<string> names = new List<string>();
            bool anyVl = false;
            foreach (EncoderInfo e in hit)
            {
                names.Add(ShortName(e.Name));
                if (PlatoKey.IsH3EncoderName(e.Name)) anyVl = true;
            }
            return string.Join("、", names.ToArray()) + (anyVl ? "" : "（不是 qwen3vl）");
        }

        static string ShortName(string name)
        {
            string n = name == null ? "" : name;
            string[] cut = { "_int8_convrot", "_int8", "_convrot", "_nvfp4", "_heretic", "_minimax_h3", "_w4a8", "_gptq", "_fp8" };
            foreach (string c in cut)
            {
                int i = n.IndexOf(c, StringComparison.OrdinalIgnoreCase);
                if (i > 3) { n = n.Substring(0, i); break; }
            }
            return n;
        }

        PlatoKeyProbe Current()
        {
            if (lv.SelectedItems.Count == 0) return null;
            return lv.SelectedItems[0].Tag as PlatoKeyProbe;
        }

        string CurrentPath()
        {
            PlatoKeyProbe p = Current();
            return p == null ? "" : p.Path;
        }

        void SelectByPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            foreach (ListViewItem it in lv.Items)
            {
                PlatoKeyProbe p = it.Tag as PlatoKeyProbe;
                if (p != null && string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase))
                {
                    it.Selected = true;
                    it.Focused = true;
                    it.EnsureVisible();
                    return;
                }
            }
        }

        // ---------------- 详情 ----------------

        void ShowDetail()
        {
            PlatoKeyProbe p = Current();
            bool usable = false;
            string verdict = PlatoKey.PairVerdict(p, encoders, targetHidden, out usable);
            btnUse.Enabled = p != null && usable;
            btnDelete.Enabled = p != null;

            if (p == null)
            {
                txtDetail.Text = probes.Count == 0
                    ? "还没有 Plato Key。\r\n\r\n目录：\r\n" + keyDir
                      + "\r\n\r\n点「导入…」把一个 *.safetensors 放进来（标定脚本 calibrate_plato_key.py 的产物），"
                      + "或者把别人分享的 key 直接复制进这个目录，再点「刷新」。\r\n\r\n"
                      + "配套要求：\r\n· 来源维度 = 小编码器隐藏维度\r\n· 目标维度 = 32B 的 " + targetHidden
                    : "左边选一行看详情。";
                return;
            }

            List<string> L = new List<string>();
            L.Add("文件：" + PlatoKey.Shorten(p.FileName, 40));
            L.Add("大小：" + p.SizeText + "（头 " + (p.HeaderBytes > 0 ? (p.HeaderBytes / 1024) + " KB" : "—") + "）");
            L.Add("写法：" + (p.Schema.Length > 0 ? p.Schema : "认不出"));
            L.Add("维度：" + p.DimText);
            if (p.WeightName.Length > 0)
                L.Add(p.WeightName + "：" + p.WeightDtype + " " + p.WeightShapeText);
            L.Add("vision：" + (p.HasVision ? "有（参考图/视频能投影）" : "没有（只能用纯文本）"));
            if (p.HasSink) L.Add("token0_sink：有");
            if (p.HasScale) L.Add("scale：有");
            if (p.Version.Length > 0) L.Add("版本：" + p.Version);
            if (p.MetaText.Length > 0) L.Add("metadata：" + p.MetaText);

            if (p.TensorLines.Count > 0)
            {
                L.Add("");
                L.Add("— 张量 —");
                foreach (string s in p.TensorLines) L.Add(s);
            }

            L.Add("");
            L.Add("— 检查 —");
            if (p.Ok) L.Add("✓ 文件本身没问题（schema / 形状 / dtype 都对）");
            foreach (string e in p.Errors) L.Add("✗ " + e);
            foreach (string w in p.Warnings) L.Add("! " + w);

            if (p.Ok && p.SourceDim > 0)
            {
                L.Add("");
                List<EncoderInfo> hit = PlatoKey.MatchingEncoders(encoders, p.SourceDim);
                if (hit.Count > 0)
                {
                    L.Add("可以配：" + PairText(p));
                }
                else
                {
                    L.Add("没有 " + p.SourceDim + " 维的小编码器。现有：");
                    foreach (EncoderInfo e in encoders)
                        L.Add("· " + PlatoKey.Shorten(e.Name, 34) + " = " + (e.Hidden > 0 ? e.Hidden.ToString() : "读不到"));
                }
                if (targetHidden > 0 && p.TargetDim > 0 && p.TargetDim != targetHidden)
                    L.Add("✗ 目标维度 " + p.TargetDim + " ≠ 32B 的 " + targetHidden + "，这个 key 不是给 H3 的");
            }
            L.Add("");
            L.Add("结论：" + verdict + (usable ? "，点「用它并关闭」" : "，暂时不能用"));

            txtDetail.Text = string.Join("\r\n", L.ToArray());
        }

        // ---------------- 操作 ----------------

        void Import()
        {
            OpenFileDialog d = new OpenFileDialog();
            d.Title = "选择 Plato Key 文件";
            d.Filter = "Plato Key (*.safetensors)|*.safetensors|所有文件|*.*";
            try { if (Directory.Exists(keyDir)) d.InitialDirectory = keyDir; } catch { }
            if (d.ShowDialog(this) != DialogResult.OK) return;

            PlatoKeyProbe p = PlatoKey.Probe(d.FileName);
            if (!p.Ok)
            {
                DialogResult r = MessageBox.Show(this,
                    "这个文件不像能用的 Plato Key：\r\n\r\n· " + string.Join("\r\n· ", p.Errors.ToArray())
                    + "\r\n\r\n仍然导入？（导入后引擎多半也用不了）", "检查没过",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (r != DialogResult.Yes) return;
            }

            try
            {
                Directory.CreateDirectory(keyDir);
                string dst = Path.Combine(keyDir, Path.GetFileName(d.FileName));
                bool same = string.Equals(Path.GetFullPath(dst), Path.GetFullPath(d.FileName), StringComparison.OrdinalIgnoreCase);
                if (!same)
                {
                    if (File.Exists(dst))
                    {
                        DialogResult r2 = MessageBox.Show(this,
                            "plato_keys 里已经有同名文件：\r\n" + Path.GetFileName(dst) + "\r\n\r\n覆盖它？",
                            "同名文件", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                        if (r2 != DialogResult.Yes) return;
                    }
                    if (!Core.LinkOrCopy(d.FileName, dst))
                    {
                        MessageBox.Show(this, "导入失败：写不进\r\n" + keyDir, "导入失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }
                }
                SelectedKey = dst;
                Reload();
                SelectByPath(dst);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "导入失败：" + ex.Message, "导入失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        void DeleteSelected()
        {
            PlatoKeyProbe p = Current();
            if (p == null) return;
            DialogResult r = MessageBox.Show(this,
                "把 " + p.FileName + " 移到 plato_keys\\.trash\\ ？\r\n\r\n（不直接删，后悔可以把文件搬回来）",
                "删除", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (r != DialogResult.Yes) return;
            try
            {
                string trash = Path.Combine(keyDir, ".trash");
                Directory.CreateDirectory(trash);
                string dst = Path.Combine(trash, Path.GetFileName(p.Path) + "." + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                File.Move(p.Path, dst);
                SelectedKey = "";
                Reload();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "删除失败：" + ex.Message, "删除失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        void OpenFolder()
        {
            try
            {
                Directory.CreateDirectory(keyDir);
                Process.Start("explorer.exe", "\"" + keyDir + "\"");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "打不开目录：" + ex.Message, "提示");
            }
        }

        void CheckAll()
        {
            Reload();
            int ok = 0, bad = 0;
            foreach (PlatoKeyProbe p in probes) { if (p.Ok) ok++; else bad++; }
            lblStatus.Text = "重新检查完：可用 " + ok + " 个，有问题 " + bad + " 个；目标隐藏维度 " + targetHidden
                + "；配对不是「能用」的会在这里标红。";
            lblStatus.ForeColor = bad > 0 ? Color.FromArgb(232, 168, 120) : Color.FromArgb(150, 226, 186);
        }

        void UseSelected()
        {
            PlatoKeyProbe p = Current();
            if (p == null)
            {
                MessageBox.Show(this, "先选一个 Plato Key。", "提示");
                return;
            }
            bool usable;
            string verdict = PlatoKey.PairVerdict(p, encoders, targetHidden, out usable);
            if (!usable)
            {
                if (p.Ok)
                {
                    if (verdict.IndexOf("目标维度") >= 0)
                    {
                        MessageBox.Show(this, "这个 key 目标维度 " + p.TargetDim + "，H3 的 32B 编码器是 "
                            + targetHidden + "，装上去引擎会拒。\r\n\r\n它大概是别的模型标定出来的。", "不能用",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    List<string> lines = new List<string>();
                    foreach (EncoderInfo e in encoders)
                        lines.Add("· " + PlatoKey.Shorten(e.Name, 36) + " = " + (e.Hidden > 0 ? e.Hidden.ToString() : "读不到隐藏维度"));
                    MessageBox.Show(this,
                        "这个 key 要 " + p.SourceDim + " 维的小编码器，但 models\\text_encoders 里没有匹配的。\r\n\r\n"
                        + (lines.Count > 0 ? "现有的编码器：\r\n" + string.Join("\r\n", lines.ToArray()) : "（一个编码器都没有）")
                        + "\r\n\r\n先把配套的 2B/4B/8B 编码器放进 text_encoders，再来选。",
                        "缺少配套编码器", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                MessageBox.Show(this, "这个 key 有问题，引擎会用不了：\r\n\r\n· "
                    + string.Join("\r\n· ", p.Errors.ToArray()), "不能使用", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            List<EncoderInfo> hit = PlatoKey.MatchingEncoders(encoders, p.SourceDim);
            if (hit.Count == 0)
            {
                List<string> lines = new List<string>();
                foreach (EncoderInfo e in encoders)
                    lines.Add("· " + PlatoKey.Shorten(e.Name, 36) + " = " + (e.Hidden > 0 ? e.Hidden.ToString() : "读不到隐藏维度"));
                MessageBox.Show(this,
                    "这个 key 要 " + p.SourceDim + " 维的小编码器，但 models\\text_encoders 里没有匹配的。\r\n\r\n"
                    + (lines.Count > 0 ? "现有的编码器：\r\n" + string.Join("\r\n", lines.ToArray()) : "（一个编码器都没有）")
                    + "\r\n\r\n先把配套的 2B/4B/8B 编码器放进 text_encoders，再来选。",
                    "缺少配套编码器", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            EncoderInfo pick = hit[0];
            foreach (EncoderInfo e in hit)
                if (string.Equals(e.Path, currentEncoder, StringComparison.OrdinalIgnoreCase)) { pick = e; break; }

            SelectedKey = p.Path;
            SelectedEncoder = pick.Path;
            DialogResult = DialogResult.OK;
            Close();
        }

        // ---------------- 深色标题栏 ----------------

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);
        [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr h, string subApp, string subId);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool RedrawWindow(IntPtr h, IntPtr r, IntPtr region, uint flags);

        /// <summary>标题栏走深色（和主窗口一致；Win10 2004+ / Win11 生效，老系统忽略）。</summary>
        void ApplyDarkFrame()
        {
            try { SetWindowTheme(Handle, "DarkMode_Explorer", null); } catch { }
            try
            {
                int one = 1;
                DwmSetWindowAttribute(Handle, 20, ref one, 4);
                DwmSetWindowAttribute(Handle, 19, ref one, 4);
                int caption = 0x004E4A0C;
                DwmSetWindowAttribute(Handle, 35, ref caption, 4);
                int border = 0x0014100C;
                DwmSetWindowAttribute(Handle, 34, ref border, 4);
                int text = 0x00E6F2F0;
                DwmSetWindowAttribute(Handle, 36, ref text, 4);
            }
            catch { }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyDarkFrame();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            // 有些系统上首个 NC 帧已经画成浅色，重设一次再强制重画边框
            ApplyDarkFrame();
            try { RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, 0x0001 | 0x0100 | 0x0400); } catch { }
        }
    }
}
