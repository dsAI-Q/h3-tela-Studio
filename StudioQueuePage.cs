// StudioQueuePage.cs - 任务队列（批量种子）+ 输出画廊
// 逻辑层分别在 OutputGallery.cs（扫描/缩略图/元数据/回收站）和 PresetStore.cs（读成片参数），这里只做界面。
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
    /// <summary>
    /// 深色 ListView：系统的 ListView 在 Details 视图下表头和底色都是白的，
    /// 直接放在深色界面里就是一块白板，所以这里自绘表头和单元格。
    /// </summary>
    public class DarkListView : ListView
    {
        public DarkListView()
        {
            OwnerDraw = true;
            DoubleBuffered = true;
            BorderStyle = BorderStyle.None;
            BackColor = Theme.Field;
            ForeColor = Theme.Ink;
            GridLines = false;
        }

        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            using (SolidBrush b = new SolidBrush(Theme.PanelBg)) e.Graphics.FillRectangle(b, e.Bounds);
            using (Pen p = new Pen(Theme.Line))
                e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            TextRenderer.DrawText(e.Graphics, e.Header.Text, Font,
                new Rectangle(e.Bounds.X + 4, e.Bounds.Y, e.Bounds.Width - 8, e.Bounds.Height),
                Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        }

        protected override void OnDrawItem(DrawListViewItemEventArgs e)
        {
            // 大图标视图（画廊缩略图）走系统绘制：底色/字色已经设成深色，够用
            if (View != View.Details) { e.DrawDefault = true; return; }
            e.DrawDefault = false;   // Details：底色和文字统一在 DrawSubItem 里画
        }

        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            Color back = e.Item.Selected ? Color.FromArgb(22, 130, 110) : Theme.Field;
            using (SolidBrush b = new SolidBrush(back)) e.Graphics.FillRectangle(b, e.Bounds);
            TextRenderer.DrawText(e.Graphics, e.SubItem.Text, Font,
                new Rectangle(e.Bounds.X + 4, e.Bounds.Y, e.Bounds.Width - 8, e.Bounds.Height),
                Theme.Ink, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        }
    }

    public partial class MainForm
    {
        TabPage tabQueue;
        ListView lvQueue, lvGallery;
        ImageList galleryImages;
        Label lblGalleryInfo;
        NumericUpDown numQueueCount;
        CheckBox chkQueueSeedStep;
        CheckBox chkQueueFreeEach;
        volatile bool queueFreeEach;

        readonly List<RenderJob> jobQueue = new List<RenderJob>();
        readonly List<GalleryItem> galleryItems = new List<GalleryItem>();
        volatile bool queueStop;
        volatile bool suppressFinish;
        volatile bool lastJobOk;
        volatile bool galleryLoading;

        void BuildQueueTab()
        {
            tabQueue = new SmokeTabPage("队列与画廊");
            tabQueue.BackColor = Color.White;
            tabs.TabPages.Add(tabQueue);

            // ---------------- 左：任务队列 ----------------
            Label q0 = new Label();
            q0.Text = "任务队列：把当前参数连排几条，逐条自动跑（适合换种子批量出片）";
            q0.SetBounds(12, 6, 490, 20);
            tabQueue.Controls.Add(q0);

            lvQueue = new DarkListView();
            lvQueue.SetBounds(12, 26, 488, 178);
            lvQueue.View = View.Details;
            lvQueue.FullRowSelect = true;
            lvQueue.HideSelection = false;
            lvQueue.GridLines = false;
            lvQueue.Columns.Add("#", 28, HorizontalAlignment.Left);
            lvQueue.Columns.Add("提示词", 200, HorizontalAlignment.Left);
            lvQueue.Columns.Add("帧/步", 60, HorizontalAlignment.Left);
            lvQueue.Columns.Add("种子", 70, HorizontalAlignment.Left);
            lvQueue.Columns.Add("输出", 120, HorizontalAlignment.Left);
            // 窗口比设计稿宽时列宽不会跟着拉伸，表头右侧会露出一条系统默认的白底：
            // 让最后一列永远把剩余宽度吃满（详情见 FitQueueColumns）
            lvQueue.SizeChanged += delegate { FitQueueColumns(); };
            tabQueue.Controls.Add(lvQueue);

            Label q1 = new Label(); q1.Text = "条数"; q1.SetBounds(12, 212, 34, 20);
            tabQueue.Controls.Add(q1);
            numQueueCount = new NumericUpDown();
            numQueueCount.SetBounds(46, 210, 56, 24);
            numQueueCount.Minimum = 1; numQueueCount.Maximum = 50; numQueueCount.Value = 4;
            tabQueue.Controls.Add(numQueueCount);

            chkQueueSeedStep = new CheckBox();
            chkQueueSeedStep.Text = "每条种子 +1（不勾＝每条都用当前种子）";
            chkQueueSeedStep.SetBounds(112, 210, 380, 24);
            chkQueueSeedStep.Checked = true;
            tabQueue.Controls.Add(chkQueueSeedStep);

            Button bAdd = new Button(); bAdd.Text = "加入队列"; bAdd.SetBounds(12, 240, 90, 28);
            bAdd.Click += delegate { EnqueueCurrent(); };
            tabQueue.Controls.Add(bAdd);

            Button bRun = new Button(); bRun.Text = "开始跑队列"; bRun.SetBounds(110, 240, 100, 28);
            bRun.Click += delegate { StartQueue(); };
            tabQueue.Controls.Add(bRun);

            Button bStop = new Button(); bStop.Text = "跑完当前这条就停"; bStop.SetBounds(218, 240, 130, 28);
            bStop.Click += delegate { queueStop = true; Log("队列：当前这条跑完就停"); };
            tabQueue.Controls.Add(bStop);

            Button bDel = new Button(); bDel.Text = "移除选中"; bDel.SetBounds(356, 240, 78, 28);
            bDel.Click += delegate { RemoveSelectedQueueItem(); };
            tabQueue.Controls.Add(bDel);

            Button bClr = new Button(); bClr.Text = "清空"; bClr.SetBounds(440, 240, 60, 28);
            bClr.Click += delegate
            {
                if (worker != null && worker.IsAlive) { Log("队列正在跑，先停再清空"); return; }
                jobQueue.Clear(); RefreshQueueList();
            };
            tabQueue.Controls.Add(bClr);

            Label q2 = new Label();
            q2.ForeColor = Color.Gray;
            q2.SetBounds(12, 274, 490, 42);
            q2.Text = "加入队列时会把参数拍成快照：之后改界面不影响已排队的条目。\r\n"
                + "队列里每条都按「开始生成」的全部预检走一遍；中途点底部「取消」会打断当前这条并停掉整个队列。";
            tabQueue.Controls.Add(q2);

            chkQueueFreeEach = new CheckBox();
            chkQueueFreeEach.Text = "每条结束后释放显存（/free，下一条重新加载权重）";
            chkQueueFreeEach.SetBounds(12, 318, 470, 24);
            chkQueueFreeEach.Checked = true;
            tabQueue.Controls.Add(chkQueueFreeEach);

            // ---------------- 右：输出画廊 ----------------
            Label g0 = new Label();
            g0.Text = "输出画廊：本程序 output 目录里的成片（按时间倒序）";
            g0.SetBounds(512, 6, 494, 20);
            tabQueue.Controls.Add(g0);

            galleryImages = new ImageList();
            galleryImages.ImageSize = new Size(112, 112);
            galleryImages.ColorDepth = ColorDepth.Depth24Bit;

            lvGallery = new DarkListView();
            lvGallery.SetBounds(512, 26, 494, 214);
            lvGallery.View = View.LargeIcon;
            lvGallery.LargeImageList = galleryImages;
            lvGallery.HideSelection = false;
            lvGallery.MultiSelect = false;
            lvGallery.SelectedIndexChanged += delegate { ShowGalleryInfo(); };
            lvGallery.DoubleClick += delegate { OpenSelectedGalleryItem(); };
            tabQueue.Controls.Add(lvGallery);

            Button gRef = new Button(); gRef.Text = "刷新"; gRef.SetBounds(512, 246, 60, 28);
            gRef.Click += delegate { LoadGalleryAsync(); };
            tabQueue.Controls.Add(gRef);

            Button gOpen = new Button(); gOpen.Text = "打开"; gOpen.SetBounds(578, 246, 60, 28);
            gOpen.Click += delegate { OpenSelectedGalleryItem(); };
            tabQueue.Controls.Add(gOpen);

            Button gDir = new Button(); gDir.Text = "所在文件夹"; gDir.SetBounds(644, 246, 96, 28);
            gDir.Click += delegate { OpenSelectedGalleryFolder(); };
            tabQueue.Controls.Add(gDir);

            Button gReplay = new Button(); gReplay.Text = "读回参数"; gReplay.SetBounds(746, 246, 90, 28);
            gReplay.Click += delegate { ReplaySelectedGalleryItem(); };
            tabQueue.Controls.Add(gReplay);

            Button gTrash = new Button(); gTrash.Text = "移入回收站"; gTrash.SetBounds(842, 246, 100, 28);
            gTrash.Click += delegate { TrashSelectedGalleryItem(); };
            tabQueue.Controls.Add(gTrash);

            lblGalleryInfo = new Label();
            lblGalleryInfo.ForeColor = Color.FromArgb(60, 80, 80);
            lblGalleryInfo.SetBounds(512, 280, 494, 60);
            lblGalleryInfo.Text = "（点「刷新」扫描 output 目录）";
            tabQueue.Controls.Add(lblGalleryInfo);

            FitQueueColumns();
        }

        /// <summary>让最后一列吃掉剩余宽度，避免表头右侧露出系统白底。</summary>
        void FitQueueColumns()
        {
            if (lvQueue == null || lvQueue.Columns.Count == 0) return;
            int used = 0;
            for (int i = 0; i < lvQueue.Columns.Count - 1; i++) used += lvQueue.Columns[i].Width;
            int last = lvQueue.ClientSize.Width - used - 1;
            if (last < 60) last = 60;
            int lastIdx = lvQueue.Columns.Count - 1;
            if (lvQueue.Columns[lastIdx].Width != last) lvQueue.Columns[lastIdx].Width = last;
        }

        // ---------------- 队列 ----------------

        /// <summary>开发自检用：在指定生成页配好提示词 → 切到队列页 → 调 EnqueueCurrent，
        /// 返回结果摘要。验证「队列页点加入队列」不再被“当前页不是生成页”拦住。</summary>
        public string DiagQueueAdd(string mode, string prompt)
        {
            ShowTab(mode);
            SetPromptForTest(prompt);
            ShowTab("queue");
            int before = jobQueue.Count;
            EnqueueCurrent();
            int added = jobQueue.Count - before;
            string last = "";
            if (jobQueue.Count > 0)
            {
                RenderJob j = jobQueue[jobQueue.Count - 1];
                last = "|mode=" + j.Mode + "|w=" + j.Width + "|h=" + j.Height
                    + "|frames=" + j.Frames + "|cue=" + j.Prompt + "|ckpt=" + j.Checkpoint
                    + "|preview=" + j.Preview;
                StringBuilder outs = new StringBuilder();
                for (int i = 0; i < jobQueue.Count; i++)
                {
                    if (i > 0) outs.Append(";");
                    outs.Append(Path.GetFileName(jobQueue[i].OutputPath));
                }
                last += "|outs=" + outs.ToString();
            }
            return "added=" + added + "|total=" + jobQueue.Count + "|tab=" + CurrentMode()
                + "|lastGen=" + lastGenMode + last;
        }

        bool IsQueuedOutput(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            for (int i = 0; i < jobQueue.Count; i++)
            {
                if (string.Equals(jobQueue[i].OutputPath, path, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>给队列条目挑输出名：既要避开已存在的文件，也要避开队列里还没落盘的条目
        /// （Core.UniquePath 只看 File.Exists，连续排几条会拿到同一个文件名，跑起来互相覆盖）。</summary>
        string NextUniqueQueuedPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            if (!File.Exists(path) && !IsQueuedOutput(path)) return path;
            string dir = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(dir)) dir = ".";
            string stem = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            for (int i = 2; i < 10000; i++)
            {
                string p = Path.Combine(dir, stem + "_" + i + ext);
                if (!File.Exists(p) && !IsQueuedOutput(p)) return p;
            }
            return path;
        }

        /// <summary>队列里除第 skip 条以外，是否已有条目计划写这个路径。</summary>
        bool IsQueuedOutputExcept(string path, int skip)
        {
            if (string.IsNullOrEmpty(path)) return false;
            for (int j = 0; j < jobQueue.Count; j++)
            {
                if (j == skip) continue;
                if (string.Equals(jobQueue[j].OutputPath, path, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>复跑一条队列条目时的输出名：不能盖掉上一轮已经落盘的成片，
        /// 也不能撞上队列里别的条目还没跑出来的路径。首次跑（文件还不存在）时原样返回。</summary>
        string NextRerunPath(string path, int skip)
        {
            if (string.IsNullOrEmpty(path)) return path;
            if (!File.Exists(path) && !IsQueuedOutputExcept(path, skip)) return path;
            string dir = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(dir)) dir = ".";
            string stem = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            for (int n = 2; n < 10000; n++)
            {
                string p = Path.Combine(dir, stem + "_" + n + ext);
                if (!File.Exists(p) && !IsQueuedOutputExcept(p, skip)) return p;
            }
            return path;
        }

        /// <summary>深拷贝一条任务：队列里的条目必须是快照，不能跟着界面/分镜对象一起变。</summary>
        internal static RenderJob CloneJob(RenderJob s)
        {
            RenderJob d = new RenderJob();
            d.Mode = s.Mode; d.TextOnly = s.TextOnly; d.Prompt = s.Prompt;
            d.NegPrompt = s.NegPrompt;
            d.Refs = new List<string>(s.Refs);
            d.RefVideos = new List<string>(s.RefVideos);
            d.RefAudios = new List<string>(s.RefAudios);
            d.FirstFrame = s.FirstFrame; d.LastFrame = s.LastFrame;
            d.Width = s.Width; d.Height = s.Height; d.Frames = s.Frames;
            d.Steps = s.Steps; d.Seed = s.Seed; d.Lora = s.Lora;
            d.Loras = new List<LoraPick>(s.Loras);
            d.Sampler = s.Sampler; d.Cfg = s.Cfg; d.Crf = s.Crf;
            d.VigSrc = s.VigSrc; d.VigPins = s.VigPins; d.VigEdit = s.VigEdit;
            d.VigRefs = new List<string>(s.VigRefs);
            d.OutputPath = s.OutputPath; d.SecondsChosen = s.SecondsChosen;
            d.Checkpoint = s.Checkpoint; d.VramBudget = s.VramBudget; d.RamLimitMb = s.RamLimitMb;
            d.RefCache = s.RefCache; d.KeyUntil = s.KeyUntil;
            d.Options = new List<string>(s.Options);
            d.Shots = new List<Shot>();
            foreach (Shot sh in s.Shots)
            {
                Shot c = new Shot();
                c.Prompt = sh.Prompt; c.Frames = sh.Frames; c.FirstFrame = sh.FirstFrame;
                c.Refs = new List<string>(sh.Refs);
                c.RefMod = sh.RefMod; c.RefModStrength = sh.RefModStrength; c.Chain = sh.Chain;
                d.Shots.Add(c);
            }
            d.CanvasPath = s.CanvasPath; d.MaskSpec = s.MaskSpec; d.Denoise = s.Denoise;
            d.FaceFix = s.FaceFix; d.DiffDiffusion = s.DiffDiffusion;
            d.Pins = s.Pins; d.AudioWindow = s.AudioWindow; d.PixFmt = s.PixFmt;
            d.NameTemplate = s.NameTemplate; d.GpuLimit = s.GpuLimit; d.SwigluOff = s.SwigluOff;
            d.SparkReblock = s.SparkReblock; d.StepCache = s.StepCache; d.StepCacheThresh = s.StepCacheThresh;
            d.RefScale = s.RefScale; d.PromptOnlyRefs = s.PromptOnlyRefs;
            d.TextEncoder = s.TextEncoder; d.PlatoKey = s.PlatoKey;
            d.Upscaler = s.Upscaler; d.UpscaleInput = s.UpscaleInput;
            d.UpscaleDetail = s.UpscaleDetail; d.UpscaleInterval = s.UpscaleInterval;
            d.ControlNet = s.ControlNet; d.Control = s.Control;
            d.ControlStrength = s.ControlStrength; d.ControlStart = s.ControlStart; d.ControlEnd = s.ControlEnd;
            d.Wide = s.Wide; d.WinFrames = s.WinFrames; d.WinOverlap = s.WinOverlap; d.WinBlend = s.WinBlend;
            d.Spectral = s.Spectral; d.Preview = s.Preview;
            d.IdleUnloadSeconds = s.IdleUnloadSeconds; d.StartFree = s.StartFree;
            d.VideoCodec = s.VideoCodec; d.NativeShots = s.NativeShots;
            d.RunId = s.RunId;
            d.Magi2Root = s.Magi2Root; d.Magi2Exe = s.Magi2Exe; d.Magi2Model = s.Magi2Model ?? "";
            d.Magi2TextEncoder = s.Magi2TextEncoder ?? "";
            d.Magi2Mode = s.Magi2Mode;
            d.Magi2Image = s.Magi2Image; d.Magi2Lora = s.Magi2Lora;
            d.Magi2Images = new List<string>(s.Magi2Images ?? new List<string>());
            d.Magi2Video = s.Magi2Video; d.Magi2AudioRef = s.Magi2AudioRef;
            d.Magi2LoraStrength = s.Magi2LoraStrength; d.Magi2Fps = s.Magi2Fps;
            d.Magi2Audio = s.Magi2Audio; d.Magi2Spark = s.Magi2Spark;
            d.Magi2Preview = s.Magi2Preview;
            d.Magi2VramGb = s.Magi2VramGb; d.Magi2RamGb = s.Magi2RamGb;
            // 精修参数也要进快照：队列复跑时才知道这条要导出采样数据、要不要接着跑第二步
            d.Magi2Refiner = s.Magi2Refiner;
            d.Magi2RefinerScale = s.Magi2RefinerScale ?? "trained";
            d.Magi2RefinerNoise = s.Magi2RefinerNoise;
            d.Magi2RefinerDir = s.Magi2RefinerDir ?? "";
            d.Magi2RefinerLoraDir = s.Magi2RefinerLoraDir ?? "";
            d.Magi2RefinerPython = s.Magi2RefinerPython ?? "";
            d.Magi2RefinerAuto = s.Magi2RefinerAuto;
            d.Magi2RefineOnly = s.Magi2RefineOnly;
            d.Magi2RefineSourceId = s.Magi2RefineSourceId ?? "";
            return d;
        }

        void EnqueueCurrent()
        {
            if (worker != null && worker.IsAlive) { Log("已有任务在跑，等它跑完再排队列"); return; }
            // 点「加入队列」时当前页必然是「队列与画廊」，而参数是在生成页配的。
            // 不能直接在当前页 BuildJob（CurrentMode()=="queue" 会被拦，且百万像素等参数
            // 是在切页时由 SyncMode 同步的），所以临时切回最近停留的生成页读完参数再切回。
            TabPage restore = tabs.SelectedTab;
            bool switched = !IsGenerationMode(CurrentMode());
            string gm = lastGenMode;
            RenderJob baseJob = null;
            try
            {
                if (switched)
                {
                    if (!IsGenerationMode(gm) || !SelectTab(gm))
                    {
                        MessageBox.Show(this, "还没在生成页配过参数。\r\n\r\n"
                            + "先去左侧「多模态参考 / 首尾帧 / AI 生图 / 视频改写 / 分镜 / MAGI-2 生视频」把参数配好，再回这一页点「加入队列」。", "提示");
                        return;
                    }
                    SyncMode();   // 确保该页的参数组（百万像素 / 局部重绘预设等）已同步
                }
                if (gm == "magi2") baseJob = BuildMagi2JobFromUi();
                else
                {
                    baseJob = BuildJob();
                    if (baseJob == null) return;             // BuildJob 自己已经弹过提示
                    baseJob.Checkpoint = CurrentCheckpointForMode();
                }
            }
            finally
            {
                if (switched && restore != null && tabs.TabPages.Contains(restore) && tabs.SelectedTab != restore)
                {
                    tabs.SelectedTab = restore;
                    SyncMode();   // 交还队列页（日志/预览不再停在生成页状态）
                }
            }
            if (switched && restore != null && tabs.SelectedTab != restore)
            {
                try { tabs.SelectedTab = restore; SyncMode(); } catch { }
            }

            EnqueueJobCopies(baseJob);
        }

        /// <summary>把一份参数快照按「条数 / 种子+1」复制成 n 条排队（H3 和 MAGI-2 共用）。</summary>
        void EnqueueJobCopies(RenderJob baseJob)
        {
            if (baseJob == null) return;
            int n = (int)numQueueCount.Value;
            bool step = chkQueueSeedStep.Checked;
            int baseSeed = baseJob.Seed;
            if (step && baseSeed <= 0) baseSeed = new Random(Environment.TickCount).Next(1, 1000000);

            for (int i = 0; i < n; i++)
            {
                RenderJob c = CloneJob(baseJob);
                if (step) c.Seed = baseSeed + i;
                // 每条给一个不撞名的输出路径（既避开已有文件，也避开队列里还没落盘的条目）
                c.OutputPath = NextUniqueQueuedPath(baseJob.OutputPath);
                jobQueue.Add(c);
            }
            Log("已加入队列 " + n + " 条（共 " + jobQueue.Count + " 条）");
            RefreshQueueList();
        }

        void RefreshQueueList()
        {
            if (lvQueue == null) return;
            lvQueue.BeginUpdate();
            try
            {
                lvQueue.Items.Clear();
                for (int i = 0; i < jobQueue.Count; i++)
                {
                    RenderJob j = jobQueue[i];
                    string p = j.Prompt.Replace("\r", " ").Replace("\n", " ");
                    if (p.Length > 30) p = p.Substring(0, 30) + "…";
                    ListViewItem it = new ListViewItem((i + 1).ToString());
                    it.SubItems.Add(p);
                    it.SubItems.Add((j.Mode == "magi2" ? "MAGI-2 " : "") + j.Frames + "/" + j.Steps);
                    it.SubItems.Add(j.Seed.ToString());
                    it.SubItems.Add(Path.GetFileName(j.OutputPath));
                    it.Tag = i;
                    lvQueue.Items.Add(it);
                }
            }
            finally { lvQueue.EndUpdate(); }
        }

        void RemoveSelectedQueueItem()
        {
            if (lvQueue == null || lvQueue.SelectedItems.Count == 0) return;
            if (worker != null && worker.IsAlive) { Log("队列正在跑，跑完再改"); return; }
            List<int> idx = new List<int>();
            foreach (ListViewItem it in lvQueue.SelectedItems) idx.Add((int)it.Tag);
            idx.Sort();
            for (int i = idx.Count - 1; i >= 0; i--)
                if (idx[i] >= 0 && idx[i] < jobQueue.Count) jobQueue.RemoveAt(idx[i]);
            RefreshQueueList();
        }

        void StartQueue()
        {
            if (worker != null && worker.IsAlive) { Log("已有任务在跑"); return; }
            if (jobQueue.Count == 0) { MessageBox.Show(this, "队列是空的：先在生成页把参数配好，再点「加入队列」", "提示"); return; }
            bool hasH3 = false;
            for (int i = 0; i < jobQueue.Count; i++)
                if (jobQueue[i] != null && jobQueue[i].Mode != "magi2") { hasH3 = true; break; }
            string exe = txtTela.Text.Trim();
            string md = txtModels.Text.Trim();
            if (hasH3)
            {
                if (!File.Exists(exe)) { MessageBox.Show(this, "找不到 tela.exe，请先选程序", "提示"); return; }
                if (!Directory.Exists(Path.Combine(md, "diffusion_models"))) { MessageBox.Show(this, "模型目录不对：缺 diffusion_models", "提示"); return; }
            }

            queueStop = false;
            cancelRequested = false;
            queueFreeEach = chkQueueFreeEach != null && chkQueueFreeEach.Checked;
            BeginRunLog();          // 队列从名片切到运行日志（否则 Log 在 showingAd 时被静默）
            btnStart.Enabled = false;
            if (btnMagiStart != null) btnMagiStart.Enabled = false;
            btnCancel.Enabled = true;
            bar.Style = ProgressBarStyle.Marquee;
            bar.MarqueeAnimationSpeed = 30;
            worker = new Thread(delegate () { RunQueue(exe, md); });
            worker.IsBackground = true;
            worker.Start();
        }

        void RunQueue(string exe, string modelsDir)
        {
            int okCount = 0, failCount = 0, ran = 0;
            suppressFinish = true;
            try
            {
                for (int i = 0; i < jobQueue.Count; i++)
                {
                    if (queueStop || cancelRequested)
                    {
                        Log("队列已停：还有 " + (jobQueue.Count - i) + " 条没跑");
                        break;
                    }
                    RenderJob queued = jobQueue[i];
                    ran++;
                    Log("—— 队列 " + (i + 1) + "/" + jobQueue.Count + "：种子 " + queued.Seed + " ——");
                    cancelRequested = false;
                    warnedLowMem = false;
                    runStart = DateTime.Now;
                    lastJobOk = false;
                    // 队列跑完不清空条目，可以再点一次「开始跑队列」。所以每次都深拷贝一份再跑：
                    // ① RunWorker/RunMagi2Job 会往 job.Options 里追加（gpu_limit、swiglu_quant、
                    //    step_cache、controlnet…），拿快照对象直接跑第二遍就会把这些参数重复下发；
                    // ② 成片会盖掉上一轮同名的；③ RunId 不变会被生成记录当成「同一次任务」直接丢掉。
                    RenderJob job = CloneJob(queued);
                    job.RunId = Guid.NewGuid().ToString("N");
                    string planned = job.OutputPath;
                    job.OutputPath = NextRerunPath(planned, i);
                    if (!string.Equals(planned, job.OutputPath, StringComparison.OrdinalIgnoreCase))
                        Log("复跑保护：保留上一轮成片 " + Path.GetFileName(planned) + "，本次输出 " + Path.GetFileName(job.OutputPath));
                    try
                    {
                        // MAGI-2 是独立 tela render 命令行（0.6.3 多量化版）；其余走 H3 的 serve 流程。
                        if (job.Mode == "magi2") RunMagi2Job(job);
                        else RunWorker(exe, modelsDir, job.Checkpoint, job);
                    }
                    catch (Exception ex) { Log("队列这一条异常：" + ex.Message); }
                    if (lastJobOk) okCount++; else failCount++;
                    if (i + 1 < jobQueue.Count && !queueStop && !cancelRequested)
                    {
                        if (job.Mode == "magi2")
                        {
                            // 独立命令行跑完就退出，没有常驻 serve 可以 /free；失败也顺手停一次。
                            if (!lastJobOk) { try { serve.Stop(); } catch { } }
                            else Log("队列：MAGI-2 是独立命令行，没有常驻显存可释放；下一条直接开跑");
                        }
                        else if (!lastJobOk)
                        {
                            // 失败后引擎可能留着半截状态；停掉 serve，下一条会重新拉起一个干净的
                            Log("队列：这一条失败，停掉 tela serve，下一条重新拉起（避免失败状态带到下一条）");
                            try { serve.Stop(); } catch { }
                        }
                        else if (queueFreeEach)
                        {
                            bool freed = false;
                            try { freed = serve.Free(); } catch { }
                            Log(freed ? "队列：已请求释放显存（/free），下一条会重新加载权重" : "队列：/free 没成功（serve 可能没在运行）");
                            Thread.Sleep(200);
                        }
                    }
                }
            }
            finally
            {
                suppressFinish = false;
                Finish(failCount == 0 && okCount > 0,
                    "队列结束：成功 " + okCount + "，失败 " + failCount + (ran < jobQueue.Count ? "，未跑 " + (jobQueue.Count - ran) : ""));
            }
        }

        // ---------------- 画廊 ----------------

        void LoadGalleryAsync()
        {
            if (galleryLoading) { Log("画廊正在扫描，稍等"); return; }
            galleryLoading = true;
            if (lblGalleryInfo != null) lblGalleryInfo.Text = "正在扫描 output 并生成缩略图…";
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<GalleryItem> items = new List<GalleryItem>();
                string err = "";
                try
                {
                    string dir = Path.Combine(AppInfo.AppDir, "output");
                    items = OutputGallery.Scan(dir, out err);
                    string ff = EnvFixer.FindFfmpeg();
                    string probe = EnvFixer.FindFfprobe();
                    string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                                "tela-Studio", "thumbs");
                    foreach (GalleryItem it in items)
                    {
                        string e2;
                        it.Meta = OutputGallery.ReadMeta(it, probe, out e2);
                        if (!string.IsNullOrEmpty(ff))
                        {
                            string t = OutputGallery.MakeThumb(it, ff, cache, out e2);
                            if (t.Length > 0) it.ThumbPath = t;
                        }
                    }
                }
                catch (Exception ex) { err = ex.Message; }

                string finalErr = err;
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        galleryLoading = false;
                        galleryItems.Clear();
                        galleryItems.AddRange(items);
                        FillGalleryList();
                        if (lblGalleryInfo != null)
                            lblGalleryInfo.Text = finalErr.Length > 0 ? ("扫描有问题：" + finalErr) : ("共 " + items.Count + " 个文件");
                    });
                }
                catch { galleryLoading = false; }
            });
        }

        void FillGalleryList()
        {
            if (lvGallery == null) return;
            lvGallery.BeginUpdate();
            try
            {
                lvGallery.Items.Clear();
                galleryImages.Images.Clear();
                foreach (GalleryItem it in galleryItems)
                {
                    int idx = -1;
                    if (!string.IsNullOrEmpty(it.ThumbPath) && File.Exists(it.ThumbPath))
                    {
                        try
                        {
                            using (Image im = Image.FromFile(it.ThumbPath))
                            {
                                galleryImages.Images.Add(im);
                                idx = galleryImages.Images.Count - 1;
                            }
                        }
                        catch { }
                    }
                    ListViewItem lvi = new ListViewItem(it.Name);
                    if (idx >= 0) lvi.ImageIndex = idx;
                    lvi.Tag = it;
                    lvGallery.Items.Add(lvi);
                }
            }
            finally { lvGallery.EndUpdate(); }
            ShowGalleryInfo();
        }

        GalleryItem SelectedGalleryItem()
        {
            if (lvGallery == null || lvGallery.SelectedItems.Count == 0) return null;
            return lvGallery.SelectedItems[0].Tag as GalleryItem;
        }

        void ShowGalleryInfo()
        {
            if (lblGalleryInfo == null) return;
            GalleryItem it = SelectedGalleryItem();
            if (it == null) return;
            string d = OutputGallery.Describe(it);
            if (it.Meta == null) d += "\r\n（这个文件里没有引擎写的参数）";
            lblGalleryInfo.Text = d + "\r\n" + it.Path;
        }

        void OpenSelectedGalleryItem()
        {
            GalleryItem it = SelectedGalleryItem();
            if (it == null) return;
            try { Process.Start(it.Path); }
            catch (Exception ex) { MessageBox.Show(this, "打不开：" + ex.Message, "提示"); }
        }

        void OpenSelectedGalleryFolder()
        {
            GalleryItem it = SelectedGalleryItem();
            if (it == null) return;
            try { Process.Start("explorer.exe", "/select,\"" + it.Path + "\""); }
            catch (Exception ex) { MessageBox.Show(this, "打不开文件夹：" + ex.Message, "提示"); }
        }

        void ReplaySelectedGalleryItem()
        {
            GalleryItem it = SelectedGalleryItem();
            if (it == null) { MessageBox.Show(this, "先选一个成片", "提示"); return; }
            string err;
            Dictionary<string, object> meta = PresetStore.ReadOutputMetadata(it.Path, EnvFixer.FindFfprobe(), out err);
            if (meta == null)
            {
                MessageBox.Show(this, "这个文件里读不到参数：" + err + "\r\n\r\n只有引擎写进元数据的成片才能回放。", "读不到参数");
                return;
            }
            ApplyPresetFields(meta, it.Name);
            MessageBox.Show(this, "已把参数套到界面上（详情看日志）。", "回放完成");
        }

        void TrashSelectedGalleryItem()
        {
            GalleryItem it = SelectedGalleryItem();
            if (it == null) { MessageBox.Show(this, "先选一个文件", "提示"); return; }
            DialogResult dr = MessageBox.Show(this, "把「" + it.Name + "」移入同目录的 .trash？\r\n\r\n"
                + "不会永久删除：随时能去 .trash 文件夹里拿回来。", "确认",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (dr != DialogResult.Yes) return;
            string err;
            string moved = OutputGallery.MoveToTrash(it, out err);
            if (moved.Length == 0) { MessageBox.Show(this, "移不动：" + err, "提示"); return; }
            Log("已移入回收站：" + moved);
            galleryItems.Remove(it);
            FillGalleryList();
        }
    }
}
