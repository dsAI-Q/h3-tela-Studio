// MainForm.cs - tela-Studio 主界面
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace TelaStudio
{
    public class MainForm : Form
    {
        // 头部
        TextBox txtTela, txtModels;
        Label lblExeState, lblStatus, lblMem;
        Button btnPickTela, btnPickModels, btnFree;
        EnvReport envReport;   // 最近一次环境检测结果（不给空就说明还没查）

        // 页签
        TabControl tabs;
        TabPage tabRef, tabFL, tabImg, tabViggle;
        RadioButton rbVigSwap, rbVigEdit;
        TextBox txtVigSrc, txtVigPins, txtPromptVig;
        ListBox lstVigRefs;
        Button btnVigSrc, btnVigRefAdd, btnVigRefClear;
        TextBox txtPromptRef, txtPromptFL, txtPromptImg;
        ListBox lstRefs, lstRefVideos, lstRefAudios;
        TextBox txtFirst, txtLast;
        RadioButton rbT2I, rbImgEdit;
        ListBox lstImgRefs;
        Button btnAddImgRef, btnClearImgRef;
        Button btnAddRef, btnClearRef, btnAddVideo, btnClearVideo, btnAddAudio, btnClearAudio, btnPickFirst, btnPickLast;
        Label lblRefHint;

        // 参数
        NumericUpDown numW, numH, numSec, numSteps, numSeed, numVram;
        NumericUpDown numCfg, numCrf;
        ComboBox cboLora, cboCkpt, cboSampler, cboQuality, cboRefCache;
        NumericUpDown numKeyUntil;
        Label lblFps, lblLoraHint, lblSec;
        CheckBox chkAspectRef, chkAspectFL, chkWide;
        NumericUpDown numWinFrames, numWinOverlap;
        ComboBox cboWinBlend;

        // 输出与日志
        RichTextBox txtLog;
        PictureBox picQr1, picQr2;
        bool showingAd = true;
        StringBuilder runLogBuf = new StringBuilder();
        Font logFont = new Font("Consolas", 9f);

        // 底部
        Button btnStart, btnCancel;
        ProgressBar bar;
        Label lblTimer;

        ServeHost serve = new ServeHost();
        Thread worker;
        volatile bool cancelRequested;
        DateTime runStart;
        System.Windows.Forms.Timer tick;

        /// <summary>无人值守参数（--auto-run 时由 Program 填）。</summary>
        public string AutoMode = "";
        public string AutoPrompt = "";
        public string[] AutoRefs, AutoRefVideos, AutoRefAudios;
        public string AutoFirst = "";
        public string AutoLast = "";
        public int AutoW, AutoH, AutoSecMilli, AutoSteps;
        public string AutoLora = "";
        public string AutoSampler = "";
        public double AutoCfg;
        public int AutoCrf;
        public string AutoOut = "";
        public bool AutoRun;

        public MainForm()
        {
            Text = AppInfo.Title + " " + AppInfo.Version;
            ClientSize = new Size(1020, 922);
            MinimumSize = new Size(900, 680);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(245, 247, 247);
            try { Icon = Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location); } catch { }

            BuildHeader();
            BuildTabs();
            BuildParams();
            BuildLog();
            BuildFooter();

            Load += delegate
            {
                CheckTela();
                RefreshResources();
                StartEnvCheckInBackground();
                ShowAdCard();
                tick = new System.Windows.Forms.Timer();
                tick.Interval = 1000;
                tick.Tick += delegate { UpdateTimer(); };
                tick.Start();
                if (AutoRun)
                {
                    System.Windows.Forms.Timer t2 = new System.Windows.Forms.Timer();
                    t2.Interval = 900;
                    t2.Tick += delegate { t2.Stop(); StartAutoRun(); };
                    t2.Start();
                }
            };
            FormClosing += delegate
            {
                if (worker != null && worker.IsAlive)
                {
                    if (MessageBox.Show(this, "正在生成，确定退出？", "确认", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                        return;
                    cancelRequested = true;
                }
                try { serve.Stop(); } catch { }
            };
        }

        // ---------------- 头部 ----------------

        void BuildHeader()
        {
            Panel head = new Panel();
            head.SetBounds(0, 0, 1020, 66);
            head.BackColor = Color.FromArgb(12, 74, 78);
            Controls.Add(head);
            head.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            head.Width = ClientSize.Width;

            Label title = new Label();
            title.Text = "大圣Ai · tela-Studio";
            title.ForeColor = Color.White;
            title.Font = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold);
            title.SetBounds(14, 6, 300, 30);
            head.Controls.Add(title);

            Label sub = new Label();
            sub.Text = "sfumato tela · MiniMax-H3 本地推理";
            sub.ForeColor = Color.FromArgb(178, 226, 226);
            sub.SetBounds(14, 38, 300, 20);
            head.Controls.Add(sub);

            Label l1 = new Label();
            l1.Text = "tela 程序";
            l1.ForeColor = Color.FromArgb(200, 235, 235);
            l1.SetBounds(330, 8, 70, 20);
            head.Controls.Add(l1);

            txtTela = new TextBox();
            txtTela.SetBounds(404, 5, 380, 24);
            txtTela.Text = AppInfo.DefaultTelaExe;
            txtTela.TextChanged += delegate { CheckTela(); };
            txtTela.Enter += delegate { txtTela.SelectAll(); };
            txtTela.LostFocus += delegate { AcceptTelaPath(txtTela.Text); };
            txtTela.AllowDrop = true;
            txtTela.DragEnter += delegate(object s, DragEventArgs e)
            { e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; };
            txtTela.DragDrop += delegate(object s, DragEventArgs e)
            {
                string[] fs = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (fs != null && fs.Length > 0) AcceptTelaPath(fs[0]);
            };
            head.Controls.Add(txtTela);

            btnPickTela = new Button();
            btnPickTela.Text = "选择";
            btnPickTela.SetBounds(790, 4, 56, 25);
            btnPickTela.Click += delegate { PickTela(); };
            head.Controls.Add(btnPickTela);

            lblExeState = new Label();
            lblExeState.SetBounds(330, 34, 660, 20);
            lblExeState.Text = "检查中…";
            lblExeState.ForeColor = Color.FromArgb(255, 226, 150);
            head.Controls.Add(lblExeState);

            AddStretch(head, StretchMode.W);
            AddStretch(txtTela, StretchMode.W);
            AddStretch(btnPickTela, StretchMode.MoveX);
            AddStretch(lblExeState, StretchMode.W);
        }

        void AcceptTelaPath(string raw)
        {
            string p = (raw ?? "").Trim().Trim('"');
            if (p.Length == 0) return;
            if (Directory.Exists(p))
            {
                string cand = Path.Combine(p, "tela.exe");
                if (!File.Exists(cand)) cand = Path.Combine(p, "bin", "tela.exe");
                if (File.Exists(cand)) { txtTela.Text = cand; return; }
            }
            if (p != txtTela.Text) txtTela.Text = p;
            CheckTela();
        }

        void PickTela()
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.ShowImageMargin = false;
            ToolStripMenuItem a = new ToolStripMenuItem("选择 tela.exe 文件…");
            a.Click += delegate
            {
                OpenFileDialog d = new OpenFileDialog();
                d.Filter = "tela 程序|tela.exe|可执行文件|*.exe";
                d.Title = "选择 tela.exe";
                try { d.InitialDirectory = Path.GetDirectoryName(txtTela.Text); } catch { }
                if (d.ShowDialog(this) == DialogResult.OK) txtTela.Text = d.FileName;
            };
            ToolStripMenuItem b = new ToolStripMenuItem("选择 tela 所在的文件夹…");
            b.Click += delegate
            {
                FolderBrowserDialog d = new FolderBrowserDialog();
                d.Description = "选择包含 tela.exe 的文件夹（或解压目录，会自动找 bin\\tela.exe）";
                try { d.SelectedPath = Path.GetDirectoryName(txtTela.Text); } catch { }
                if (d.ShowDialog(this) == DialogResult.OK) AcceptTelaPath(d.SelectedPath);
            };
            m.Items.Add(a);
            m.Items.Add(b);
            m.Show(btnPickTela, new Point(0, btnPickTela.Height));
        }

        void CheckTela()
        {
            if (lblExeState == null) return;
            string p = (txtTela.Text ?? "").Trim().Trim('"');
            if (Directory.Exists(p))
            {
                lblExeState.Text = "这是文件夹，要指到里面的 tela.exe；点「选择」→「选择 tela 所在的文件夹」也行";
                lblExeState.ForeColor = Color.FromArgb(255, 210, 120);
                return;
            }
            if (!File.Exists(p))
            {
                lblExeState.Text = "程序不存在，请重新选择（可粘贴路径或把 tela.exe 拖进来）";
                lblExeState.ForeColor = Color.FromArgb(255, 190, 190);
                return;
            }
            string ver = Core.TelaVersion(p);
            lblExeState.Text = "程序就绪" + (ver.Length > 0 ? "　tela " + ver : "")
                + "　模型目录 " + (Directory.Exists(txtModels.Text) ? "存在" : "未找到") + EnvTail();
            lblExeState.ForeColor = (envReport != null && envReport.HasFatal)
                ? Color.FromArgb(255, 190, 190)
                : Color.FromArgb(170, 255, 210);
        }

        /// <summary>头部第三行只加一小段环境结论，不抢位置。</summary>
        string EnvTail()
        {
            if (envReport == null) return "";
            if (envReport.HasFatal) return "　环境：× " + envReport.Summary + "（点「环境检测」）";
            if (envReport.WarnCount > 0) return "　环境：! " + envReport.Summary;
            return "　环境：√ " + envReport.Summary;
        }

        void OpenEnvForm()
        {
            using (EnvForm dlg = new EnvForm(txtTela.Text.Trim(), txtModels.Text.Trim()))
            {
                dlg.ShowDialog(this);
                envReport = dlg.Report;
                if (dlg.Changed)
                {
                    try { serve.Stop(); } catch { }
                    Log("环境有更新，已关掉 tela serve（下次生成会重新加载）");
                }
            }
            CheckTela();
            RefreshResources();
        }

        void StartEnvCheckInBackground()
        {
            string exe = txtTela.Text.Trim();
            string md = txtModels.Text.Trim();
            System.Threading.Thread t = new System.Threading.Thread(delegate ()
            {
                try
                {
                    EnvReport r = EnvCheck.Run(exe, md);
                    envReport = r;
                    try { BeginInvoke((Action)delegate { CheckTela(); }); } catch { }
                }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        // ---------------- 页签 ----------------

        void BuildTabs()
        {
            tabs = new TabControl();
            tabs.SetBounds(12, 74, 996, 356);
            tabs.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            tabs.SelectedIndexChanged += delegate { SyncMode(); };
            Controls.Add(tabs);

            tabRef = new TabPage("多模态参考 Ref2VA");
            tabRef.BackColor = Color.White;
            tabs.TabPages.Add(tabRef);

            Label r1 = new Label();
            r1.Text = "提示词（中文可用；图→<Picture N>，视频→<Video N>，音频→<Audio N>）";
            r1.SetBounds(12, 6, 900, 20);
            tabRef.Controls.Add(r1);
            txtPromptRef = MakePrompt();
            txtPromptRef.SetBounds(12, 26, 996, 92);
            tabRef.Controls.Add(txtPromptRef);

            // ---- 三个列表：图 / 视频 / 音频 ----
            string[] heads = new string[] { "参考图（最多 9 张）", "参考视频（最多 3 段，含音频轨）", "参考音频（最多 3 段）" };
            int[] xs = new int[] { 12, 336, 660 };
            for (int i = 0; i < 3; i++)
            {
                Label h = new Label();
                h.Text = heads[i];
                h.SetBounds(xs[i], 124, 300, 20);
                tabRef.Controls.Add(h);
            }

            lstRefs = MakeRefList(xs[0], 142, "图");
            lstRefVideos = MakeRefList(xs[1], 142, "视频");
            lstRefAudios = MakeRefList(xs[2], 142, "音频");

            btnAddRef = MakeRefBtn("添加…", xs[0], 222, delegate
            {
                OpenFileDialog d = new OpenFileDialog();
                d.Filter = "图片|*.png;*.jpg;*.jpeg;*.webp;*.bmp";
                d.Multiselect = true;
                d.Title = "选择参考图（第一张是 <Picture 1>）";
                if (d.ShowDialog(this) == DialogResult.OK) foreach (string f in d.FileNames) AddRef(f);
            });
            btnClearRef = MakeRefBtn("清空", xs[0] + 84, 222, delegate { lstRefs.Items.Clear(); RefreshRefHint(); });

            btnAddVideo = MakeRefBtn("添加…", xs[1], 222, delegate
            {
                OpenFileDialog d = new OpenFileDialog();
                d.Filter = "视频|*.mp4;*.webm;*.mov;*.mkv|所有文件|*.*";
                d.Multiselect = true;
                d.Title = "选择参考视频（第一段是 <Video 1>）";
                if (d.ShowDialog(this) == DialogResult.OK) foreach (string f in d.FileNames) AddRefVideo(f);
            });
            btnClearVideo = MakeRefBtn("清空", xs[1] + 84, 222, delegate { lstRefVideos.Items.Clear(); RefreshRefHint(); });

            btnAddAudio = MakeRefBtn("添加…", xs[2], 222, delegate
            {
                OpenFileDialog d = new OpenFileDialog();
                d.Filter = "音频|*.wav;*.mp3;*.m4a;*.flac;*.ogg|所有文件|*.*";
                d.Multiselect = true;
                d.Title = "选择参考音频（第一段是 <Audio 1>）";
                if (d.ShowDialog(this) == DialogResult.OK) foreach (string f in d.FileNames) AddRefAudio(f);
            });
            btnClearAudio = MakeRefBtn("清空", xs[2] + 84, 222, delegate { lstRefAudios.Items.Clear(); RefreshRefHint(); });

            lblRefHint = new Label();
            lblRefHint.Text = "中文路径会自动转存副本，原图/原视频不动";
            lblRefHint.ForeColor = Color.Gray;
            lblRefHint.SetBounds(12, 254, 996, 20);
            tabRef.Controls.Add(lblRefHint);

            chkAspectRef = new CheckBox();
            chkAspectRef.Text = "按首图宽高比（总像素不变，自动对齐 32）";
            chkAspectRef.SetBounds(12, 276, 660, 24);
            tabRef.Controls.Add(chkAspectRef);

            // FL2VA
            tabFL = new TabPage("首尾帧 FL2VA");
            tabFL.BackColor = Color.White;
            tabs.TabPages.Add(tabFL);

            Label f1 = new Label(); f1.Text = "提示词"; f1.SetBounds(12, 8, 300, 20);
            tabFL.Controls.Add(f1);
            txtPromptFL = MakePrompt();
            txtPromptFL.SetBounds(12, 30, 660, 100);
            tabFL.Controls.Add(txtPromptFL);

            Label f2 = new Label(); f2.Text = "首帧（必填）"; f2.SetBounds(12, 140, 200, 20);
            tabFL.Controls.Add(f2);
            txtFirst = new TextBox(); txtFirst.SetBounds(12, 162, 560, 24);
            tabFL.Controls.Add(txtFirst);
            btnPickFirst = new Button(); btnPickFirst.Text = "选择…"; btnPickFirst.SetBounds(580, 161, 80, 26);
            btnPickFirst.Click += delegate
            {
                OpenFileDialog d = new OpenFileDialog();
                d.Filter = "图片|*.png;*.jpg;*.jpeg;*.webp;*.bmp";
                if (d.ShowDialog(this) == DialogResult.OK) txtFirst.Text = d.FileName;
            };
            tabFL.Controls.Add(btnPickFirst);

            Label f3 = new Label(); f3.Text = "尾帧（可空，空了让它自由收尾）"; f3.SetBounds(12, 192, 400, 20);
            tabFL.Controls.Add(f3);
            txtLast = new TextBox(); txtLast.SetBounds(12, 214, 560, 24);
            tabFL.Controls.Add(txtLast);
            btnPickLast = new Button(); btnPickLast.Text = "选择…"; btnPickLast.SetBounds(580, 213, 80, 26);
            btnPickLast.Click += delegate
            {
                OpenFileDialog d = new OpenFileDialog();
                d.Filter = "图片|*.png;*.jpg;*.jpeg;*.webp;*.bmp";
                if (d.ShowDialog(this) == DialogResult.OK) txtLast.Text = d.FileName;
            };
            tabFL.Controls.Add(btnPickLast);

            Label f4 = new Label();
            f4.Text = "首帧必填；只放首帧也可以跑（尾帧自由生成）";
            f4.ForeColor = Color.Gray; f4.SetBounds(12, 246, 660, 20);
            tabFL.Controls.Add(f4);

            chkAspectFL = new CheckBox();
            chkAspectFL.Text = "按首帧宽高比（总像素不变，自动对齐 32）";
            chkAspectFL.SetBounds(12, 268, 660, 24);
            tabFL.Controls.Add(chkAspectFL);

            // AI 生图（文生图 / 图像编辑）
            tabImg = new TabPage("AI 生图");
            tabImg.BackColor = Color.White;
            tabs.TabPages.Add(tabImg);

            Label i1 = new Label();
            i1.Text = "提示词（中文可用）";
            i1.SetBounds(12, 6, 600, 20);
            tabImg.Controls.Add(i1);
            txtPromptImg = MakePrompt();
            txtPromptImg.SetBounds(12, 26, 996, 108);
            tabImg.Controls.Add(txtPromptImg);

            rbT2I = new RadioButton();
            rbT2I.Text = "文生图（只给提示词）";
            rbT2I.SetBounds(12, 142, 260, 24);
            rbT2I.Checked = true;
            rbT2I.CheckedChanged += delegate { SyncImgMode(); };
            tabImg.Controls.Add(rbT2I);

            rbImgEdit = new RadioButton();
            rbImgEdit.Text = "图像编辑（给参考图，按提示词改）";
            rbImgEdit.SetBounds(290, 142, 360, 24);
            rbImgEdit.CheckedChanged += delegate { SyncImgMode(); };
            tabImg.Controls.Add(rbImgEdit);

            Label i2 = new Label();
            i2.Text = "参考图（图像编辑用，最多 4 张；第一张是 <Picture 1>）";
            i2.SetBounds(12, 172, 600, 20);
            tabImg.Controls.Add(i2);
            lstImgRefs = new ListBox();
            lstImgRefs.SetBounds(12, 194, 500, 96);
            lstImgRefs.HorizontalScrollbar = true;
            lstImgRefs.AllowDrop = true;
            lstImgRefs.DragEnter += delegate(object s, DragEventArgs e)
            { e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; };
            lstImgRefs.DragDrop += delegate(object s, DragEventArgs e)
            {
                string[] fs = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (fs != null) foreach (string f in fs) AddImgRef(f);
            };
            tabImg.Controls.Add(lstImgRefs);

            btnAddImgRef = new Button();
            btnAddImgRef.Text = "添加…";
            btnAddImgRef.SetBounds(12, 296, 80, 26);
            btnAddImgRef.Click += delegate
            {
                OpenFileDialog d = new OpenFileDialog();
                d.Filter = "图片|*.png;*.jpg;*.jpeg;*.webp;*.bmp";
                d.Multiselect = true;
                d.Title = "选择参考图";
                if (d.ShowDialog(this) == DialogResult.OK) foreach (string f in d.FileNames) AddImgRef(f);
            };
            tabImg.Controls.Add(btnAddImgRef);

            btnClearImgRef = new Button();
            btnClearImgRef.Text = "清空";
            btnClearImgRef.SetBounds(96, 296, 70, 26);
            btnClearImgRef.Click += delegate { lstImgRefs.Items.Clear(); };
            tabImg.Controls.Add(btnClearImgRef);

            Label i3 = new Label();
            i3.Text = "文生图建议用 image checkpoint（minimax-h3-image-int4）；图像编辑用 ref2va 也出图。";
            i3.ForeColor = Color.Gray;
            i3.SetBounds(520, 200, 480, 40);
            tabImg.Controls.Add(i3);

            SyncImgMode();

            // ---------------- Viggle 重制 ----------------
            tabViggle = new TabPage("Viggle 重制");
            tabViggle.BackColor = Color.White;
            tabs.TabPages.Add(tabViggle);

            rbVigSwap = new RadioButton();
            rbVigSwap.Text = "角色互换（把视频里的人换成参考图的人）";
            rbVigSwap.SetBounds(12, 6, 380, 22);
            rbVigSwap.Checked = true;
            tabViggle.Controls.Add(rbVigSwap);

            rbVigEdit = new RadioButton();
            rbVigEdit.Text = "视频剪辑（按提示词改视频内容）";
            rbVigEdit.SetBounds(400, 6, 340, 22);
            tabViggle.Controls.Add(rbVigEdit);

            Label v2 = new Label();
            v2.Text = "源视频（必填，带动作/表情的那段）";
            v2.SetBounds(12, 34, 400, 20);
            tabViggle.Controls.Add(v2);
            txtVigSrc = new TextBox();
            txtVigSrc.SetBounds(12, 56, 700, 24);
            tabViggle.Controls.Add(txtVigSrc);
            btnVigSrc = new Button();
            btnVigSrc.Text = "选择…";
            btnVigSrc.SetBounds(720, 55, 80, 26);
            btnVigSrc.Click += delegate
            {
                OpenFileDialog d = new OpenFileDialog();
                d.Filter = "视频|*.mp4;*.webm;*.mov;*.mkv";
                d.Title = "选择源视频";
                if (d.ShowDialog(this) == DialogResult.OK) txtVigSrc.Text = d.FileName;
            };
            tabViggle.Controls.Add(btnVigSrc);

            Label v3 = new Label();
            v3.Text = "参考图（1~2 张：人物 / 造型）";
            v3.SetBounds(12, 86, 400, 20);
            tabViggle.Controls.Add(v3);
            lstVigRefs = new ListBox();
            lstVigRefs.SetBounds(12, 108, 480, 86);
            lstVigRefs.HorizontalScrollbar = true;
            tabViggle.Controls.Add(lstVigRefs);
            btnVigRefAdd = new Button();
            btnVigRefAdd.Text = "添加…";
            btnVigRefAdd.SetBounds(12, 198, 80, 26);
            btnVigRefAdd.Click += delegate
            {
                OpenFileDialog d = new OpenFileDialog();
                d.Filter = "图片|*.png;*.jpg;*.jpeg;*.webp;*.bmp";
                d.Multiselect = true;
                if (d.ShowDialog(this) == DialogResult.OK)
                    foreach (string f in d.FileNames)
                    {
                        if (lstVigRefs.Items.Count >= 2) { Log("Viggle 参考图最多 2 张"); break; }
                        lstVigRefs.Items.Add(f);
                    }
            };
            tabViggle.Controls.Add(btnVigRefAdd);
            btnVigRefClear = new Button();
            btnVigRefClear.Text = "清空";
            btnVigRefClear.SetBounds(100, 198, 70, 26);
            btnVigRefClear.Click += delegate { lstVigRefs.Items.Clear(); };
            tabViggle.Controls.Add(btnVigRefClear);

            Label v4 = new Label();
            v4.Text = "锁定帧 pins（可选，逗号分隔，如 12,184；留空自动）";
            v4.SetBounds(520, 86, 480, 20);
            tabViggle.Controls.Add(v4);
            txtVigPins = new TextBox();
            txtVigPins.SetBounds(520, 108, 200, 24);
            tabViggle.Controls.Add(txtVigPins);

            Label v5 = new Label();
            v5.Text = "需要 Viggle 模型：viggle_remake_swap / viggle_remake_edit（INT8），用「下载…」补。";
            v5.ForeColor = Color.Gray;
            v5.SetBounds(520, 140, 480, 40);
            tabViggle.Controls.Add(v5);

            Label v7 = new Label();
            v7.Text = "锁定帧保持到进度";
            v7.SetBounds(740, 86, 140, 20);
            tabViggle.Controls.Add(v7);
            numKeyUntil = new NumericUpDown();
            numKeyUntil.SetBounds(740, 108, 70, 24);
            numKeyUntil.DecimalPlaces = 2;
            numKeyUntil.Increment = 0.1m;
            numKeyUntil.Minimum = 0m;
            numKeyUntil.Maximum = 1m;
            numKeyUntil.Value = 0.9m;
            tabViggle.Controls.Add(numKeyUntil);
            Label v8 = new Label();
            v8.Text = "0.9 = 前 4 步锁着，后面放开";
            v8.ForeColor = Color.Gray;
            v8.SetBounds(816, 111, 220, 20);
            tabViggle.Controls.Add(v8);

            Label v6 = new Label();
            v6.Text = "提示词（中文可用）";
            v6.SetBounds(12, 230, 400, 20);
            tabViggle.Controls.Add(v6);
            txtPromptVig = MakePrompt();
            txtPromptVig.SetBounds(12, 252, 996, 60);
            tabViggle.Controls.Add(txtPromptVig);
        }

        void SyncImgMode()
        {
            if (lstImgRefs == null) return;
            bool edit = rbImgEdit != null && rbImgEdit.Checked;
            lstImgRefs.Enabled = edit;
            btnAddImgRef.Enabled = edit;
            btnClearImgRef.Enabled = edit;
        }

        void AddImgRef(string f)
        {
            if (lstImgRefs.Items.Count >= 4) { Log("图像编辑参考图最多 4 张"); return; }
            lstImgRefs.Items.Add(f);
        }

        TextBox MakePrompt()
        {
            TextBox t = new TextBox();
            t.Multiline = true;
            t.ScrollBars = ScrollBars.Vertical;
            t.Font = new Font("Microsoft YaHei UI", 9.5f);
            return t;
        }

        void AddRef(string f)
        {
            if (lstRefs.Items.Count >= 9) { Log("参考图最多 9 张"); return; }
            lstRefs.Items.Add(f);
            RefreshRefHint();
        }

        void AddRefVideo(string f)
        {
            if (lstRefVideos.Items.Count >= 3) { Log("参考视频最多 3 段"); return; }
            lstRefVideos.Items.Add(f);
            RefreshRefHint();
        }

        void AddRefAudio(string f)
        {
            if (lstRefAudios.Items.Count >= 3) { Log("参考音频最多 3 段"); return; }
            lstRefAudios.Items.Add(f);
            RefreshRefHint();
        }

        ListBox MakeRefList(int x, int y, string kind)
        {
            ListBox lb = new ListBox();
            lb.SetBounds(x, y, 300, 86);
            lb.HorizontalScrollbar = true;
            lb.AllowDrop = true;
            lb.DragEnter += delegate(object s, DragEventArgs e)
            { e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; };
            lb.DragDrop += delegate(object s, DragEventArgs e)
            {
                string[] fs = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (fs != null) foreach (string f in fs) AddByKind(f, kind);
            };
            tabRef.Controls.Add(lb);
            return lb;
        }

        void AddByKind(string f, string kind)
        {
            string ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext == ".mp4" || ext == ".webm" || ext == ".mov" || ext == ".mkv") AddRefVideo(f);
            else if (ext == ".wav" || ext == ".mp3" || ext == ".m4a" || ext == ".flac" || ext == ".ogg") AddRefAudio(f);
            else AddRef(f);
        }

        Button MakeRefBtn(string text, int x, int y, EventHandler click)
        {
            Button b = new Button();
            b.Text = text;
            b.SetBounds(x, y, 80, 26);
            b.Click += click;
            tabRef.Controls.Add(b);
            return b;
        }

        void RefreshRefHint()
        {
            if (lblRefHint == null) return;
            lblRefHint.Text = "图 " + lstRefs.Items.Count + " / 9　视频 " + lstRefVideos.Items.Count
                + " / 3　音频 " + lstRefAudios.Items.Count + " / 3　（中文路径自动转存副本，原文件不动）";
        }

        // ---------------- 参数 ----------------

        void BuildParams()
        {
            Panel p = new Panel();
            p.SetBounds(12, 436, 996, 226);
            p.BackColor = Color.White;
            p.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(p);
            p.BorderStyle = BorderStyle.FixedSingle;

            int y = 10;
            MkLabel(p, "分辨率", 10, y);
            numW = MkNum(p, 70, y - 3, 70, 64, 2048, 32, 832);
            Label x = new Label(); x.Text = "×"; x.SetBounds(144, y, 16, 20); p.Controls.Add(x);
            numH = MkNum(p, 162, y - 3, 70, 64, 2048, 32, 480);

            lblSec = MkLabel(p, "时长(秒)", 250, y);
            numSec = MkNum(p, 316, y - 3, 70, 0.25m, 40m, 0.25m, 2m);
            numSec.DecimalPlaces = 2;
            lblFps = new Label();
            lblFps.SetBounds(392, y, 150, 20);
            lblFps.ForeColor = Color.Gray;
            p.Controls.Add(lblFps);
            ToolTip tipFps = new ToolTip();
            tipFps.SetToolTip(lblFps, "tela 只支持 17k+5 帧（22/39/56/73/124/141…），你填的秒数会自动对齐到最近的标准帧数");
            tipFps.SetToolTip(numSec, "填秒数；实际帧数看右边（tela 只认 17k+5 帧）");
            numSec.ValueChanged += delegate { RefreshFps(); };
            RefreshFps();

            MkLabel(p, "步数", 550, y);
            numSteps = MkNum(p, 592, y - 3, 60, 1, 50, 1, 5);

            MkLabel(p, "种子", 664, y);
            numSeed = MkNum(p, 706, y - 3, 70, -1, 2147483647, 1, -1);

            MkLabel(p, "显存预算", 790, y);
            numVram = MkNum(p, 860, y - 3, 70, 0, 96000, 512, 0);

            y = 44;
            MkLabel(p, "模型", 10, y);
            cboCkpt = new ComboBox();
            cboCkpt.SetBounds(70, y - 3, 340, 24);
            cboCkpt.DropDownStyle = ComboBoxStyle.DropDownList;
            p.Controls.Add(cboCkpt);

            MkLabel(p, "LoRA", 430, y);
            cboLora = new ComboBox();
            cboLora.SetBounds(478, y - 3, 380, 24);
            cboLora.DropDownStyle = ComboBoxStyle.DropDownList;
            cboLora.SelectedIndexChanged += delegate { RefreshLoraHint(); };
            p.Controls.Add(cboLora);

            MkLabel(p, "模型目录", 10, y + 34);
            txtModels = new TextBox();
            txtModels.SetBounds(86, y + 31, 500, 24);
            txtModels.Text = AppInfo.DefaultModels;
            txtModels.LostFocus += delegate { RefreshResources(); };
            p.Controls.Add(txtModels);
            btnPickModels = new Button(); btnPickModels.Text = "选择…";
            btnPickModels.SetBounds(594, y + 30, 70, 26);
            btnPickModels.Click += delegate
            {
                FolderBrowserDialog d = new FolderBrowserDialog();
                d.Description = "选择模型根目录（含 diffusion_models / text_encoders / vae / loras）";
                try { d.SelectedPath = txtModels.Text; } catch { }
                if (d.ShowDialog(this) == DialogResult.OK) { txtModels.Text = d.SelectedPath; RefreshResources(); }
            };
            p.Controls.Add(btnPickModels);

            lblLoraHint = new Label();
            lblLoraHint.Text = "";
            lblLoraHint.ForeColor = Color.Gray;
            lblLoraHint.SetBounds(674, y + 34, 320, 20);
            p.Controls.Add(lblLoraHint);

            // ---- 第 4 行：画质相关 ----
            y = 112;
            MkLabel(p, "采样器", 10, y);
            cboSampler = new ComboBox();
            cboSampler.SetBounds(68, y - 3, 104, 24);
            cboSampler.DropDownStyle = ComboBoxStyle.DropDownList;
            cboSampler.Items.AddRange(new object[] { "lcm 快速", "euler 质量", "piflow" });
            cboSampler.SelectedIndex = 0;
            p.Controls.Add(cboSampler);

            MkLabel(p, "CFG", 180, y);
            numCfg = MkNum(p, 216, y - 3, 52, 1m, 20m, 0.5m, 1m);
            numCfg.DecimalPlaces = 1;

            MkLabel(p, "CRF", 278, y);
            numCrf = MkNum(p, 312, y - 3, 50, 0, 51, 1, 16);

            MkLabel(p, "质量档", 372, y);
            cboQuality = new ComboBox();
            cboQuality.SetBounds(424, y - 3, 230, 24);
            cboQuality.DropDownStyle = ComboBoxStyle.DropDownList;
            cboQuality.Items.AddRange(new object[] {
                "自定义",
                "快速（lcm 5 步，约 10 秒）",
                "标准（euler 12 步 + CFG 3，约 40 秒）",
                "高质量（euler 20 步 + CFG 3，约 75 秒）"
            });
            cboQuality.SelectedIndex = 0;
            cboQuality.SelectedIndexChanged += delegate { ApplyQualityPreset(); };
            p.Controls.Add(cboQuality);

            Label qh = new Label();
            qh.Text = "有重影 → 用「质量档」";
            qh.ForeColor = Color.Gray;
            qh.SetBounds(662, y, 200, 20);
            p.Controls.Add(qh);

            // ---- 第 5 行：参考缓存（DnA，Ref2VA 反复用同一张参考图时提速）----
            MkLabel(p, "参考缓存", 10, 154);
            cboRefCache = new ComboBox();
            cboRefCache.SetBounds(80, 151, 150, 24);
            cboRefCache.DropDownStyle = ComboBoxStyle.DropDownList;
            cboRefCache.Items.AddRange(new object[] { "关闭", "auto（自动判断）", "dna", "dna:0,3" });
            cboRefCache.SelectedIndex = 0;
            p.Controls.Add(cboRefCache);

            Label rcHint = new Label();
            rcHint.Text = "DnA：同一批参考图连续生成时省掉重复编码（第一次略慢）；要 tela 0.4.24 以上";
            rcHint.ForeColor = Color.Gray;
            rcHint.SetBounds(240, 154, 620, 20);
            p.Controls.Add(rcHint);

            // ---- 第 6 行：长视频窗口化 ----
            chkWide = new CheckBox();
            chkWide.Text = "长视频窗口化（6 秒以上必开）";
            chkWide.SetBounds(10, 190, 260, 24);
            p.Controls.Add(chkWide);

            MkLabel(p, "窗口帧数", 280, 194);
            numWinFrames = MkNum(p, 350, 188, 60, 17, 400, 1, 141);

            MkLabel(p, "重叠", 420, 194);
            numWinOverlap = MkNum(p, 462, 188, 55, 0, 200, 1, 39);

            MkLabel(p, "混合", 528, 194);
            cboWinBlend = new ComboBox();
            cboWinBlend.SetBounds(568, 188, 100, 24);
            cboWinBlend.DropDownStyle = ComboBoxStyle.DropDownList;
            cboWinBlend.Items.AddRange(new object[] { "auto", "average", "pin" });
            cboWinBlend.SelectedIndex = 0;
            p.Controls.Add(cboWinBlend);

            Label wh = new Label();
            wh.Text = "长视频提示词里用 || 分隔每段节拍";
            wh.ForeColor = Color.Gray;
            wh.SetBounds(680, 192, 300, 20);
            p.Controls.Add(wh);

            AddStretch(p, StretchMode.W);
            AddStretch(cboLora, StretchMode.W);
            AddStretch(txtModels, StretchMode.W);
            AddStretch(btnPickModels, StretchMode.MoveX);
            AddStretch(lblLoraHint, StretchMode.MoveX);
            AddStretch(cboQuality, StretchMode.W);
        }

        /// <summary>选「质量档」自动套采样器/步数/CFG。</summary>
        void ApplyQualityPreset()
        {
            int i = cboQuality.SelectedIndex;
            if (i <= 0) return;
            if (i == 1) { cboSampler.SelectedIndex = 0; numSteps.Value = 5; numCfg.Value = 1.0m; numCrf.Value = 18; }
            else if (i == 2) { cboSampler.SelectedIndex = 1; numSteps.Value = 12; numCfg.Value = 3.0m; numCrf.Value = 14; }
            else { cboSampler.SelectedIndex = 1; numSteps.Value = 20; numCfg.Value = 3.0m; numCrf.Value = 12; }
            RefreshLoraHint();
        }

        string SamplerName()
        {
            if (cboSampler.SelectedIndex == 1) return "euler";
            if (cboSampler.SelectedIndex == 2) return "piflow";
            return "lcm";
        }

        Label MkLabel(Control parent, string text, int x, int y)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.SetBounds(x, y, 60, 20);
            parent.Controls.Add(l);
            return l;
        }

        NumericUpDown MkNum(Control parent, int x, int y, int w, decimal min, decimal max, decimal step, decimal val)
        {
            NumericUpDown n = new NumericUpDown();
            n.SetBounds(x, y, w, 24);
            n.Minimum = min; n.Maximum = max; n.Increment = step; n.Value = val;
            parent.Controls.Add(n);
            return n;
        }

        void RefreshFps()
        {
            if (lblFps == null) return;
            int want = (int)Math.Round((double)numSec.Value * 24);
            if (want < 1) want = 1;
            int frames = Core.SnapFrames(want);
            lblFps.Text = "= " + frames + " 帧 · " + Core.FramesToSeconds(frames).ToString("0.00") + " 秒";
            lblFps.ForeColor = frames != want ? Color.FromArgb(190, 120, 0) : Color.Gray;
        }

        void RefreshLoraHint()
        {
            if (lblLoraHint == null) return;
            string s = cboLora.SelectedIndex <= 0 ? "" : cboLora.SelectedItem.ToString();
            lblLoraHint.Text = s.Length == 0 ? "" : ":branch 挂载（自动）";
        }

        // ---------------- 日志 ----------------

        void BuildLog()
        {
            txtLog = new RichTextBox();
            txtLog.SetBounds(12, 670, 996, 168);
            txtLog.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            txtLog.ReadOnly = true;
            txtLog.BackColor = Color.FromArgb(18, 24, 26);
            txtLog.ForeColor = Color.FromArgb(210, 235, 235);
            txtLog.Font = logFont;
            txtLog.BorderStyle = BorderStyle.None;
            txtLog.DoubleClick += delegate { try { if (showingAd) ShowRunLog(); else ShowAdCard(); } catch { } };
            Controls.Add(txtLog);

            // 两张二维码压在日志框右侧（不单独加框）
            picQr1 = MakeQrPicture("qr_group.png", "qr_group.png", 798, 676, 98, 98);
            picQr2 = MakeQrPicture("qr_comfy.png", "qr_comfy.png", 904, 676, 96, 96);
        }

        PictureBox MakeQrPicture(string resName, string fileName, int x, int y, int w, int h)
        {
            PictureBox p = new PictureBox();
            p.SetBounds(x, y, w, h);
            p.BackColor = Color.White;
            p.SizeMode = PictureBoxSizeMode.Zoom;
            p.BorderStyle = BorderStyle.None;
            p.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            Bitmap bm = LoadResImage(resName, fileName);
            if (bm != null) p.Image = bm;
            Controls.Add(p);
            p.BringToFront();
            return p;
        }

        // 资源里取图，取不到再找程序目录同名文件
        static Bitmap LoadResImage(string resName, string fileName)
        {
            try
            {
                System.Reflection.Assembly asm = System.Reflection.Assembly.GetExecutingAssembly();
                using (Stream s = asm.GetManifestResourceStream(resName))
                    if (s != null) return new Bitmap(s);
            }
            catch { }
            try
            {
                string fp = Path.Combine(AppInfo.AppDir, fileName);
                if (File.Exists(fp)) return new Bitmap(fp);
            }
            catch { }
            return null;
        }

        static string RtfText(string s)
        {
            if (s == null) return "";
            return s.Replace("\\", "\\\\").Replace("{", "\\{").Replace("}", "\\}")
                    .Replace("\r", "").Replace("\n", " ");
        }

        static void AddAdLinkLine(StringBuilder sb, string label, string url, int fs, string sls)
        {
            sb.Append(@"\pard\f0\fs" + fs + sls + @"\cf1 ");
            sb.Append(RtfText(label));
            sb.Append(@"{\cf2\ul ").Append(RtfText(url)).Append(@"}\ul0\cf0\par ");
        }

        /// <summary>日志框里那张品牌名片（白字、可复制、链接可点、右侧两张二维码）。</summary>
        string BuildAdRtf()
        {
            StringBuilder sb = new StringBuilder();
            int fs = 16, fsT = 18, fsB = 22, sl = 215;
            string sls = @"\sl-" + sl + @"\slmult0";
            sb.Append(@"{\rtf1\ansi\ansicpg936\deff0");
            sb.Append(@"{\fonttbl{\f0\fnil\fcharset134 Microsoft YaHei UI;}}");
            // 1=白（正文） 2=亮蓝（链接） 3=浅青（末行） 4=灰
            sb.Append(@"{\colortbl;\red240\green248\blue248;\red90\green180\blue255;\red150\green220\blue220;\red170\green200\blue200;}");
            sb.Append(@"\viewkind4\uc1\pard\f0\fs" + fsT + " ");
            sb.Append(@"\b\fs" + fsB + @"\cf1 大圣Ai学习基地\b0\fs" + fsT + @"\cf3  · 大圣Ai自习室\cf0\par ");
            AddAdLinkLine(sb, "大圣Ai-BLOG：", "https://dashengai.pages.dev/", fs, sls);
            AddAdLinkLine(sb, "油管频道：", "https://youtu.be/p0uEXwDDAeI", fs, sls);
            AddAdLinkLine(sb, "UP主B站：", "https://space.bilibili.com/2083795366", fs, sls);
            AddAdLinkLine(sb, "电报Telegram：", "https://t.me/xiaozcomfyui", fs, sls);
            AddAdLinkLine(sb, "X推特：", "https://x.com/dashengai_comfy", fs, sls);
            sb.Append(@"\pard\f0\fs" + fs + sls + @"\cf1 公众号：大时代Ai　QQ学习群：1051067251\cf0\par ");
            AddAdLinkLine(sb, "更多工作流：", "https://docs.qq.com/doc/p/425ff71f35534e92d83b857d6a2b576f147a3215", fs, sls);
            sb.Append(@"\pard\f0\fs" + fs + sls + @"\cf3 商务微信：qrock168　（右侧扫码：QQ群 / ComfyUI 招生）\cf0\par }");
            return sb.ToString();
        }

        void ShowAdCard()
        {
            showingAd = true;
            try
            {
                txtLog.Rtf = BuildAdRtf();
                txtLog.Select(0, 0);
                txtLog.ScrollToCaret();
                if (picQr1 != null) picQr1.Visible = picQr1.Image != null;
                if (picQr2 != null) picQr2.Visible = picQr2.Image != null;
            }
            catch
            {
                try { txtLog.Text = "大圣Ai自习室　https://dashengai.pages.dev/"; } catch { }
            }
        }

        void ShowRunLog()
        {
            showingAd = false;
            try
            {
                if (picQr1 != null) picQr1.Visible = false;
                if (picQr2 != null) picQr2.Visible = false;
                txtLog.Clear();
                txtLog.Font = logFont;
                txtLog.Text = runLogBuf.ToString();
                txtLog.Select(Math.Max(0, txtLog.TextLength - 1), 0);
                txtLog.ScrollToCaret();
            }
            catch { }
        }

        /// <summary>开始生成：隐藏名片，日志占满整个框。</summary>
        void BeginRunLog()
        {
            showingAd = false;
            runLogBuf.Length = 0;
            try
            {
                if (picQr1 != null) picQr1.Visible = false;
                if (picQr2 != null) picQr2.Visible = false;
                txtLog.Clear();
                txtLog.Font = logFont;
            }
            catch { }
        }

        public void Log(string s)
        {
            try
            {
                if (InvokeRequired) { BeginInvoke((Action)delegate { Log(s); }); return; }
                string line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + s + Environment.NewLine;
                runLogBuf.Append(line);
                if (runLogBuf.Length > 40000) runLogBuf.Remove(0, runLogBuf.Length - 30000);
                if (showingAd) return;   // 空闲时日志框是品牌名片，不往里写
                txtLog.AppendText(line);
                txtLog.SelectionStart = txtLog.TextLength;
                txtLog.ScrollToCaret();
            }
            catch { }
        }

        // ---------------- 底部 ----------------

        void BuildFooter()
        {
            Panel f = new Panel();
            f.SetBounds(0, 844, ClientSize.Width, 70);
            f.BackColor = Color.FromArgb(235, 240, 240);
            f.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(f);

            btnStart = new Button();
            btnStart.Text = "开始生成";
            btnStart.SetBounds(12, 10, 120, 34);
            btnStart.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
            btnStart.BackColor = Color.FromArgb(22, 130, 110);
            btnStart.ForeColor = Color.White;
            btnStart.Click += delegate { StartJob(); };
            f.Controls.Add(btnStart);

            btnCancel = new Button();
            btnCancel.Text = "取消";
            btnCancel.SetBounds(140, 10, 80, 34);
            btnCancel.Enabled = false;
            btnCancel.Click += delegate
            {
                if (worker == null || !worker.IsAlive) { Log("当前没有任务"); return; }
                cancelRequested = true;
                Log("已中断：正在关闭 tela serve（当前请求会被打断）");
                try { serve.Stop(); } catch { }
            };
            f.Controls.Add(btnCancel);

            Button btnEnv = new Button();
            btnEnv.Text = "环境检测";
            btnEnv.SetBounds(228, 10, 92, 34);
            btnEnv.Click += delegate { OpenEnvForm(); };
            f.Controls.Add(btnEnv);

            Button btnDl = new Button();
            btnDl.Text = "下载…";
            btnDl.SetBounds(326, 10, 76, 34);
            btnDl.Click += delegate
            {
                using (ModelDownloadForm dlg = new ModelDownloadForm()) dlg.ShowDialog(this);
                RefreshResources();
            };
            f.Controls.Add(btnDl);

            btnFree = new Button();
            btnFree.Text = "释放显存";
            btnFree.SetBounds(410, 10, 90, 34);
            btnFree.Click += delegate
            {
                if (serve.Free()) Log("已请求 tela 释放显存");
                else Log("释放失败：tela serve 没在运行");
            };
            f.Controls.Add(btnFree);

            bar = new ProgressBar();
            bar.SetBounds(510, 16, 140, 22);
            bar.Style = ProgressBarStyle.Marquee;
            bar.MarqueeAnimationSpeed = 0;
            f.Controls.Add(bar);

            lblTimer = new Label();
            lblTimer.SetBounds(660, 16, 100, 22);
            lblTimer.Text = "00:00";
            f.Controls.Add(lblTimer);

            lblStatus = new Label();
            lblStatus.SetBounds(12, 48, 700, 20);
            lblStatus.ForeColor = Color.FromArgb(60, 80, 80);
            lblStatus.Text = "就绪";
            f.Controls.Add(lblStatus);

            lblMem = new Label();
            lblMem.SetBounds(760, 48, 250, 20);
            lblMem.ForeColor = Color.FromArgb(60, 80, 80);
            lblMem.Text = "内存 —";
            f.Controls.Add(lblMem);

            AddStretch(f, StretchMode.W);
            AddStretch(bar, StretchMode.W);
            AddStretch(lblTimer, StretchMode.MoveX);
            AddStretch(lblStatus, StretchMode.W);
            AddStretch(lblMem, StretchMode.MoveX);
        }

        void UpdateTimer()
        {
            long avail = Core.AvailPhysMB();
            long total = Core.TotalPhysMB();
            long gf, gt;
            Core.GpuMemory(out gf, out gt);
            string mem = "内存 " + (avail < 0 ? "—" : (avail / 1024) + "/" + (total / 1024) + " GB");
            if (gt > 0) mem += " · 显存 " + (gf / 1024) + "/" + (gt / 1024) + " GB";
            lblMem.Text = mem;

            if (worker != null && worker.IsAlive)
                lblTimer.Text = ((DateTime.Now - runStart).ToString(@"mm\:ss"));
        }

        // ---------------- 资源刷新 ----------------

        void RefreshResources()
        {
            if (cboCkpt == null) return;
            string md = txtModels.Text.Trim();
            string dm = Path.Combine(md, "diffusion_models");
            cboCkpt.Items.Clear();
            try
            {
                if (Directory.Exists(dm))
                    foreach (string f in Directory.GetFiles(dm, "*.safetensors"))
                        cboCkpt.Items.Add(Path.GetFileName(f));
            }
            catch { }
            int pick = 0;
            for (int i = 0; i < cboCkpt.Items.Count; i++)
                if (cboCkpt.Items[i].ToString().IndexOf("ref2va", StringComparison.OrdinalIgnoreCase) >= 0) { pick = i; break; }
            if (cboCkpt.Items.Count > 0) cboCkpt.SelectedIndex = pick;
            else { cboCkpt.Items.Add("（没找到 checkpoint）"); cboCkpt.SelectedIndex = 0; }

            string ld = Path.Combine(md, "loras");
            cboLora.Items.Clear();
            cboLora.Items.Add("（不挂 LoRA）");
            try
            {
                if (Directory.Exists(ld))
                    foreach (string f in Directory.GetFiles(ld, "*.safetensors"))
                        cboLora.Items.Add(Path.GetFileName(f));
            }
            catch { }
            cboLora.SelectedIndex = 0;
            RefreshLoraHint();
        }

        void SyncMode()
        {
            if (lblSec == null) return;
            // AI 生图没有时长概念，把「时长(秒)」那组藏起来
            bool video = tabs.SelectedIndex != 2;
            lblSec.Visible = video;
            numSec.Visible = video;
            lblFps.Visible = video;
        }

        // ---------------- 生成 ----------------

        /// <summary>给 --auto-run 用：直接设程序路径。</summary>
        public void SetTelaPath(string p) { txtTela.Text = p; }

        /// <summary>给 --auto-run 用：直接设模型目录。</summary>
        public void SetModelsPath(string p) { txtModels.Text = p; RefreshResources(); }

        /// <summary>--auto-run：填好参数直接开跑，不点界面。</summary>
        void StartAutoRun()
        {
            try
            {
                if (AutoMode == "fl2va") tabs.SelectedIndex = 1;
                else if (AutoMode == "image") tabs.SelectedIndex = 2;
                else tabs.SelectedIndex = 0;

                if (AutoMode == "fl2va")
                {
                    if (AutoPrompt.Length > 0) txtPromptFL.Text = AutoPrompt;
                    if (AutoFirst.Length > 0) txtFirst.Text = AutoFirst;
                    if (AutoLast.Length > 0) txtLast.Text = AutoLast;
                }
                else if (AutoMode == "image")
                {
                    if (AutoPrompt.Length > 0) txtPromptImg.Text = AutoPrompt;
                    // 给了参考图就走图像编辑
                    if (AutoRefs != null && AutoRefs.Length > 0)
                    {
                        rbImgEdit.Checked = true;
                        foreach (string r in AutoRefs) if (r.Length > 0) lstImgRefs.Items.Add(r);
                        SyncImgMode();
                    }
                }
                else
                {
                    if (AutoPrompt.Length > 0) txtPromptRef.Text = AutoPrompt;
                    if (AutoRefs != null) foreach (string r in AutoRefs) if (r.Length > 0) lstRefs.Items.Add(r);
                    if (AutoRefVideos != null) foreach (string rv in AutoRefVideos) if (rv.Length > 0) lstRefVideos.Items.Add(rv);
                    if (AutoRefAudios != null) foreach (string ra in AutoRefAudios) if (ra.Length > 0) lstRefAudios.Items.Add(ra);
                }

                if (AutoW > 0) numW.Value = AutoW;
                if (AutoH > 0) numH.Value = AutoH;
                if (AutoSecMilli > 0) numSec.Value = AutoSecMilli / 1000m;
                if (AutoSteps > 0) numSteps.Value = AutoSteps;
                if (AutoSampler == "euler") cboSampler.SelectedIndex = 1;
                else if (AutoSampler == "piflow") cboSampler.SelectedIndex = 2;
                else if (AutoSampler == "lcm") cboSampler.SelectedIndex = 0;
                if (AutoCfg > 0) numCfg.Value = (decimal)AutoCfg;
                if (AutoCrf > 0) numCrf.Value = AutoCrf;
                if (AutoLora.Length > 0)
                {
                    for (int i = 0; i < cboLora.Items.Count; i++)
                        if (cboLora.Items[i].ToString().IndexOf(AutoLora, StringComparison.OrdinalIgnoreCase) >= 0)
                        { cboLora.SelectedIndex = i; break; }
                }
                RefreshFps();
                Log("无人值守模式：开始执行");
                StartJob();
            }
            catch (Exception ex)
            {
                Log("自动执行失败：" + ex.Message);
            }
        }

        string CurrentCheckpointForMode()
        {
            string mode = tabs.SelectedIndex == 0 ? "ref2va" : (tabs.SelectedIndex == 1 ? "fl2va" : (tabs.SelectedIndex == 2 ? "image" : "viggle"));
            if (cboCkpt.SelectedItem == null) return "";
            string sel = cboCkpt.SelectedItem.ToString();
            if (sel.IndexOf("ref2va", StringComparison.OrdinalIgnoreCase) >= 0 && mode == "ref2va") return sel;
            if (sel.IndexOf("fl2va", StringComparison.OrdinalIgnoreCase) >= 0 && mode == "fl2va") return sel;
            if (sel.IndexOf("image", StringComparison.OrdinalIgnoreCase) >= 0 && mode == "image") return sel;
            if (mode == "viggle")
            {
                string want = rbVigEdit.Checked ? "viggle_remake_edit" : "viggle_remake_swap";
                foreach (object o in cboCkpt.Items)
                {
                    string s = o.ToString();
                    if (s.IndexOf("viggle", StringComparison.OrdinalIgnoreCase) >= 0 && s.IndexOf(rbVigEdit.Checked ? "edit" : "swap", StringComparison.OrdinalIgnoreCase) >= 0) return s;
                }
                return sel;
            }
            // 没匹配就从列表里按模式找
            foreach (object o in cboCkpt.Items)
            {
                string s = o.ToString();
                if (mode == "ref2va" && s.IndexOf("ref2va", StringComparison.OrdinalIgnoreCase) >= 0) return s;
                if (mode == "fl2va" && s.IndexOf("fl2va", StringComparison.OrdinalIgnoreCase) >= 0) return s;
                if (mode == "image" && s.IndexOf("image", StringComparison.OrdinalIgnoreCase) >= 0) return s;
            }
            return sel;
        }

        /// <summary>
        /// 按参考图宽高比算目标尺寸：保持 baseW×baseH 的总像素量，比例跟图走，宽高对齐 32。
        /// </summary>
        bool ApplyAspect(string imagePath, int baseW, int baseH, out int w, out int h)
        {
            w = baseW; h = baseH;
            try
            {
                using (Image img = Image.FromFile(imagePath))
                {
                    double ar = (double)img.Width / img.Height;
                    int area = baseW * baseH;
                    int nw = (int)Math.Round(Math.Sqrt(area * ar));
                    int nh = (int)Math.Round(area / (double)nw);
                    w = Snap32(nw);
                    h = Snap32(nh);
                    if (w < 64) w = 64;
                    if (h < 64) h = 64;
                }
                return true;
            }
            catch { return false; }
        }

        static int Snap32(int v)
        {
            int r = (int)Math.Round(v / 32.0) * 32;
            return r < 32 ? 32 : r;
        }

        void StartJob()
        {
            if (worker != null && worker.IsAlive) { Log("已有任务在跑"); return; }
            string exe = txtTela.Text.Trim();
            if (!File.Exists(exe)) { Log("找不到 tela.exe，请先选程序"); MessageBox.Show(this, "找不到 tela.exe", "提示"); return; }
            string md = txtModels.Text.Trim();
            if (!Directory.Exists(Path.Combine(md, "diffusion_models"))) { Log("模型目录不对：缺 diffusion_models"); return; }

            // 环境预检：缺关键项先说清楚，别让它跑到一半崩掉（可以坚持跑）
            if (!EnvPreflight(md)) return;

            RenderJob job = BuildJob();
            if (job == null) return;

            cancelRequested = false;
            runStart = DateTime.Now;
            BeginRunLog();
            btnStart.Enabled = false;
            btnCancel.Enabled = true;
            bar.Style = ProgressBarStyle.Marquee;
            bar.Value = 0;
            bar.MarqueeAnimationSpeed = 30;
            lblStatus.Text = "准备中…";

            string ckpt = CurrentCheckpointForMode();
            worker = new Thread(delegate () { RunWorker(exe, md, ckpt, job); });
            worker.IsBackground = true;
            worker.Start();
        }

        /// <summary>生成前的环境预检。返回 false = 先别跑。</summary>
        bool EnvPreflight(string modelsDir)
        {
            bool imageMode = tabs.SelectedIndex == 2;
            if (imageMode && !HasImageVae(modelsDir))
                Log("提示：没找到 2D 图片 VAE（vae\\minimax_h3_image_vae_fp16.safetensors）。" +
                    "AI 生图会掉回 3D 视频 VAE，很可能报 400；用「环境检测」→「一键安装缺失项」补。");

            if (envReport == null || !envReport.HasFatal) return true;

            StringBuilder sb = new StringBuilder();
            int n = 0;
            foreach (EnvItem it in envReport.Items)
            {
                if (it.State != EnvState.Fail) continue;
                sb.AppendLine("· " + it.Name + "：" + it.Detail);
                n++;
            }

            // 无人值守（--auto-run）不能弹窗，否则脚本就卡死了：只写日志
            if (AutoRun)
            {
                Log("环境检测有 " + n + " 项缺失，继续跑（无人值守模式不弹窗）：" + Environment.NewLine + sb.ToString());
                return true;
            }

            string msg = "环境检测有 " + n + " 项缺失，很可能跑不出结果：\r\n\r\n" + sb.ToString()
                + "\r\n现在去「环境检测」里装？\r\n（选「否」= 不管它照样试跑）";
            DialogResult dr = MessageBox.Show(this, msg, "环境不完整",
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
            if (dr == DialogResult.Yes) { OpenEnvForm(); return false; }
            if (dr == DialogResult.Cancel) { Log("已取消：环境缺项没处理"); return false; }
            Log("环境缺项没处理，按你的选择照样试跑");
            return true;
        }

        /// <summary>models\vae 里有没有 2D 图片 VAE（静帧必需）。</summary>
        static bool HasImageVae(string modelsDir)
        {
            try
            {
                string vd = Path.Combine(modelsDir, "vae");
                if (!Directory.Exists(vd)) return false;
                foreach (string f in Directory.GetFiles(vd, "*.safetensors"))
                    if (Path.GetFileName(f).IndexOf("image_vae", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            catch { }
            return false;
        }

        RenderJob BuildJob()
        {
            RenderJob j = new RenderJob();
            j.Mode = tabs.SelectedIndex == 0 ? "ref2va" : (tabs.SelectedIndex == 1 ? "fl2va" : (tabs.SelectedIndex == 2 ? "image" : "viggle"));
            j.Prompt = (j.Mode == "ref2va" ? txtPromptRef.Text : (j.Mode == "fl2va" ? txtPromptFL.Text : (j.Mode == "image" ? txtPromptImg.Text : txtPromptVig.Text))).Trim();
            if (j.Prompt.Length == 0) { MessageBox.Show(this, "请先填提示词", "提示"); return null; }
            if (j.Mode == "ref2va")
            {
                foreach (object o in lstRefs.Items) j.Refs.Add(o.ToString());
                foreach (object o in lstRefVideos.Items) j.RefVideos.Add(o.ToString());
                foreach (object o in lstRefAudios.Items) j.RefAudios.Add(o.ToString());
                if (j.Refs.Count + j.RefVideos.Count + j.RefAudios.Count == 0)
                { MessageBox.Show(this, "Ref2VA 至少要给一张参考图、一段参考视频或一段参考音频", "提示"); return null; }
            }
            else if (j.Mode == "fl2va")
            {
                j.FirstFrame = txtFirst.Text.Trim();
                if (j.FirstFrame.Length == 0) { MessageBox.Show(this, "首帧必填（只放首帧也可以）", "提示"); return null; }
                if (!File.Exists(j.FirstFrame)) { MessageBox.Show(this, "首帧文件不存在", "提示"); return null; }
                j.LastFrame = txtLast.Text.Trim();
                if (j.LastFrame.Length > 0 && !File.Exists(j.LastFrame)) { MessageBox.Show(this, "尾帧文件不存在", "提示"); return null; }
            }
            else if (j.Mode == "image")
            {
                // AI 生图：图像编辑时带参考图，文生图就空着
                bool edit = rbImgEdit != null && rbImgEdit.Checked;
                if (edit)
                {
                    foreach (object o in lstImgRefs.Items) j.Refs.Add(o.ToString());
                    if (j.Refs.Count == 0)
                    { MessageBox.Show(this, "图像编辑至少要给一张参考图", "提示"); return null; }
                }
            }
            else if (j.Mode == "viggle")
            {
                j.VigSrc = txtVigSrc.Text.Trim();
                if (j.VigSrc.Length == 0 || !File.Exists(j.VigSrc))
                { MessageBox.Show(this, "Viggle 要选一个源视频", "提示"); return null; }
                j.VigEdit = rbVigEdit.Checked;
                j.VigPins = txtVigPins.Text.Trim();
                foreach (object o in lstVigRefs.Items) j.VigRefs.Add(o.ToString());
            }
            j.Width = (int)numW.Value;
            j.Height = (int)numH.Value;

            // 按首图比例：保持总像素量，宽高各对齐 32
            if (j.Mode == "ref2va" && chkAspectRef.Checked && j.Refs.Count > 0)
            {
                int w, h;
                if (ApplyAspect(j.Refs[0], j.Width, j.Height, out w, out h))
                { j.Width = w; j.Height = h; numW.Value = w; numH.Value = h; }
            }
            else if (j.Mode == "fl2va" && chkAspectFL.Checked && j.FirstFrame.Length > 0)
            {
                int w, h;
                if (ApplyAspect(j.FirstFrame, j.Width, j.Height, out w, out h))
                { j.Width = w; j.Height = h; numW.Value = w; numH.Value = h; }
            }
            j.Frames = j.Mode == "image" ? 1 : Core.SnapFrames((int)Math.Round((double)numSec.Value * 24));
            j.Steps = (int)numSteps.Value;
            j.Sampler = SamplerName();
            j.Cfg = (double)numCfg.Value;
            j.Crf = (int)numCrf.Value;
            j.Seed = (int)numSeed.Value;
            j.VramBudget = numVram.Value > 0 ? ((int)numVram.Value).ToString() + "mb" : "auto";
            j.RefCache = cboRefCache.SelectedIndex <= 0 ? ""
                : (cboRefCache.SelectedIndex == 1 ? "auto" : (cboRefCache.SelectedIndex == 2 ? "dna" : "dna:0,3"));
            j.KeyUntil = j.Mode == "viggle" && numKeyUntil != null ? (double)numKeyUntil.Value : -1;
            j.OutputPath = AutoOut.Length > 0
                ? Core.UniquePath(AutoOut)
                : Core.UniquePath(Core.MakeDefaultOutput(j.Mode, j.Mode == "image" ? ".png" : ".mp4"));
            if (cboLora.SelectedIndex > 0) j.Lora = cboLora.SelectedItem.ToString();
            return j;
        }

        void RunWorker(string exe, string modelsDir, string checkpoint, RenderJob job)
        {
            List<string> tempRefs = new List<string>();
            try
            {
                string lora = job.Lora.Length > 0 ? job.Lora + ":1.0:branch" : "";
                // 模型或 LoRA 变了要重启 serve
                if (!serve.IsRunning || serve.CurrentCheckpoint != checkpoint || serve.CurrentLora != lora)
                {
                    SetStatus("启动 tela serve（首次要加载 11 GB 权重，约 6~10 秒）…");
                    serve.Start(exe, modelsDir, checkpoint, lora, AppInfo.DefaultPort, Log);
                    if (!serve.WaitReady(120, Log)) { Finish(false, "tela serve 没起来，看日志"); return; }
                }
                else
                {
                    SetStatus("复用已就绪的 tela serve（KV 缓存生效）…");
                }

                // 参考图转 ASCII（转存出来的副本任务结束会删掉，原图不动）
                List<string> refs = new List<string>();
                List<string> allRefs = new List<string>();
                allRefs.AddRange(job.Refs);
                allRefs.AddRange(job.RefVideos);
                allRefs.AddRange(job.RefAudios);
                if (job.Mode == "viggle")
                {
                    allRefs.Clear();
                    if (job.VigSrc.Length > 0) allRefs.Add(job.VigSrc);
                    allRefs.AddRange(job.VigRefs);
                }
                foreach (string refPath in allRefs)
                {
                    string note;
                    string safe = Core.SafePath(refPath, out note);
                    if (note.Length > 0) Log(note);
                    if (safe != refPath) tempRefs.Add(safe);
                    refs.Add(safe);
                }
                string first = job.FirstFrame, last = job.LastFrame;
                if (first.Length > 0) { string n1; string s1 = Core.SafePath(first, out n1); if (n1.Length > 0) Log(n1); if (s1 != first) tempRefs.Add(s1); first = s1; }
                if (last.Length > 0) { string n2; string s2 = Core.SafePath(last, out n2); if (n2.Length > 0) Log(n2); if (s2 != last) tempRefs.Add(s2); last = s2; }

                Dictionary<string, object> body = new Dictionary<string, object>();
                body["prompt"] = job.Prompt;
                body["size"] = job.Width + "x" + job.Height;
                if (job.Mode == "viggle")
                {
                    body["refs"] = refs.ToArray();
                    if (job.VigPins.Length > 0) body["pins"] = job.VigPins;
                    if (job.KeyUntil >= 0) body["keyframe_until"] = job.KeyUntil;
                    body["remake"] = true;
                    body["frames"] = job.Frames;
                    body["steps"] = job.Steps;
                }
                else if (job.Mode == "image")
                {
                    if (refs.Count > 0) body["refs"] = refs.ToArray();
                    body["frames"] = 1;
                }
                else
                {
                    if (job.Mode == "ref2va") body["refs"] = refs.ToArray();
                    if (job.Mode == "fl2va") { body["first_frame"] = first; if (last.Length > 0) body["last_frame"] = last; }
                    body["frames"] = job.Frames;
                    body["steps"] = job.Steps;
                }
                body["sampler"] = job.Sampler;
                body["cfg"] = job.Cfg;
                body["crf"] = job.Crf;
                // 显存预算：以前这个框填了没发出去，现在真发（auto 就不发，让 tela 自己算）
                if (!string.IsNullOrEmpty(job.VramBudget) && job.VramBudget != "auto") body["vram_budget"] = job.VramBudget;
                if (job.RefCache.Length > 0) body["ref_cache"] = job.RefCache;
                if (chkWide.Checked && job.Mode != "image")
                {
                    body["window_frames"] = (int)numWinFrames.Value;
                    body["window_overlap"] = (int)numWinOverlap.Value;
                    body["window_blend"] = cboWinBlend.SelectedItem == null ? "auto" : cboWinBlend.SelectedItem.ToString();
                }
                if (job.Seed >= 0) body["seed"] = job.Seed;

                string json = Core.ToJson(body);
                if (cancelRequested) { Finish(false, "已取消（未提交）"); return; }
                if (job.Mode != "image")
                {
                    int wantFrames = (int)Math.Round((double)numSec.Value * 24);
                    if (wantFrames != job.Frames)
                        Log("时长 " + ((double)numSec.Value).ToString("0.00") + " 秒 → 对齐成 " + job.Frames
                            + " 帧（" + Core.FramesToSeconds(job.Frames).ToString("0.00") + " 秒，tela 只认 17k+5 帧）");
                }
                Log("请求：" + json.Length + " 字节　" + (serve.SupportsV1 ? "走 /v1 接口" : "走旧接口 /render"));

                string outPath = job.OutputPath;
                Dictionary<string, object> stats = ExecJob(job, json, outPath);

                long encode = Core.GetLong(stats, "encode_ms"), dit = Core.GetLong(stats, "dit_ms");
                long decode = Core.GetLong(stats, "decode_ms"), wall = Core.GetLong(stats, "wall_ms");
                bool cacheHit = stats != null && stats.ContainsKey("cache_hit") && stats["cache_hit"] is bool && (bool)stats["cache_hit"];

                Log(string.Format("完成：总 {0:0.0}s（编码 {1:0.0}s · DiT {2:0.0}s · 解码 {3:0.0}s）{4}",
                    wall / 1000.0, encode / 1000.0, dit / 1000.0, decode / 1000.0, cacheHit ? "（缓存命中）" : ""));
                Log("成片：" + outPath);
                if (File.Exists(outPath))
                {
                    try { Process.Start("explorer.exe", "/select,\"" + outPath + "\""); } catch { }
                }
                Finish(true, "完成 → " + outPath);
            }
            catch (OperationCanceledException)
            {
                Finish(false, "已取消（tela 当前任务被中断）");
            }
            catch (Exception ex)
            {
                string tail = serve.TailLog(12);
                if (tail.Length > 0) Log("—— tela 日志尾部 ——" + Environment.NewLine + tail);
                Finish(false, "失败：" + ex.Message);
            }
            finally
            {
                foreach (string t in tempRefs)
                {
                    try { if (File.Exists(t)) File.Delete(t); } catch { }
                }
            }
        }

        // ---------------- 提交任务：新接口 /v1，老内核退回 /render ----------------

        /// <summary>按内核版本选接口；/v1 撞 404 自动降级（用户装了老 tela 也不会炸）。</summary>
        Dictionary<string, object> ExecJob(RenderJob job, string json, string outPath)
        {
            if (serve.SupportsV1)
            {
                try
                {
                    return ExecV1(job, json, outPath);
                }
                catch (Exception ex)
                {
                    if (ex.Message.IndexOf("404", StringComparison.Ordinal) < 0) throw;
                    serve.DisableV1();
                    Log("tela 没有 /v1 接口（版本 " + (serve.Version.Length == 0 ? "未知" : serve.Version) + "），退回旧接口 /render");
                }
            }
            return ExecLegacy(job, json);
        }

        /// <summary>旧接口：同步等结果，tela 自己写文件。</summary>
        Dictionary<string, object> ExecLegacy(RenderJob job, string json)
        {
            SetStatus("已提交，等待 tela 返回（" + (job.Mode == "image" ? "静帧" : job.Frames + " 帧 / " + job.Steps + " 步") + "）…");
            Dictionary<string, object> body = Core.ParseJson(json);
            body["out"] = job.OutputPath;
            string resp = Core.HttpPostJson("http://127.0.0.1:" + serve.Port + "/render", Core.ToJson(body));
            Dictionary<string, object> r = Core.ParseJson(resp);
            if (r == null) throw new Exception("tela 返回无法解析：" + Cut(resp, 200));
            return r;
        }

        /// <summary>新接口：静帧走 images，视频走异步 /v1/videos（有真进度）。</summary>
        Dictionary<string, object> ExecV1(RenderJob job, string json, string outPath)
        {
            string baseUrl = "http://127.0.0.1:" + serve.Port;
            if (job.Mode == "image") return ExecV1Image(job, json, outPath, baseUrl);

            Dictionary<string, object> body = Core.ParseJson(json);
            body.Remove("out");
            string resp = Core.HttpPostJson(baseUrl + "/v1/videos", Core.ToJson(body), 120);
            Dictionary<string, object> started = Core.ParseJson(resp);
            if (started == null) throw new Exception("tela 返回无法解析：" + Cut(resp, 200));
            string id = Core.GetStr(started, "id");
            if (id.Length == 0) throw new Exception("tela 没给任务 id：" + Cut(resp, 200));
            Log("已排队：" + id + "（" + job.Frames + " 帧 / " + job.Steps + " 步）");
            SetStatus("生成中…（tela 正在跑，进度会实时更新）");

            DateTime t0 = DateTime.Now;
            int lastPct = -1;
            int lastLoggedPct = -1;
            Dictionary<string, object> st = null;
            while (true)
            {
                if (cancelRequested)
                {
                    try { Core.HttpDelete(baseUrl + "/v1/videos/" + id, 10); } catch { }
                    try { serve.Stop(); } catch { }   // tela 不能中途取消，只能把 serve 关掉
                    throw new OperationCanceledException();
                }
                Thread.Sleep(600);
                try { st = Core.ParseJson(Core.HttpGet(baseUrl + "/v1/videos/" + id, 20)); }
                catch { continue; }
                if (st == null) continue;

                string status = Core.GetStr(st, "status");
                int pct = (int)Core.GetLong(st, "progress");
                string err = Core.GetStr(st, "error");
                if (pct != lastPct)
                {
                    lastPct = pct;
                    SetBar(pct);
                    // 日志只记每 20% 一次，别把框刷满；状态栏每次都更新
                    if (lastLoggedPct < 0 || pct - lastLoggedPct >= 20 || pct >= 100)
                    {
                        Log("生成中 " + pct + "%");
                        lastLoggedPct = pct;
                    }
                }
                SetStatusQuiet("生成中 " + pct + "%　已用 " + ((int)(DateTime.Now - t0).TotalSeconds) + " 秒");
                if (status == "completed") break;
                if (status == "failed" || err.Length > 0)
                    throw new Exception("tela 失败：" + (err.Length > 0 ? err : status));
                if ((DateTime.Now - t0).TotalSeconds > 1800) throw new Exception("30 分钟还没跑完，已放弃等待");
            }
            SetBar(100);

            byte[] data = Core.HttpGetBytes(baseUrl + "/v1/videos/" + id + "/content", 300);
            if (data == null || data.Length < 1024)
                throw new Exception("拿到的视频文件不对（" + (data == null ? 0 : data.Length) + " 字节）");
            string dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(outPath, data);
            try { Core.HttpDelete(baseUrl + "/v1/videos/" + id, 15); } catch { }
            Log("已下载成片 " + (data.Length / 1024) + " KB");

            Dictionary<string, object> tela = Core.Sub(st, "tela");
            return tela != null ? tela : new Dictionary<string, object>();
        }

        /// <summary>静帧：文生图 / 图像编辑，拿 b64 自己写 PNG。</summary>
        Dictionary<string, object> ExecV1Image(RenderJob job, string json, string outPath, string baseUrl)
        {
            bool edit = job.Refs.Count > 0;
            Dictionary<string, object> body = Core.ParseJson(json);
            body.Remove("out");
            body.Remove("crf");                     // png 用不上
            body["response_format"] = "b64_json";
            body["output_format"] = "png";
            if (!edit) body.Remove("refs");

            SetStatus("已提交（" + (edit ? "图像编辑" : "文生图") + "），等 tela 出图…");
            string resp = Core.HttpPostJson(baseUrl + (edit ? "/v1/images/edits" : "/v1/images/generations"),
                Core.ToJson(body), 1800);
            Dictionary<string, object> r = Core.ParseJson(resp);
            if (r == null) throw new Exception("tela 返回无法解析：" + Cut(resp, 200));

            string b64 = Core.FirstB64(r);
            if (b64.Length == 0) throw new Exception("tela 没返回图片（b64_json 为空）：" + Cut(resp, 200));
            byte[] png = Convert.FromBase64String(b64);
            string dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(outPath, png);
            Log("已保存 PNG " + (png.Length / 1024) + " KB");

            Dictionary<string, object> tela = Core.Sub(r, "tela");
            return tela != null ? tela : new Dictionary<string, object>();
        }

        static string Cut(string s, int n)
        {
            if (s == null) return "";
            return s.Length <= n ? s : s.Substring(0, n) + "…";
        }

        void SetBar(int pct)
        {
            try
            {
                if (InvokeRequired) { BeginInvoke((Action)delegate { SetBar(pct); }); return; }
                if (pct < 0) pct = 0;
                if (pct > 100) pct = 100;
                if (bar.Style != ProgressBarStyle.Continuous)
                {
                    bar.MarqueeAnimationSpeed = 0;
                    bar.Style = ProgressBarStyle.Continuous;
                }
                bar.Value = pct;
            }
            catch { }
        }

        void Finish(bool ok, string msg)
        {
            try
            {
                if (InvokeRequired) { BeginInvoke((Action)delegate { Finish(ok, msg); }); return; }
                btnStart.Enabled = true;
                btnCancel.Enabled = false;
                bar.MarqueeAnimationSpeed = 0;
                lblStatus.Text = msg;
                lblStatus.ForeColor = ok ? Color.FromArgb(20, 110, 60) : Color.FromArgb(180, 40, 40);
                Log(msg);
                // 留档：失败时把整段日志写下来，方便用户直接发给我（界面上滚没了也能查）
                try
                {
                    File.WriteAllText(Path.Combine(AppInfo.DataDir, ok ? "last-run.log" : "last-error.log"),
                        "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + msg + Environment.NewLine
                        + new string('-', 40) + Environment.NewLine + runLogBuf.ToString(),
                        new UTF8Encoding(false));
                }
                catch { }
                if (ok && !AutoRun) ShowAdCard();   // 成功跑完恢复名片；失败保留诊断日志
                if (AutoRun)
                {
                    System.Windows.Forms.Timer q = new System.Windows.Forms.Timer();
                    q.Interval = 1200;
                    q.Tick += delegate
                    {
                        q.Stop();
                        try { serve.Stop(); } catch { }
                        Close();
                    };
                    q.Start();
                }
            }
            catch { }
        }

        void SetStatus(string s)
        {
            try
            {
                if (InvokeRequired) { BeginInvoke((Action)delegate { SetStatus(s); }); return; }
                lblStatus.Text = s;
                Log(s);
            }
            catch { }
        }

        /// <summary>只更新状态栏、不写日志（进度这种高频刷新用它）。</summary>
        void SetStatusQuiet(string s)
        {
            try
            {
                if (InvokeRequired) { BeginInvoke((Action)delegate { SetStatusQuiet(s); }); return; }
                lblStatus.Text = s;
            }
            catch { }
        }

        // ---------------- 拉伸 ----------------

        enum StretchMode { W, MoveX }

        class StretchInfo { public Control c; public int w, x; public StretchMode m; }
        readonly List<StretchInfo> stretches = new List<StretchInfo>();

        void AddStretch(Control c, StretchMode m)
        {
            stretches.Add(new StretchInfo { c = c, w = c.Width, x = c.Left, m = m });
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            int dw = ClientSize.Width - 1020;
            foreach (StretchInfo s in stretches)
            {
                try
                {
                    if (s.m == StretchMode.W) s.c.Width = s.w + dw;
                    else s.c.Left = s.x + dw;
                }
                catch { }
            }
        }
    }
}
