// StudioHistoryPage.cs - 生成记录页：自动记录每次任务（成功/失败/取消）、收藏、复用、再来一次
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
    public partial class MainForm
    {
        TabPage tabHistory;
        DarkListView lvHistory;
        PictureBox picHistory;
        Label lblHistoryInfo, lblHistoryCount;
        TextBox txtHistorySearch;
        ComboBox cboHistoryMode;
        CheckBox chkHistoryStarOnly;
        readonly List<HistoryEntry> historyEntries = new List<HistoryEntry>();
        HistoryEntry selectedHistory;
        int historyPreviewSeq;
        RenderJob activeJob;
        DateTime activeJobStart = DateTime.MinValue;

        int ActiveJobCount()
        {
            return (worker != null && worker.IsAlive) ? 1 : 0;
        }

        /// <summary>Finish 的 UI 线程收尾里调用：把这次任务（含失败/取消）写进生成记录。</summary>
        void RecordHistory(RenderJob job, bool ok, string msg)
        {
            if (job == null) return;
            try
            {
                string id = string.IsNullOrEmpty(job.RunId) ? Guid.NewGuid().ToString("N") : job.RunId;
                job.RunId = id;
                for (int i = 0; i < historyEntries.Count; i++)
                    if (historyEntries[i] != null && historyEntries[i].Id == id) return;   // 同一次任务只记一条
                string status = ok ? "done" : ((msg ?? "").IndexOf("取消", StringComparison.Ordinal) >= 0 ? "canceled" : "failed");
                string output = "";
                if (ok && !string.IsNullOrEmpty(job.OutputPath) && File.Exists(job.OutputPath)) output = job.OutputPath;
                if (output.Length == 0 && !string.IsNullOrEmpty(msg))
                {
                    int k = msg.IndexOf("→", StringComparison.Ordinal);
                    if (k >= 0)
                    {
                        string p = msg.Substring(k + 1).Trim();
                        if (p.Length > 0 && File.Exists(p)) output = p;
                    }
                }
                HistoryEntry h = new HistoryEntry();
                h.Id = id;
                h.CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                h.Mode = job.Mode ?? "";
                h.Prompt = job.Prompt ?? "";
                if (h.Prompt.Length == 0 && job.Shots != null && job.Shots.Count > 0 && job.Shots[0] != null)
                    h.Prompt = (job.Shots[0].Prompt ?? "") + (job.Shots.Count > 1 ? " …" : "");
                h.Status = status;
                h.Output = output;
                h.Error = ok ? "" : (msg ?? "");
                h.Seconds = (activeJobStart == DateTime.MinValue) ? 0 : Math.Max(0, (DateTime.Now - activeJobStart).TotalSeconds);
                h.Job = CloneJob(job);
                h.Star = false;
                historyEntries.Insert(0, h);
                while (historyEntries.Count > HistoryStore.MaxEntries) historyEntries.RemoveAt(historyEntries.Count - 1);
                SaveHistory();
                if (HistoryVisible()) RefreshHistoryList();
            }
            catch (Exception ex)
            {
                Log("写生成记录失败：" + ex.Message);
            }
        }

        void BuildHistoryTab()
        {
            tabHistory = new SmokeTabPage("生成记录");
            tabHistory.BackColor = Color.White;
            tabs.TabPages.Add(tabHistory);

            Label t = new Label();
            t.Text = "生成记录：每次生成自动留一条（提示词、素材、参数、种子、成片、耗时）；收藏后能快速找到，可复用参数或换个种子再来一次。";
            t.SetBounds(12, 6, 996, 20);
            tabHistory.Controls.Add(t);

            lvHistory = new DarkListView();
            lvHistory.SetBounds(12, 26, 650, 208);
            lvHistory.View = View.Details;
            lvHistory.FullRowSelect = true;
            lvHistory.HideSelection = false;
            lvHistory.GridLines = false;
            lvHistory.MultiSelect = false;
            lvHistory.Columns.Add("时间", 144, HorizontalAlignment.Left);
            lvHistory.Columns.Add("收藏", 52, HorizontalAlignment.Left);
            lvHistory.Columns.Add("模式", 84, HorizontalAlignment.Left);
            lvHistory.Columns.Add("提示词", 228, HorizontalAlignment.Left);
            lvHistory.Columns.Add("种子", 58, HorizontalAlignment.Left);
            lvHistory.Columns.Add("状态", 64, HorizontalAlignment.Left);
            lvHistory.SizeChanged += delegate { FitHistoryColumns(); };
            lvHistory.SelectedIndexChanged += delegate { ShowHistorySelection(); };
            lvHistory.DoubleClick += delegate { OpenSelectedHistory(); };
            tabHistory.Controls.Add(lvHistory);
            DarkScroll.Apply(lvHistory);

            picHistory = new PictureBox();
            picHistory.SetBounds(676, 26, 320, 144);
            picHistory.SizeMode = PictureBoxSizeMode.Zoom;
            picHistory.BackColor = Color.FromArgb(10, 16, 20);
            picHistory.BorderStyle = BorderStyle.None;
            tabHistory.Controls.Add(picHistory);

            lblHistoryInfo = new Label();
            lblHistoryInfo.SetBounds(676, 172, 320, 66);
            lblHistoryInfo.ForeColor = Color.FromArgb(55, 75, 80);
            lblHistoryInfo.Text = "（选中一条记录查看详情）";
            lblHistoryInfo.AutoEllipsis = true;
            tabHistory.Controls.Add(lblHistoryInfo);

            Button bStar = new Button(); bStar.Text = "收藏/取消"; bStar.SetBounds(12, 240, 94, 28);
            bStar.Click += delegate { StarSelectedHistory(); };
            tabHistory.Controls.Add(bStar);

            Button bReuse = new Button(); bReuse.Text = "复用参数"; bReuse.SetBounds(112, 240, 88, 28);
            bReuse.Click += delegate { ReuseSelectedHistory(); };
            tabHistory.Controls.Add(bReuse);

            Button bAgain = new Button(); bAgain.Text = "再来一次"; bAgain.SetBounds(206, 240, 88, 28);
            bAgain.Click += delegate { ReplaySelectedHistory(); };
            tabHistory.Controls.Add(bAgain);

            Button bOpen = new Button(); bOpen.Text = "打开"; bOpen.SetBounds(300, 240, 64, 28);
            bOpen.Click += delegate { OpenSelectedHistory(); };
            tabHistory.Controls.Add(bOpen);

            Button bFolder = new Button(); bFolder.Text = "所在文件夹"; bFolder.SetBounds(370, 240, 94, 28);
            bFolder.Click += delegate { OpenHistoryFolder(); };
            tabHistory.Controls.Add(bFolder);

            Button bDel = new Button(); bDel.Text = "删除记录"; bDel.SetBounds(470, 240, 84, 28);
            bDel.Click += delegate { DeleteSelectedHistory(); };
            tabHistory.Controls.Add(bDel);

            Button bRef = new Button(); bRef.Text = "刷新"; bRef.SetBounds(560, 240, 64, 28);
            bRef.Click += delegate { LoadHistoryFromDisk(); };
            tabHistory.Controls.Add(bRef);

            Label fl = new Label(); fl.Text = "搜索"; fl.SetBounds(12, 282, 34, 20);
            tabHistory.Controls.Add(fl);
            txtHistorySearch = new TextBox();
            txtHistorySearch.SetBounds(48, 279, 180, 24);
            txtHistorySearch.TextChanged += delegate { RefreshHistoryList(); };
            tabHistory.Controls.Add(txtHistorySearch);

            cboHistoryMode = new ComboBox();
            cboHistoryMode.SetBounds(238, 279, 110, 24);
            cboHistoryMode.DropDownStyle = ComboBoxStyle.DropDownList;
            cboHistoryMode.Items.AddRange(new object[] { "全部模式", "视频生成", "生图", "分镜", "视频改写", "MAGI-2" });
            cboHistoryMode.SelectedIndex = 0;
            cboHistoryMode.SelectedIndexChanged += delegate { RefreshHistoryList(); };
            tabHistory.Controls.Add(cboHistoryMode);

            chkHistoryStarOnly = new CheckBox();
            chkHistoryStarOnly.Text = "只看收藏";
            chkHistoryStarOnly.SetBounds(358, 281, 100, 22);
            chkHistoryStarOnly.CheckedChanged += delegate { RefreshHistoryList(); };
            tabHistory.Controls.Add(chkHistoryStarOnly);

            lblHistoryCount = new Label();
            lblHistoryCount.SetBounds(470, 282, 190, 20);
            lblHistoryCount.ForeColor = Color.Gray;
            tabHistory.Controls.Add(lblHistoryCount);

            Label hint = new Label();
            hint.ForeColor = Color.Gray;
            hint.SetBounds(12, 316, 996, 22);
            hint.AutoEllipsis = true;
            hint.Text = "记录存在 data\\history.json（最多 500 条）；复用只填界面不自动开跑；再来一次用相同参数换种子重跑；删除记录可把成片移入 .trash。";
            tabHistory.Controls.Add(hint);

            LoadHistoryFromDisk();
        }

        void FitHistoryColumns()
        {
            if (lvHistory == null || lvHistory.Columns.Count == 0) return;
            int used = 0;
            for (int i = 0; i < lvHistory.Columns.Count - 1; i++) used += lvHistory.Columns[i].Width;
            int last = lvHistory.ClientSize.Width - used - 1;
            if (last < 60) last = 60;
            int idx = lvHistory.Columns.Count - 1;
            if (lvHistory.Columns[idx].Width != last) lvHistory.Columns[idx].Width = last;
        }

        void LoadHistoryFromDisk()
        {
            string err;
            List<HistoryEntry> list = HistoryStore.Load(HistoryStore.DefaultPath, out err);
            historyEntries.Clear();
            historyEntries.AddRange(list);
            if (err.Length > 0) Log(err);
            RefreshHistoryList();
        }

        void SaveHistory()
        {
            string err;
            if (!HistoryStore.Save(HistoryStore.DefaultPath, historyEntries, out err) && err.Length > 0)
                Log("保存生成记录失败：" + err);
        }

        static string HistoryModeLabel(string mode)
        {
            switch ((mode ?? "").ToLowerInvariant())
            {
                case "ref2va": return "视频·参考";
                case "fl2va": return "视频·首尾帧";
                case "image": return "生图";
                case "viggle": return "视频改写";
                case "inpaint": return "局部重绘";
                case "board": return "分镜";
                case "magi2": return "MAGI-2";
                default: return mode ?? "";
            }
        }

        static string HistoryStatusLabel(string status)
        {
            if (status == "done") return "完成";
            if (status == "canceled") return "已取消";
            return "失败";
        }

        bool HistoryVisible()
        {
            return tabHistory != null && tabHistory.Visible;
        }

        void RefreshHistoryList()
        {
            if (lvHistory == null) return;
            string keepId = selectedHistory == null ? "" : selectedHistory.Id;
            string q = txtHistorySearch == null ? "" : (txtHistorySearch.Text ?? "").Trim();
            bool starOnly = chkHistoryStarOnly != null && chkHistoryStarOnly.Checked;
            int modeSel = cboHistoryMode == null ? 0 : cboHistoryMode.SelectedIndex;
            lvHistory.BeginUpdate();
            try
            {
                lvHistory.Items.Clear();
                for (int i = 0; i < historyEntries.Count; i++)
                {
                    HistoryEntry h = historyEntries[i];
                    if (h == null) continue;
                    if (starOnly && !h.Star) continue;
                    if (modeSel == 1 && !(h.Mode == "ref2va" || h.Mode == "fl2va")) continue;
                    if (modeSel == 2 && !(h.Mode == "image" || h.Mode == "inpaint")) continue;
                    if (modeSel == 3 && h.Mode != "board") continue;
                    if (modeSel == 4 && h.Mode != "viggle") continue;
                    if (modeSel == 5 && h.Mode != "magi2") continue;
                    if (q.Length > 0)
                    {
                        string hay = (h.Prompt ?? "") + "\n" + (h.Output ?? "") + "\n" + HistoryModeLabel(h.Mode);
                        if (hay.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    }
                    string p = (h.Prompt ?? "").Replace("\r", " ").Replace("\n", " ");
                    if (p.Length > 60) p = p.Substring(0, 60) + "…";
                    if (p.Length == 0) p = "（无提示词）";
                    string when = h.CreatedAt ?? "";
                    if (when.Length >= 16) when = when.Substring(5, 11);   // 列表里显示 MM-dd HH:mm，完整时间在右侧详情
                    ListViewItem it = new ListViewItem(when);
                    it.SubItems.Add(h.Star ? "★" : "");
                    it.SubItems.Add(HistoryModeLabel(h.Mode));
                    it.SubItems.Add(p);
                    it.SubItems.Add(h.Job == null ? "" : h.Job.Seed.ToString());
                    it.SubItems.Add(HistoryStatusLabel(h.Status));
                    it.Tag = h;
                    lvHistory.Items.Add(it);
                }
            }
            finally { lvHistory.EndUpdate(); }
            if (lblHistoryCount != null)
                lblHistoryCount.Text = "显示 " + lvHistory.Items.Count + " / 共 " + historyEntries.Count + " 条";
            if (keepId.Length > 0)
            {
                for (int i = 0; i < lvHistory.Items.Count; i++)
                {
                    HistoryEntry h = lvHistory.Items[i].Tag as HistoryEntry;
                    if (h != null && h.Id == keepId) { lvHistory.SelectedItems.Clear(); lvHistory.Items[i].Selected = true; break; }
                }
            }
            if (lvHistory.SelectedItems.Count == 0) ShowHistorySelection();
        }

        void ShowHistorySelection()
        {
            selectedHistory = null;
            if (picHistory != null)
            {
                Image old = picHistory.Image; picHistory.Image = null; if (old != null) old.Dispose();
            }
            if (lblHistoryInfo != null) lblHistoryInfo.Text = "（选中一条记录查看详情）";
            if (lvHistory == null || lvHistory.SelectedItems.Count == 0) return;
            HistoryEntry h = lvHistory.SelectedItems[0].Tag as HistoryEntry;
            if (h == null) return;
            selectedHistory = h;
            RenderJob j = h.Job;
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("时间：" + (h.CreatedAt ?? ""));
            sb.Append("状态：").Append(HistoryStatusLabel(h.Status));
            if (h.Seconds > 0) sb.Append("　耗时 ").Append(h.Seconds.ToString("0.0")).Append(" 秒");
            sb.AppendLine();
            if (j != null)
            {
                sb.Append("尺寸：").Append(j.Width).Append("×").Append(j.Height)
                  .Append("　").Append(j.Frames).Append(" 帧　").Append(j.Steps).Append(" 步　种子 ").Append(j.Seed);
                sb.AppendLine();
            }
            if (j != null && j.Mode == "magi2")
            {
                string mm = j.Magi2Mode == "i2v" ? "I2V 首帧" : (j.Magi2Mode == "r2v" ? "R2V 参考" : "T2V 文生");
                sb.Append("MAGI-2：").Append(mm).Append("　").Append(j.Magi2Fps.ToString("0.#")).Append(" fps");
                if (j.Magi2Audio) sb.Append("　音频");
                if (j.Magi2Spark) sb.Append("　Spark");
                if (!string.IsNullOrEmpty(j.Magi2Lora)) sb.Append("　LoRA ").Append(Path.GetFileName(j.Magi2Lora));
                sb.AppendLine();
                if (j.Magi2Refiner)
                {
                    sb.Append("Refiner 二采：").Append(j.Magi2RefinerScale == "2x" ? "精确 2 倍" : "训练尺寸")
                      .Append("　重绘强度 ").Append(j.Magi2RefinerNoise);
                    if (j.Magi2RefineOnly) sb.Append("　（只精修上次原片：成片是精修版）");
                    else if (!j.Magi2RefinerAuto) sb.Append("　（只导出采样数据，未自动精修）");
                    sb.AppendLine();
                }
            }
            sb.Append("成片：").Append(string.IsNullOrEmpty(h.Output) ? "（没有成片）" : Path.GetFileName(h.Output));
            if (h.Status != "done" && !string.IsNullOrEmpty(h.Error))
                sb.AppendLine().Append("原因：").Append(h.Error.Length > 120 ? h.Error.Substring(0, 120) + "…" : h.Error);
            if (lblHistoryInfo != null) lblHistoryInfo.Text = sb.ToString();

            if (picHistory != null && !string.IsNullOrEmpty(h.Output) && File.Exists(h.Output))
                LoadHistoryThumb(h);
        }

        void LoadHistoryThumb(HistoryEntry h)
        {
            if (picHistory == null || h == null) return;
            int seq = ++historyPreviewSeq;
            string id = h.Id;
            string path = h.Output;
            string kind = AssetLibrary.KindOf(path);
            ThreadPool.QueueUserWorkItem(delegate
            {
                string thumb = "";
                try
                {
                    string ff = EnvFixer.FindFfmpeg();
                    string cache = Path.Combine(AppInfo.DataDir, "thumbs", "history");
                    if (kind == "image")
                    {
                        thumb = MakeImageThumbFile(path, cache, "hist", 320);
                    }
                    else
                    {
                        GalleryItem gi = new GalleryItem();
                        gi.Path = path;
                        gi.Name = Path.GetFileName(path);
                        gi.Kind = "video";
                        string e2;
                        thumb = OutputGallery.MakeThumb(gi, ff, cache, out e2);
                    }
                }
                catch { }
                if (thumb.Length == 0) return;
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        if (seq != historyPreviewSeq || picHistory == null || picHistory.IsDisposed) return;
                        if (selectedHistory == null || selectedHistory.Id != id) return;
                        try
                        {
                            using (Image im = Image.FromFile(thumb))
                            {
                                Bitmap bmp = new Bitmap(im);
                                Image old = picHistory.Image;
                                picHistory.Image = bmp;
                                if (old != null) old.Dispose();
                            }
                        }
                        catch { }
                    });
                }
                catch { }
            });
        }

        void OpenSelectedHistory()
        {
            if (selectedHistory == null) { MessageBox.Show(this, "先选一条记录", "提示"); return; }
            if (string.IsNullOrEmpty(selectedHistory.Output) || !File.Exists(selectedHistory.Output))
            {
                MessageBox.Show(this, "这一条没有成片（失败/取消），或者成片已经不在原路径了。", "提示");
                return;
            }
            try { Process.Start(selectedHistory.Output); }
            catch (Exception ex) { MessageBox.Show(this, "打不开成片：" + ex.Message, "提示"); }
        }

        void OpenHistoryFolder()
        {
            if (selectedHistory == null) { MessageBox.Show(this, "先选一条记录", "提示"); return; }
            if (string.IsNullOrEmpty(selectedHistory.Output) || !File.Exists(selectedHistory.Output))
            {
                MessageBox.Show(this, "这一条没有成片。", "提示");
                return;
            }
            try { Process.Start("explorer.exe", "/select,\"" + selectedHistory.Output + "\""); }
            catch (Exception ex) { MessageBox.Show(this, "打不开文件夹：" + ex.Message, "提示"); }
        }

        void StarSelectedHistory()
        {
            if (selectedHistory == null) return;
            selectedHistory.Star = !selectedHistory.Star;
            SaveHistory();
            RefreshHistoryList();
        }

        void DeleteSelectedHistory()
        {
            if (selectedHistory == null) return;
            HistoryEntry h = selectedHistory;
            string outFile = h.Output;
            bool hasFile = !string.IsNullOrEmpty(outFile) && File.Exists(outFile);
            string msg = hasFile
                ? "删除这条生成记录？\r\n\r\n是：删除记录，并把成片移到 output 的 .trash（可恢复）\r\n否：只删除记录，成片文件保留\r\n取消：不删"
                : "删除这条生成记录？（没有成片文件）";
            DialogResult dr = hasFile
                ? MessageBox.Show(this, msg, "删除记录", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question)
                : MessageBox.Show(this, msg, "删除记录", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            if (dr == DialogResult.Cancel) return;
            if (!hasFile && dr != DialogResult.OK) return;
            if (hasFile && dr == DialogResult.Yes)
            {
                GalleryItem gi = new GalleryItem();
                gi.Path = outFile;
                string err;
                string moved = OutputGallery.MoveToTrash(gi, out err);
                if (moved.Length == 0) Log("成片移入 .trash 失败：" + err);
            }
            for (int i = historyEntries.Count - 1; i >= 0; i--)
                if (historyEntries[i] == h) historyEntries.RemoveAt(i);
            selectedHistory = null;
            SaveHistory();
            RefreshHistoryList();
        }

        /// <summary>开发/截图验证用：模拟一次成功任务走 Finish → RecordHistory 的完整落盘路径。</summary>
        public string DiagSeedHistory(string outputFile)
        {
            RenderJob j = new RenderJob();
            j.Mode = "ref2va";
            j.Prompt = "生成记录自检：一只橘猫在窗台晒太阳";
            j.Width = 832; j.Height = 480; j.Frames = 39; j.Steps = 4; j.Seed = 12345;
            j.Sampler = "lcm"; j.Cfg = 1.0; j.Crf = 16;
            j.Checkpoint = "minimax-h3-ref2va-int4.safetensors";
            j.OutputPath = outputFile ?? "";
            j.RunId = Guid.NewGuid().ToString("N");
            activeJob = j;
            activeJobStart = DateTime.Now.AddSeconds(-12.5);
            Finish(true, "完成 → " + (outputFile ?? ""));
            activeJob = null;
            RefreshHistoryList();
            if (lvHistory != null && lvHistory.Items.Count > 0)
            {
                lvHistory.Items[0].Selected = true;
                ShowHistorySelection();
            }
            return "history_count=" + historyEntries.Count;
        }

        /// <summary>开发/截图验证用：把最新一条生成记录套回界面。</summary>
        public string DiagReuseLatestHistory()
        {
            if (historyEntries.Count == 0) return "no history";
            ReuseHistoryEntry(historyEntries[0]);
            return "reused=" + historyEntries[0].Mode + "|tab=" + CurrentMode();
        }

        /// <summary>开发用：塞一条图片记录，再从「再来一次」真实重跑。</summary>
        public string DiagSeedImageHistory(string outputFile)
        {
            RenderJob j = new RenderJob();
            j.Mode = "image";
            j.Prompt = "再来一次自检：一个红苹果放在木桌上";
            j.Width = 512; j.Height = 512; j.Frames = 1; j.Steps = 2; j.Seed = 77;
            j.Sampler = "lcm"; j.Cfg = 1.0; j.Crf = 16;
            j.Checkpoint = "minimax-h3-image-int4.safetensors";
            j.OutputPath = outputFile ?? "";
            j.RunId = Guid.NewGuid().ToString("N");
            HistoryEntry h = new HistoryEntry();
            h.Id = j.RunId; h.CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            h.Mode = "image"; h.Prompt = j.Prompt; h.Status = "done"; h.Output = outputFile ?? "";
            h.Seconds = 1.0; h.Star = false; h.Job = CloneJob(j);
            historyEntries.Insert(0, h);
            SaveHistory();
            RefreshHistoryList();
            return "seeded=" + h.Id + "|count=" + historyEntries.Count;
        }

        public string DiagReplayImageTest()
        {
            if (historyEntries.Count == 0) return "no history";
            selectedHistory = historyEntries[0];
            ReplaySelectedHistory();
            return "replay_started|worker=" + (worker != null);
        }

        public bool WaitForWorkerForTest(int timeoutMs)
        {
            DateTime end = DateTime.Now.AddMilliseconds(timeoutMs);
            while (worker != null && worker.IsAlive && DateTime.Now < end)
            {
                Application.DoEvents();
                Thread.Sleep(150);
            }
            Application.DoEvents();
            return worker == null || !worker.IsAlive;
        }

        public string DiagHistorySummary()
        {
            if (historyEntries.Count == 0) return "history=0";
            HistoryEntry h = historyEntries[0];
            return "history=" + historyEntries.Count + "|id=" + h.Id + "|mode=" + h.Mode
                + "|status=" + h.Status + "|seed=" + (h.Job == null ? -999 : h.Job.Seed)
                + "|checkpoint=" + (h.Job == null ? "" : h.Job.Checkpoint)
                + "|out=" + h.Output;
        }

        /// <summary>某条记录里的素材/文件是否还能找到；缺的列出来提醒，但不阻止套参数。</summary>
        static void CollectMissingAssets(RenderJob j, List<string> missing)
        {
            if (j == null || missing == null) return;
            List<string> all = new List<string>();
            all.AddRange(j.Refs); all.AddRange(j.RefVideos); all.AddRange(j.RefAudios);
            all.AddRange(j.VigRefs);
            if (!string.IsNullOrEmpty(j.FirstFrame)) all.Add(j.FirstFrame);
            if (!string.IsNullOrEmpty(j.LastFrame)) all.Add(j.LastFrame);
            if (!string.IsNullOrEmpty(j.VigSrc)) all.Add(j.VigSrc);
            if (!string.IsNullOrEmpty(j.CanvasPath)) all.Add(j.CanvasPath);
            if (!string.IsNullOrEmpty(j.MaskSpec))
            {
                string suffix;
                all.Add(Core.SplitMaskSpec(j.MaskSpec, out suffix));
            }
            if (!string.IsNullOrEmpty(j.Control)) all.Add(j.Control);
            if (j.Shots != null)
                foreach (Shot s in j.Shots)
                {
                    if (s == null) continue;
                    all.AddRange(s.Refs);
                    if (!string.IsNullOrEmpty(s.FirstFrame)) all.Add(s.FirstFrame);
                }
            foreach (string f in all)
                if (!string.IsNullOrEmpty(f) && !File.Exists(f) && !missing.Contains(f)) missing.Add(f);
        }

        void ReuseSelectedHistory()
        {
            if (selectedHistory == null) { MessageBox.Show(this, "先选一条记录", "提示"); return; }
            ReuseHistoryEntry(selectedHistory);
        }

        void ReuseHistoryEntry(HistoryEntry h)
        {
            if (h == null || h.Job == null) return;
            RenderJob j = h.Job;
            if (j.Mode == "magi2") { ReuseMagi2History(j); return; }
            string mode = j.Mode;
            bool shown = SelectTab(mode);
            if (!shown)
            {
                if (mode == "inpaint" || mode == "board")
                {
                    shown = SelectTab("image");
                    if (shown) Log("原来的「" + HistoryModeLabel(mode) + "」页当前不可用，参数先套到「AI 生图」页；参考素材/画布需重新选。");
                }
            }
            if (!shown) { MessageBox.Show(this, "找不到适合的生成页来套用这条参数。", "提示"); return; }
            SyncMode();
            string useMode = CurrentMode();
            TextBox pb = PromptBoxForMode(useMode);
            if (pb != null) pb.Text = j.Prompt ?? "";
            SetNegPrompt(j.NegPrompt ?? "");

            if (j.Width > 0) SetNum(numW, j.Width);
            if (j.Height > 0) SetNum(numH, j.Height);
            if (useMode == "fl2va") txtFirst.Text = j.FirstFrame ?? "";
            if (useMode == "fl2va") txtLast.Text = j.LastFrame ?? "";
            if (j.Frames > 0 && numSec != null) SetNum(numSec, Core.FramesToSeconds(j.Frames));
            SetNum(numSteps, j.Steps);
            SetNum(numSeed, j.Seed);
            SetNum(numCfg, j.Cfg);
            SetNum(numCrf, j.Crf);
            if (cboSampler != null)
            {
                string smp = (j.Sampler ?? "").ToLowerInvariant();
                cboSampler.SelectedIndex = smp == "euler" ? 1 : (smp == "piflow" ? 2 : 0);
            }
            if (useMode == "image" || useMode == "inpaint")
            {
                if (rbImgEdit != null && rbT2I != null)
                {
                    bool edit = j.Refs != null && j.Refs.Count > 0;
                    rbT2I.Checked = !edit;
                    rbImgEdit.Checked = edit;
                    SyncImgMode();
                }
            }

            List<string> missing = new List<string>();
            if (useMode == "ref2va")
            {
                FillListFromHistory(lstRefs, j.Refs, missing);
                FillListFromHistory(lstRefVideos, j.RefVideos, missing);
                FillListFromHistory(lstRefAudios, j.RefAudios, missing);
                RefreshRefHint();
                if (cboRefMod != null)
                {
                    string rm = "";
                    foreach (string o in j.Options)
                        if (o != null && o.StartsWith("refmod=", StringComparison.OrdinalIgnoreCase))
                        {
                            rm = o.Substring(7);
                            int c = rm.LastIndexOf(':');
                            if (c > 0) { string str = rm.Substring(c + 1); rm = rm.Substring(0, c); double d; if (double.TryParse(str, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d)) SetNum(numRefModStrength, d); }
                            break;
                        }
                    if (rm.Length > 0) SelectByText(cboRefMod, rm); else cboRefMod.SelectedIndex = 0;
                }
            }
            else if (useMode == "image")
            {
                FillListFromHistory(lstImgRefs, j.Refs, missing);
                SyncImgMode();
            }
            else if (useMode == "viggle")
            {
                txtVigSrc.Text = j.VigSrc ?? "";
                FillListFromHistory(lstVigRefs, j.VigRefs, missing);
                txtVigPins.Text = j.VigPins ?? "";
                if (rbVigEdit != null && rbVigSwap != null)
                {
                    rbVigEdit.Checked = j.VigEdit;
                    rbVigSwap.Checked = !j.VigEdit;
                }
                RefreshVigSrcInfo(false);
            }
            else if (useMode == "board")
            {
                shots.Clear();
                if (j.Shots != null)
                    foreach (Shot s in j.Shots)
                    {
                        Shot c = new Shot();
                        c.Prompt = s.Prompt; c.Frames = s.Frames; c.FirstFrame = s.FirstFrame;
                        c.Refs = new List<string>(s.Refs);
                        c.RefMod = s.RefMod; c.RefModStrength = s.RefModStrength; c.Chain = s.Chain;
                        shots.Add(c);
                    }
                RefreshShotList();
                if (chkNativeShots != null) chkNativeShots.Checked = j.NativeShots;
            }
            else if (useMode == "inpaint")
            {
                txtCanvas.Text = j.CanvasPath ?? "";
                if (j.MaskSpec != null && j.MaskSpec.Length > 0)
                {
                    string suffix;
                    txtMask.Text = Core.SplitMaskSpec(j.MaskSpec, out suffix) + suffix;
                }
                else txtMask.Text = "";
                SetNum(numDenoise, j.Denoise);
                if (chkFaceFix != null) chkFaceFix.Checked = j.FaceFix;
                if (chkDiffDiff != null) chkDiffDiff.Checked = j.DiffDiffusion;
            }

            // 权重 / LoRA
            if (cboCkpt != null && !string.IsNullOrEmpty(j.Checkpoint) && cboCkpt.Items.Contains(j.Checkpoint))
                cboCkpt.SelectedItem = j.Checkpoint;
            if (cboLora != null)
            {
                extraLoras.Clear();
                bool firstDone = false;
                cboLora.SelectedIndex = 0;
                if (j.Loras != null)
                    foreach (LoraPick p in j.Loras)
                    {
                        if (p == null || string.IsNullOrEmpty(p.Name)) continue;
                        if (!firstDone && SelectByText(cboLora, p.Name)) { firstDone = true; continue; }
                        extraLoras.Add(new LoraPick(p.Name, p.Strength));
                    }
                RefreshLoraHint();
            }
            if (cboTextEnc != null)
            {
                if (string.IsNullOrEmpty(j.TextEncoder)) cboTextEnc.SelectedIndex = 0;
                else if (cboTextEnc.Items.Contains(j.TextEncoder)) cboTextEnc.SelectedItem = j.TextEncoder;
            }
            if (cboPlatoKey != null)
            {
                if (string.IsNullOrEmpty(j.PlatoKey)) cboPlatoKey.SelectedIndex = 0;
                else if (cboPlatoKey.Items.Contains(j.PlatoKey)) cboPlatoKey.SelectedItem = j.PlatoKey;
            }

            // 控制 / 高级
            SetNum(numVram, ParseMb(j.VramBudget));
            if (cboRefCache != null)
            {
                string rc = j.RefCache ?? "";
                cboRefCache.SelectedIndex = rc.Length == 0 ? 0 : (rc == "auto" ? 1 : (rc == "dna" ? 2 : 3));
            }
            if (chkWide != null) chkWide.Checked = j.Wide;
            SetNum(numWinFrames, j.WinFrames > 0 ? j.WinFrames : (int)numWinFrames.Value);
            SetNum(numWinOverlap, j.WinOverlap > 0 ? j.WinOverlap : (int)numWinOverlap.Value);
            if (cboWinBlend != null) SelectByText(cboWinBlend, string.IsNullOrEmpty(j.WinBlend) ? "auto" : j.WinBlend);
            if (cboTextEnc != null) { }
            if (numGpuLimit != null) SetNum(numGpuLimit, j.GpuLimit);
            if (chkSwigluOff != null) chkSwigluOff.Checked = j.SwigluOff;
            if (cboSparkReblock != null) { if (string.IsNullOrEmpty(j.SparkReblock)) cboSparkReblock.SelectedIndex = 0; else SelectByText(cboSparkReblock, j.SparkReblock); }
            if (cboStepCache != null) { if (string.IsNullOrEmpty(j.StepCache)) cboStepCache.SelectedIndex = 0; else SelectByText(cboStepCache, j.StepCache); }
            if (numStepThresh != null) SetNum(numStepThresh, j.StepCacheThresh);
            if (cboRefScale != null) { string rs = j.RefScale ?? ""; cboRefScale.SelectedIndex = rs == "match" ? 1 : (rs == "max" ? 2 : 0); }
            if (chkPromptOnly != null) chkPromptOnly.Checked = j.PromptOnlyRefs;
            if (txtPins != null) txtPins.Text = j.Pins ?? "";
            if (txtAudioWin != null) txtAudioWin.Text = j.AudioWindow ?? "";
            if (cboPixFmt != null) cboPixFmt.SelectedIndex = (j.PixFmt == "yuv444p") ? 1 : 0;
            if (txtNameTemplate != null) txtNameTemplate.Text = j.NameTemplate ?? "";
            if (cboSpectral != null) { string sp = j.Spectral ?? ""; cboSpectral.SelectedIndex = sp == "on" ? 1 : (sp == "speed" ? 2 : 0); }
            if (cboVideoCodec != null) { string vc = j.VideoCodec ?? ""; cboVideoCodec.SelectedIndex = vc == "h264_nvenc" ? 1 : (vc == "auto" ? 2 : 0); }
            if (numIdleUnload != null) SetNum(numIdleUnload, j.IdleUnloadSeconds);
            if (chkStartFree != null) chkStartFree.Checked = j.StartFree;
            if (chkPreview != null) chkPreview.Checked = j.Preview;
            if (chkCtrlOn != null) chkCtrlOn.Checked = !string.IsNullOrEmpty(j.ControlNet);
            if (cboControlModel != null && !string.IsNullOrEmpty(j.ControlNet)) SelectByText(cboControlModel, j.ControlNet);
            if (txtControlPath != null) txtControlPath.Text = j.Control ?? "";
            if (numCtrlStrength != null) SetNum(numCtrlStrength, j.ControlStrength);
            if (numCtrlStart != null) SetNum(numCtrlStart, j.ControlStart);
            if (numCtrlEnd != null) SetNum(numCtrlEnd, j.ControlEnd);

            RefreshLoraHint();
            RefreshRefHint();
            UpdateSizeLabel();
            RefreshFps();
            RefreshAdvancedInfo();
            string extra = missing.Count > 0 ? "；有 " + missing.Count + " 个素材文件找不到：" + string.Join("、", missing.GetRange(0, Math.Min(3, missing.Count)).ToArray()) : "";
            Log("已复用生成记录参数（" + HistoryModeLabel(j.Mode) + "）" + extra);
        }

        static int ParseMb(string vram)
        {
            if (string.IsNullOrEmpty(vram)) return 0;
            string digits = "";
            foreach (char c in vram) if (c >= '0' && c <= '9') digits += c; else break;
            int n;
            return int.TryParse(digits, out n) ? n : 0;
        }

        static void FillListFromHistory(ListBox lb, List<string> src, List<string> missing)
        {
            if (lb == null) return;
            lb.Items.Clear();
            if (src == null) return;
            foreach (string f in src)
            {
                if (string.IsNullOrEmpty(f)) continue;
                if (File.Exists(f)) lb.Items.Add(f);
                else if (missing != null && !missing.Contains(f)) missing.Add(f);
            }
        }

        void ReplaySelectedHistory()
        {
            if (selectedHistory == null) { MessageBox.Show(this, "先选一条记录", "提示"); return; }
            ReplayHistoryEntry(selectedHistory, "历史重跑");
        }

        /// <summary>按一条生成记录的完整参数重新开跑（素材库「再次生成」也走这里）。</summary>
        void ReplayHistoryEntry(HistoryEntry h, string label)
        {
            if (h == null || h.Job == null) return;
            if (worker != null && worker.IsAlive)
            {
                MessageBox.Show(this, "现在有任务在跑，等它跑完再点「再次生成」。", "提示");
                return;
            }
            RenderJob job = CloneJob(h.Job);
            job.RunId = Guid.NewGuid().ToString("N");
            job.Seed = job.Seed >= 0 ? job.Seed + 1 : -1;
            if (job.Mode == "magi2" && job.Magi2RefineOnly)
            {
                // 这条是「只精修上次原片」的记录：回到第二步重跑，不当普通生成（否则会按快照里的尺寸
                // 重新生成一段新原片，和用户点「再来一次」的意思完全不符）。
                // 种子也不动——第二步要和原片用同一个种子，改了就不是同一条精修了。
                job.Seed = h.Job.Seed;
                if (string.IsNullOrEmpty(job.Magi2Exe)) job.Magi2Exe = (txtMagiExe.Text ?? "").Trim();
                if (string.IsNullOrEmpty(job.Magi2Root)) job.Magi2Root = (txtMagiRoot.Text ?? "").Trim();
                StartMagi2Job(job);     // RunMagi2Job 看到 Magi2RefineOnly 会走第二步
                return;
            }
            if (job.Mode == "magi2")
            {
                // MAGI-2 走自己的 tela.exe，不碰 H3 那套模型目录/权重预检
                if (string.IsNullOrEmpty(job.Magi2Exe)) job.Magi2Exe = (txtMagiExe.Text ?? "").Trim();
                if (string.IsNullOrEmpty(job.Magi2Root)) job.Magi2Root = (txtMagiRoot.Text ?? "").Trim();
                job.OutputPath = Core.UniquePath(Path.Combine(AppInfo.AppDir, "output",
                    "magi2_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".mp4"));
                StartMagi2Job(job);
                return;
            }
            string exe = txtTela.Text.Trim();
            if (!File.Exists(exe)) { MessageBox.Show(this, "找不到 tela.exe，请先选程序", "提示"); return; }
            string md = txtModels.Text.Trim();
            if (!Directory.Exists(Path.Combine(md, "diffusion_models"))) { MessageBox.Show(this, "模型目录不对：缺 diffusion_models", "提示"); return; }
            string ext = (job.Mode == "image" || job.Mode == "inpaint") ? ".png" : ".mp4";
            job.OutputPath = Core.UniquePath(Core.MakeDefaultOutput(job.Mode, ext));
            if (string.IsNullOrEmpty(job.Checkpoint)) job.Checkpoint = CurrentCheckpointForMode();

            queueStop = false;
            cancelRequested = false;
            suppressFinish = true;
            BeginRunLog();
            btnStart.Enabled = false;
            btnCancel.Enabled = true;
            bar.Style = ProgressBarStyle.Marquee;
            bar.Value = 0;
            bar.MarqueeAnimationSpeed = 30;
            lblStatus.Text = "准备中…";
            runStart = DateTime.Now;
            warnedLowMem = false;
            lastJobOk = false;
            worker = new Thread(delegate ()
            {
                try { RunWorker(exe, md, job.Checkpoint, job); }
                catch (Exception ex) { Log("历史重跑异常：" + ex.Message); }
                finally
                {
                    suppressFinish = false;
                    Finish(lastJobOk, (label ?? "历史重跑") + "：" + (lastJobOk ? "完成" : "失败"));
                }
            });
            worker.IsBackground = true;
            worker.Start();
        }
    }
}
