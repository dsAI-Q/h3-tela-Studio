// EnvForm.cs - 环境检测窗口（检测 + 一键安装）
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace TelaStudio
{
    public class EnvForm : Form
    {
        string telaExe, modelsDir;
        EnvReport report;
        Thread worker;
        volatile bool busy;

        ListView list;
        Label lblHead, lblSummary;
        ProgressBar bar;
        RichTextBox txtLog;
        Button btnFix, btnAgain, btnPickFf, btnDriver, btnCopy, btnClose;

        /// <summary>环境有变动（装过东西），主界面据此重启 serve。</summary>
        public bool Changed = false;

        public EnvReport Report { get { return report; } }

        public EnvForm(string tela, string models)
        {
            telaExe = (tela ?? "").Trim().Trim('"');
            modelsDir = (models ?? "").Trim().Trim('"');

            Text = "环境检测　·　tela-Studio " + AppInfo.Version;
            ClientSize = new Size(860, 716);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = Color.FromArgb(245, 247, 247);
            try { Icon = Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location); } catch { }

            Panel head = new Panel();
            head.SetBounds(0, 0, 860, 46);
            head.BackColor = Color.FromArgb(12, 74, 78);
            Controls.Add(head);

            lblHead = new Label();
            lblHead.Text = "环境检测";
            lblHead.ForeColor = Color.White;
            lblHead.Font = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold);
            lblHead.SetBounds(14, 8, 300, 30);
            head.Controls.Add(lblHead);

            lblSummary = new Label();
            lblSummary.Text = "正在检测…";
            lblSummary.ForeColor = Color.FromArgb(178, 226, 226);
            lblSummary.SetBounds(340, 12, 500, 24);
            head.Controls.Add(lblSummary);

            list = new ListView();
            list.SetBounds(12, 56, 836, 410);
            list.View = View.Details;
            list.FullRowSelect = true;
            list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            list.MultiSelect = false;
            list.ShowItemToolTips = true;
            list.Font = new Font("Microsoft YaHei UI", 9f);
            list.Columns.Add("项目", 132);
            list.Columns.Add("状态", 56);
            list.Columns.Add("说明", 626);
            Controls.Add(list);

            bar = new ProgressBar();
            bar.SetBounds(12, 472, 836, 16);
            bar.Maximum = 100;
            Controls.Add(bar);

            txtLog = new RichTextBox();
            txtLog.SetBounds(12, 494, 836, 160);
            txtLog.ReadOnly = true;
            txtLog.BackColor = Color.FromArgb(18, 24, 26);
            txtLog.ForeColor = Color.FromArgb(210, 235, 235);
            txtLog.Font = new Font("Consolas", 9f);
            txtLog.Text = "";
            Controls.Add(txtLog);
        DarkScroll.Attach(txtLog);

            btnFix = new Button();
            btnFix.Text = "一键安装缺失项";
            btnFix.SetBounds(12, 660, 148, 34);
            btnFix.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            btnFix.BackColor = Color.FromArgb(22, 130, 110);
            btnFix.ForeColor = Color.White;
            btnFix.Click += delegate { OneClickFix(); };
            Controls.Add(btnFix);

            btnAgain = new Button();
            btnAgain.Text = "重新检测";
            btnAgain.SetBounds(168, 660, 96, 34);
            btnAgain.Click += delegate { StartCheck(); };
            Controls.Add(btnAgain);

            btnPickFf = new Button();
            btnPickFf.Text = "指定 ffmpeg…";
            btnPickFf.SetBounds(272, 660, 116, 34);
            btnPickFf.Click += delegate { PickFfmpeg(); };
            Controls.Add(btnPickFf);

            btnDriver = new Button();
            btnDriver.Text = "驱动下载页";
            btnDriver.SetBounds(396, 660, 104, 34);
            btnDriver.Click += delegate
            {
                EnvFixer.OpenDriverPage();
                Log("已打开 NVIDIA 驱动下载页，装完驱动再点「重新检测」");
            };
            Controls.Add(btnDriver);

            btnCopy = new Button();
            btnCopy.Text = "复制报告";
            btnCopy.SetBounds(508, 660, 96, 34);
            btnCopy.Click += delegate { CopyReport(); };
            Controls.Add(btnCopy);

            btnClose = new Button();
            btnClose.Text = "关闭";
            btnClose.SetBounds(752, 660, 96, 34);
            btnClose.Click += delegate { Close(); };
            Controls.Add(btnClose);

            Shown += delegate { StartCheck(); };
            FormClosing += delegate
            {
                if (busy && MessageBox.Show(this, "还在检测/安装，确定关闭？", "确认",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                {
                    return;
                }
            };
        }

        // ---------------- 检测 ----------------

        void StartCheck()
        {
            if (busy) return;
            busy = true;
            SetBusy(true);
            list.Items.Clear();
            lblSummary.Text = "正在检测…";
            bar.Style = ProgressBarStyle.Marquee;
            bar.MarqueeAnimationSpeed = 30;

            worker = new Thread(delegate ()
            {
                EnvReport r = null;
                try { r = EnvCheck.Run(telaExe, modelsDir); }
                catch (Exception ex)
                {
                    r = new EnvReport();
                    r.Items.Add(new EnvItem("检测出错", EnvState.Fail, ex.Message, EnvFix.None));
                }
                try { if (!IsDisposed && !Disposing) BeginInvoke((Action)delegate { ApplyReport(r); }); } catch { }
            });
            worker.IsBackground = true;
            worker.Start();
        }        void ApplyReport(EnvReport r)
        {
            report = r;
            busy = false;
            bar.Style = ProgressBarStyle.Continuous;
            bar.Value = 0;
            SetBusy(false);

            list.BeginUpdate();
            list.Items.Clear();
            foreach (EnvItem it in r.Items)
            {
                ListViewItem li = new ListViewItem(it.Name);
                li.SubItems.Add(it.Mark + " " + it.StateText);
                li.SubItems.Add(it.Detail);
                li.ForeColor = ColorOf(it.State);
                li.ToolTipText = it.Detail;
                list.Items.Add(li);
            }
            list.EndUpdate();

            lblSummary.Text = r.Summary;
            if (r.HasFatal) lblSummary.ForeColor = Color.FromArgb(255, 168, 168);
            else if (r.WarnCount > 0) lblSummary.ForeColor = Color.FromArgb(255, 226, 150);
            else lblSummary.ForeColor = Color.FromArgb(170, 255, 210);

            Log("检测完成：" + r.Summary);
            foreach (EnvItem it in r.Items)
                if (it.State == EnvState.Fail)
                    Log("缺失 → " + it.Name + "：" + it.Detail);

            List<EnvFix> todo = r.PendingFixes();
            btnFix.Enabled = todo.Count > 0;
            btnFix.Text = todo.Count > 0 ? "一键安装缺失项（" + todo.Count + "）" : "无需安装";
            btnFix.BackColor = todo.Count > 0 ? Color.FromArgb(22, 130, 110) : Color.FromArgb(150, 165, 165);
        }

        static Color ColorOf(EnvState s)
        {
            switch (s)
            {
                case EnvState.Ok: return Color.FromArgb(20, 110, 60);
                case EnvState.Warn: return Color.FromArgb(170, 105, 0);
                case EnvState.Fail: return Color.FromArgb(190, 40, 40);
                default: return Color.Gray;
            }
        }

        // ---------------- 一键安装 ----------------

        void OneClickFix()
        {
            if (busy) return;
            if (report == null) { Log("先点「重新检测」"); return; }

            List<EnvFix> todo = report.PendingFixes();
            if (todo.Count == 0) { Log("没有需要安装的项"); return; }

            // tela 程序 / 模型：走现成的下载窗口，让人自己点（36 GB 不能偷偷开始下）
            bool openDl = false;
            foreach (EnvFix f in todo)
                if (f == EnvFix.Tela || f == EnvFix.Models) openDl = true;

            if (openDl)
            {
                Log("打开下载窗口：请点「① 下载 tela 程序」或「② 下载模型」");
                if (File.Exists(Path.Combine(EnvFixer.PortableDir, "ffmpeg.exe")) == false)
                    Log("提示：下拉到下面可以顺便装 ffmpeg 和运行库");
                using (ModelDownloadForm dlg = new ModelDownloadForm(modelsDir)) dlg.ShowDialog(this);
                Changed = true;
                StartCheck();
                return;
            }

            busy = true;
            SetBusy(true);
            bar.Style = ProgressBarStyle.Continuous;
            bar.Value = 0;

            worker = new Thread(delegate ()
            {
                bool changed = false;
                try
                {
                    foreach (EnvFix f in todo)
                    {
                        if (f == EnvFix.VcRedist)
                        {
                            Log("—— 安装 VC++ 运行库 ——");
                            if (EnvFixer.InstallVcRedist(new Action<string>(Log))) changed = true;
                        }
                        else if (f == EnvFix.Ffmpeg)
                        {
                            Log("—— 安装 ffmpeg ——");
                            if (EnvFixer.InstallFfmpeg(new Action<string>(Log), new Action<int>(SetBar))) changed = true;
                        }
                        else if (f == EnvFix.Driver)
                        {
                            Log("—— 显卡驱动 ——");
                            Log("驱动没法静默安装（NVIDIA 要你选型号），已打开下载页；装完重启再检测");
                            EnvFixer.OpenDriverPage();
                        }
                    }
                    // 人工项（硬件/磁盘/中文路径）只在清单里显示，装不了就直说
                    foreach (EnvItem it in report.Items)
                        if (it.Fix == EnvFix.Manual && it.State != EnvState.Ok)
                            Log("需人工处理 · " + it.Name + "：" + it.Detail);
                }
                catch (Exception ex) { Log("安装过程出错：" + ex.Message); }
                finally
                {
                    Changed = Changed || changed;
                    try { BeginInvoke((Action)delegate { busy = false; SetBusy(false); StartCheck(); }); } catch { }
                }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        void PickFfmpeg()
        {
            OpenFileDialog d = new OpenFileDialog();
            d.Filter = "ffmpeg|ffmpeg.exe|可执行文件|*.exe";
            d.Title = "选择 ffmpeg.exe（用你机器上已有的）";
            if (d.ShowDialog(this) != DialogResult.OK) return;
            string dir = Path.GetDirectoryName(d.FileName);
            EnvFixer.SaveCustomFfmpegDir(dir);
            Changed = true;
            Log("已记住 ffmpeg 目录：" + dir);
            StartCheck();
        }

        void CopyReport()
        {
            if (report == null) { Log("先检测"); return; }
            try
            {
                Clipboard.SetText(report.ToText());
                Log("报告已复制到剪贴板");
            }
            catch (Exception ex) { Log("复制失败：" + ex.Message); }
        }

        // ---------------- UI 线程安全 ----------------

        void SetBusy(bool on)
        {
            if (IsDisposed || Disposing) return;
            try
            {
                if (InvokeRequired) { BeginInvoke((Action)delegate { SetBusy(on); }); return; }
                btnAgain.Enabled = !on;
                btnPickFf.Enabled = !on;
                btnCopy.Enabled = !on;
                btnClose.Enabled = true;
                btnFix.Enabled = !on && report != null && report.PendingFixes().Count > 0;
            }
            catch { }
        }

        void SetBar(int pct)
        {
            if (IsDisposed || Disposing) return;
            try
            {
                if (InvokeRequired) { BeginInvoke((Action)delegate { SetBar(pct); }); return; }
                if (pct < 0) pct = 0;
                if (pct > 100) pct = 100;
                if (bar.Style != ProgressBarStyle.Continuous) bar.Style = ProgressBarStyle.Continuous;
                bar.Value = pct;
            }
            catch { }
        }

        public void Log(string s)
        {
            if (IsDisposed || Disposing) return;
            try
            {
                if (InvokeRequired) { BeginInvoke((Action)delegate { Log(s); }); return; }
                txtLog.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + s + Environment.NewLine);
                txtLog.SelectionStart = txtLog.TextLength;
                txtLog.ScrollToCaret();
            }
            catch { }
        }
    }
}
