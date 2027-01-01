// StudioAssetsPage.cs - 素材库页 + 从素材库选素材的弹窗
// 参考图/视频/音频导入后复制到 data\assets\files，按 SHA-256 去重；删除进 .trash 可恢复。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Drawing.Imaging;

namespace TelaStudio
{
    /// <summary>只读选择素材库条目的弹窗（Details 列表，支持按类型过滤）。</summary>
    public class AssetPickerForm : Form
    {
        readonly DarkListView list;
        readonly List<AssetItem> items = new List<AssetItem>();
        string chosen = "";

        public string Chosen { get { return chosen; } }

        public AssetPickerForm(string title, List<AssetItem> source, string kindFilter)
        {
            Text = title ?? "从素材库选";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(660, 430);
            BackColor = Color.FromArgb(16, 21, 26);
            Font = new Font("Microsoft YaHei UI", 9f);

            Label t = new Label();
            t.Text = "点一条素材，再点「选用」；也可以双击。素材库在左侧「素材库」页管理。";
            t.ForeColor = Color.FromArgb(205, 215, 220);
            t.SetBounds(12, 10, 636, 20);
            Controls.Add(t);

            list = new DarkListView();
            list.SetBounds(12, 36, 636, 330);
            list.View = View.Details;
            list.FullRowSelect = true;
            list.HideSelection = false;
            list.MultiSelect = false;
            list.GridLines = false;
            list.Columns.Add("名称", 280, HorizontalAlignment.Left);
            list.Columns.Add("类型", 70, HorizontalAlignment.Left);
            list.Columns.Add("大小", 90, HorizontalAlignment.Left);
            list.Columns.Add("导入时间", 170, HorizontalAlignment.Left);
            list.DoubleClick += delegate { Accept(); };
            list.SelectedIndexChanged += delegate { };
            Controls.Add(list);
            DarkScroll.Apply(list);

            Button ok = new Button();
            ok.Text = "选用";
            ok.SetBounds(464, 380, 84, 30);
            ok.Click += delegate { Accept(); };
            Controls.Add(ok);
            Button cancel = new Button();
            cancel.Text = "取消";
            cancel.SetBounds(556, 380, 84, 30);
            cancel.DialogResult = DialogResult.Cancel;
            Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;

            if (source != null)
            {
                foreach (AssetItem it in source)
                {
                    if (it == null || it.Trashed) continue;
                    if (!string.IsNullOrEmpty(kindFilter) && kindFilter != "media" && it.Kind != kindFilter) continue;
                    if (string.IsNullOrEmpty(it.Path) || !File.Exists(it.Path)) continue;
                    items.Add(it);
                    ListViewItem lvi = new ListViewItem((it.IsOutput ? "输出 · " : "") + (it.Name ?? Path.GetFileName(it.Path)));
                    lvi.SubItems.Add(it.IsOutput ? "项目输出" : it.Kind);
                    lvi.SubItems.Add(FormatSize(it.Bytes));
                    lvi.SubItems.Add(it.Created ?? "");
                    lvi.Tag = it;
                    list.Items.Add(lvi);
                }
            }
            if (list.Items.Count > 0) list.Items[0].Selected = true;
            Theme.Apply(this);
            BackColor = Color.FromArgb(16, 21, 26);
        }

        void Accept()
        {
            if (list.SelectedItems.Count == 0) return;
            AssetItem it = list.SelectedItems[0].Tag as AssetItem;
            if (it == null) return;
            chosen = it.Path;
            DialogResult = DialogResult.OK;
            Close();
        }

        static string FormatSize(long bytes)
        {
            if (bytes >= 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024.0 / 1024.0).ToString("0.00") + " GB";
            if (bytes >= 1024L * 1024) return (bytes / 1024.0 / 1024.0).ToString("0.0") + " MB";
            if (bytes >= 1024) return (bytes / 1024.0).ToString("0") + " KB";
            return bytes + " B";
        }
    }

    public partial class MainForm
    {
        TabPage tabAssets;
        DarkListView lvAssets;
        ImageList assetImages;
        Label lblAssetInfo, lblAssetCount, lblAssetLoading;
        CheckBox chkAssetTrash;
        Button btnAssetImport, btnAssetOpen, btnAssetDir, btnAssetMoveTrash, btnAssetRestore, btnAssetDeleteForever, btnAssetCopyToLib;
        readonly List<AssetItem> assetItems = new List<AssetItem>();
        volatile bool assetLoading;

        void BuildAssetsTab()
        {
            tabAssets = new SmokeTabPage("素材库");
            tabAssets.BackColor = Color.White;
            tabs.TabPages.Add(tabAssets);

            Label t = new Label();
            t.Text = "素材库：默认显示 output 里的项目图片/视频；导入或「复制到素材库」的素材存 data\\assets，自动去重。";
            t.SetBounds(12, 6, 996, 20);
            tabAssets.Controls.Add(t);

            assetImages = new ImageList();
            assetImages.ImageSize = new Size(96, 96);
            assetImages.ColorDepth = ColorDepth.Depth24Bit;

            lvAssets = new DarkListView();
            lvAssets.SetBounds(12, 26, 996, 208);
            lvAssets.View = View.LargeIcon;
            lvAssets.LargeImageList = assetImages;
            lvAssets.HideSelection = false;
            lvAssets.MultiSelect = false;
            lvAssets.ShowItemToolTips = true;
            lvAssets.SelectedIndexChanged += delegate { ShowAssetInfo(); };
            lvAssets.DoubleClick += delegate { OpenSelectedAsset(); };
            tabAssets.Controls.Add(lvAssets);
            DarkScroll.Apply(lvAssets);

            lblAssetLoading = new Label();
            lblAssetLoading.SetBounds(12, 26, 996, 208);
            lblAssetLoading.BackColor = Color.FromArgb(14, 22, 26);
            lblAssetLoading.ForeColor = Color.FromArgb(150, 180, 180);
            lblAssetLoading.TextAlign = ContentAlignment.MiddleCenter;
            lblAssetLoading.Text = "正在加载素材缩略图…";
            lblAssetLoading.Visible = false;
            tabAssets.Controls.Add(lblAssetLoading);
            lblAssetLoading.BringToFront();

            lblAssetInfo = new Label();
            lblAssetInfo.SetBounds(12, 238, 996, 48);
            lblAssetInfo.ForeColor = Color.FromArgb(55, 75, 80);
            lblAssetInfo.Text = "（选中一个素材查看详情）";
            lblAssetInfo.AutoEllipsis = true;
            tabAssets.Controls.Add(lblAssetInfo);

            btnAssetImport = new Button();
            btnAssetImport.Text = "导入素材…";
            btnAssetImport.SetBounds(12, 288, 96, 28);
            btnAssetImport.Click += delegate { PickAssetsToImport(); };
            tabAssets.Controls.Add(btnAssetImport);

            Button bRef = new Button(); bRef.Text = "刷新"; bRef.SetBounds(114, 288, 56, 28);
            bRef.Click += delegate { LoadAssetsAsync(); };
            tabAssets.Controls.Add(bRef);

            btnAssetOpen = new Button(); btnAssetOpen.Text = "打开"; btnAssetOpen.SetBounds(176, 288, 56, 28);
            btnAssetOpen.Click += delegate { OpenSelectedAsset(); };
            tabAssets.Controls.Add(btnAssetOpen);

            btnAssetDir = new Button(); btnAssetDir.Text = "所在文件夹"; btnAssetDir.SetBounds(238, 288, 90, 28);
            btnAssetDir.Click += delegate { OpenAssetFolder(); };
            tabAssets.Controls.Add(btnAssetDir);

            btnAssetMoveTrash = new Button();
            btnAssetMoveTrash.Text = "移入回收站";
            btnAssetMoveTrash.SetBounds(334, 288, 94, 28);
            btnAssetMoveTrash.Click += delegate { MoveSelectedAssetToTrash(); };
            tabAssets.Controls.Add(btnAssetMoveTrash);

            btnAssetRestore = new Button();
            btnAssetRestore.Text = "再次生成";
            btnAssetRestore.SetBounds(434, 288, 76, 28);
            btnAssetRestore.Click += delegate { RestoreOrReplaySelected(); };
            tabAssets.Controls.Add(btnAssetRestore);

            btnAssetDeleteForever = new Button();
            btnAssetDeleteForever.Text = "永久删除";
            btnAssetDeleteForever.SetBounds(516, 288, 76, 28);
            btnAssetDeleteForever.Click += delegate { DeleteSelectedAssetForever(); };
            tabAssets.Controls.Add(btnAssetDeleteForever);

            btnAssetCopyToLib = new Button();
            btnAssetCopyToLib.Text = "复制到素材库";
            btnAssetCopyToLib.SetBounds(598, 288, 102, 28);
            btnAssetCopyToLib.Click += delegate { CopySelectedAssetToLibrary(); };
            tabAssets.Controls.Add(btnAssetCopyToLib);

            chkAssetTrash = new CheckBox();
            chkAssetTrash.Text = "显示回收站";
            chkAssetTrash.SetBounds(706, 290, 105, 24);
            chkAssetTrash.CheckedChanged += delegate
            {
                if (btnAssetRestore != null) btnAssetRestore.Text = chkAssetTrash.Checked ? "恢复" : "再次生成";
                LoadAssetsAsync();
            };
            tabAssets.Controls.Add(chkAssetTrash);

            lblAssetCount = new Label();
            lblAssetCount.SetBounds(816, 292, 180, 20);
            lblAssetCount.ForeColor = Color.Gray;
            lblAssetCount.AutoEllipsis = true;
            tabAssets.Controls.Add(lblAssetCount);

            Label hint = new Label();
            hint.ForeColor = Color.Gray;
            hint.SetBounds(12, 322, 996, 28);
            hint.AutoEllipsis = true;
            hint.Text = "项目输出点「移入回收站」删除，勾选「显示回收站」可恢复/永久删除；复制到素材库后才占一份 data\\assets 空间。";
            tabAssets.Controls.Add(hint);
            UpdateAssetButtons();
        }

        /// <summary>图片缩略图直接走 GDI+（不依赖 ffmpeg）；视频仍用 ffmpeg 抽帧。</summary>
        static string MakeImageThumbFile(string src, string cacheDir, string prefix, int maxSide)
        {
            try
            {
                if (string.IsNullOrEmpty(src) || !File.Exists(src)) return "";
                Directory.CreateDirectory(cacheDir);
                string key;
                using (SHA1 sha = SHA1.Create())
                {
                    byte[] h = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(src).ToLowerInvariant()));
                    StringBuilder sb = new StringBuilder(h.Length * 2);
                    foreach (byte b in h) sb.Append(b.ToString("x2"));
                    key = sb.ToString();
                }
                string outPath = Path.Combine(cacheDir, prefix + "_" + key + ".jpg");
                try
                {
                    if (File.Exists(outPath) && File.GetLastWriteTimeUtc(outPath) >= File.GetLastWriteTimeUtc(src)) return outPath;
                }
                catch { }
                using (Image im = Image.FromFile(src))
                {
                    int w = im.Width, h = im.Height;
                    if (w < 1 || h < 1) return "";
                    float s = Math.Min((float)maxSide / w, (float)maxSide / h);
                    if (s > 1f) s = 1f;
                    int tw = Math.Max(1, (int)Math.Round(w * s));
                    int th = Math.Max(1, (int)Math.Round(h * s));
                    using (Bitmap bmp = new Bitmap(tw, th))
                    {
                        using (Graphics g = Graphics.FromImage(bmp))
                        {
                            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                            g.DrawImage(im, 0, 0, tw, th);
                        }
                        bmp.Save(outPath, ImageFormat.Jpeg);
                    }
                }
                return outPath;
            }
            catch { return ""; }
        }

        static string HashKey(string s)
        {
            using (SHA1 sha = SHA1.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(s ?? ""));
                StringBuilder sb = new StringBuilder(h.Length * 2);
                foreach (byte b in h) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>把任意图片按比例缩放并居中放进固定 w×h 的深色画布，素材库网格里统一大小、不拉伸。</summary>
        static string MakeTileFile(string src, string cacheDir, string prefix, int w, int h)
        {
            try
            {
                if (string.IsNullOrEmpty(src) || !File.Exists(src)) return "";
                Directory.CreateDirectory(cacheDir);
                string outPath = Path.Combine(cacheDir, prefix + "_" + HashKey(Path.GetFullPath(src).ToLowerInvariant()) + ".jpg");
                try
                {
                    if (File.Exists(outPath) && File.GetLastWriteTimeUtc(outPath) >= File.GetLastWriteTimeUtc(src)) return outPath;
                }
                catch { }
                using (Image im = Image.FromFile(src))
                using (Bitmap bmp = new Bitmap(w, h))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.FromArgb(10, 16, 20));
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                        float s = Math.Min((float)w / im.Width, (float)h / im.Height);
                        int tw = Math.Max(1, (int)Math.Round(im.Width * s));
                        int th = Math.Max(1, (int)Math.Round(im.Height * s));
                        g.DrawImage(im, (w - tw) / 2, (h - th) / 2, tw, th);
                    }
                    bmp.Save(outPath, ImageFormat.Jpeg);
                }
                return outPath;
            }
            catch { return ""; }
        }

        static string MakePlaceholderTile(string cacheDir, string key, string text, int w, int h)
        {
            try
            {
                Directory.CreateDirectory(cacheDir);
                string outPath = Path.Combine(cacheDir, "ph_" + HashKey(key ?? text) + ".jpg");
                if (File.Exists(outPath)) return outPath;
                using (Bitmap bmp = new Bitmap(w, h))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.FromArgb(14, 22, 26));
                        using (Font f = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold))
                            TextRenderer.DrawText(g, text ?? "文件", f, new Rectangle(0, 0, w, h), Color.FromArgb(130, 160, 160),
                                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                    }
                    bmp.Save(outPath, ImageFormat.Jpeg);
                }
                return outPath;
            }
            catch { return ""; }
        }

        static string AssetSizeText(long bytes)
        {
            if (bytes >= 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024.0 / 1024.0).ToString("0.00") + " GB";
            if (bytes >= 1024L * 1024) return (bytes / 1024.0 / 1024.0).ToString("0.0") + " MB";
            if (bytes >= 1024) return (bytes / 1024.0).ToString("0") + " KB";
            return bytes + " B";
        }

        string OutputDir()
        {
            return Path.Combine(AppInfo.AppDir, "output");
        }

        static string NormPathKey(string p)
        {
            try { return Path.GetFullPath(p ?? "").ToLowerInvariant(); }
            catch { return (p ?? "").ToLowerInvariant(); }
        }

        /// <summary>
        /// 素材库页/选择器的显示列表：素材库条目 + output 里的项目图片/视频。
        /// 项目输出默认只读显示、不复制；已经「复制到素材库」的那一份（SourcePath 对上）不再重复显示。
        /// trash=true 时只列素材库回收站，不含项目输出。
        /// </summary>
        List<AssetItem> BuildAssetList(bool trash, out string err)
        {
            err = "";
            List<AssetItem> all = AssetLibrary.Load(AssetLibrary.DefaultRoot, out err);
            List<AssetItem> result = new List<AssetItem>();
            Dictionary<string, bool> importedBySource = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> importedByNameSize = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AssetItem a in all)
            {
                if (a == null) continue;
                if (!a.Trashed)
                {
                    if (!string.IsNullOrEmpty(a.SourcePath))
                        importedBySource[NormPathKey(a.SourcePath)] = true;
                    // 兼容 0.7.1 的旧索引（没有 SourcePath）：同名同大小视为同一份输出，避免重复显示
                    if (!string.IsNullOrEmpty(a.Name))
                        importedByNameSize.Add(a.Name + "|" + a.Bytes);
                }
                if (a.Trashed != trash) continue;
                if (string.IsNullOrEmpty(a.Path) || !File.Exists(a.Path)) continue;
                a.IsOutput = false;
                result.Add(a);
            }
            if (!trash && Directory.Exists(OutputDir()))
            {
                string oerr;
                List<GalleryItem> outs = OutputGallery.Scan(OutputDir(), out oerr);
                if (oerr.Length > 0) err = err.Length == 0 ? oerr : (err + "；" + oerr);
                // MCP 生成的成片单独落在 output\mcp，也属于本项目输出
                string mcpOut = Path.Combine(OutputDir(), "mcp");
                if (Directory.Exists(mcpOut))
                {
                    string merr;
                    List<GalleryItem> mouts = OutputGallery.Scan(mcpOut, out merr);
                    if (merr.Length > 0) err = err.Length == 0 ? merr : (err + "；" + merr);
                    outs.AddRange(mouts);
                }
                foreach (GalleryItem g in outs)
                {
                    if (g == null || string.IsNullOrEmpty(g.Path) || !File.Exists(g.Path)) continue;
                    string key = NormPathKey(g.Path);
                    if (importedBySource.ContainsKey(key)) continue;
                    if (importedByNameSize.Contains(g.Name + "|" + g.Bytes)) continue;
                    AssetItem oi = new AssetItem();
                    oi.Id = "out:" + key;
                    oi.Name = g.Name;
                    oi.Path = g.Path;
                    oi.Kind = g.Kind;
                    oi.Bytes = g.Bytes;
                    oi.Created = g.Modified.ToString("yyyy-MM-dd HH:mm:ss");
                    oi.Sha256 = "";
                    oi.IsOutput = true;
                    result.Add(oi);
                }
            }
            else if (trash && Directory.Exists(OutputDir()))
            {
                // 项目输出的回收站：output\.trash、output\yyyyMMdd\.trash、output\mcp\.trash
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string root = OutputDir();
                AddOutputTrashDir(Path.Combine(root, ".trash"), result, seen);
                try
                {
                    foreach (string sub in Directory.GetDirectories(root))
                    {
                        string name = Path.GetFileName(sub);
                        if (IsDateDirName(name)) AddOutputTrashDir(Path.Combine(sub, ".trash"), result, seen);
                    }
                }
                catch { }
                AddOutputTrashDir(Path.Combine(root, "mcp", ".trash"), result, seen);
            }
            result.Sort(delegate(AssetItem a, AssetItem b)
            {
                int c = string.CompareOrdinal(b.Created ?? "", a.Created ?? "");
                if (c != 0) return c;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            return result;
        }

        static bool IsDateDirName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length != 8) return false;
            for (int i = 0; i < name.Length; i++)
                if (name[i] < '0' || name[i] > '9') return false;
            return true;
        }

        /// <summary>把某个 output 的 .trash 目录里的图片/视频列成「项目输出（回收站）」条目。</summary>
        void AddOutputTrashDir(string trashDir, List<AssetItem> result, HashSet<string> seen)
        {
            if (string.IsNullOrEmpty(trashDir) || !Directory.Exists(trashDir)) return;
            try
            {
                foreach (string f in Directory.GetFiles(trashDir))
                {
                    string key = NormPathKey(f);
                    if (seen.Contains(key)) continue;
                    string kind = AssetLibrary.KindOf(f);
                    if (kind != "image" && kind != "video") continue;
                    FileInfo fi = new FileInfo(f);
                    if (!fi.Exists) continue;
                    AssetItem oi = new AssetItem();
                    oi.Id = "outtrash:" + key;
                    oi.Name = fi.Name;
                    oi.Path = fi.FullName;
                    oi.Kind = kind;
                    oi.Bytes = fi.Length;
                    oi.Created = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss");
                    oi.Sha256 = "";
                    oi.IsOutput = true;
                    oi.Trashed = true;
                    oi.TrashedAt = oi.Created;
                    seen.Add(key);
                    result.Add(oi);
                }
            }
            catch { }
        }

        void LoadAssetsAsync()
        {
            if (lvAssets == null || assetLoading) return;
            assetLoading = true;
            if (lblAssetLoading != null)
            {
                bool wasEmpty = lvAssets.Items.Count == 0;
                if (wasEmpty)
                {
                    lvAssets.Visible = false;
                    lblAssetLoading.Visible = true;
                    lblAssetLoading.BringToFront();
                }
            }
            bool trash = chkAssetTrash != null && chkAssetTrash.Checked;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<AssetItem> found = new List<AssetItem>();
                Dictionary<string, string> thumbs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                string err = "";
                string cache = Path.Combine(AppInfo.DataDir, "thumbs", "assets");
                string ff = "";
                try { ff = EnvFixer.FindFfmpeg(); } catch { }
                try
                {
                    found = BuildAssetList(trash, out err);
                    foreach (AssetItem it in found)
                    {
                        if (it == null || (it.Kind != "image" && it.Kind != "video")) continue;
                        try
                        {
                            string th = "";
                            if (it.Kind == "image")
                            {
                                th = MakeTileFile(it.Path, cache, "tile", 96, 96);
                            }
                            else if (it.Kind == "video")
                            {
                                GalleryItem gi = new GalleryItem();
                                gi.Path = it.Path;
                                gi.Name = it.Name;
                                gi.Kind = "video";
                                string e2;
                                string raw = OutputGallery.MakeThumb(gi, ff, cache, out e2);
                                if (raw.Length > 0) th = MakeTileFile(raw, cache, "tilev", 96, 96);
                            }
                            if (th.Length == 0)
                                th = MakePlaceholderTile(cache, it.Id, it.Kind == "video" ? "视频" : (it.Kind == "audio" ? "音频" : "图片"), 96, 96);
                            // 缩略图路径不能放进 AssetItem 的索引字段，临时存到旁边
                            if (th.Length > 0)
                            {
                                thumbs[it.Id] = th;
                                ThumbMap.Set(it.Id, th);
                            }
                        }
                        catch { }
                    }
                }
                catch (Exception ex) { err = "读取素材库失败：" + ex.Message; }
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        assetLoading = false;
                        if (lblAssetLoading != null) lblAssetLoading.Visible = false;
                        if (lvAssets != null) lvAssets.Visible = true;
                        assetItems.Clear();
                        assetItems.AddRange(found);
                        lvAssets.BeginUpdate();
                        try
                        {
                            lvAssets.Items.Clear();
                            assetImages.Images.Clear();
                            foreach (AssetItem it in found)
                            {
                                int idx = -1;
                                string th = "";
                                thumbs.TryGetValue(it.Id, out th);
                                if (th == null) th = "";
                                if (th.Length == 0 || !File.Exists(th))
                                {
                                    // 万一后台没生成到：在 UI 线程补一张，绝不留下空白格
                                    try
                                    {
                                        if (it.Kind == "image") th = MakeTileFile(it.Path, cache, "tile", 96, 96);
                                        else if (it.Kind == "video")
                                        {
                                            GalleryItem gi = new GalleryItem();
                                            gi.Path = it.Path; gi.Name = it.Name; gi.Kind = "video";
                                            string e2;
                                            string raw = OutputGallery.MakeThumb(gi, ff, cache, out e2);
                                            if (raw.Length > 0) th = MakeTileFile(raw, cache, "tilev", 96, 96);
                                        }
                                        if (th.Length == 0)
                                            th = MakePlaceholderTile(cache, it.Id, it.Kind == "video" ? "视频" : (it.Kind == "audio" ? "音频" : "图片"), 96, 96);
                                    }
                                    catch { }
                                }
                                if (th.Length > 0 && File.Exists(th))
                                {
                                    try
                                    {
                                        // 用共享读打开再克隆，避免 Image.FromFile 因文件占用失败；失败也要有占位图
                                        using (FileStream fs = new FileStream(th, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                                        using (Image im = Image.FromStream(fs))
                                        using (Bitmap bmp = new Bitmap(im))
                                        {
                                            assetImages.Images.Add(bmp);
                                            idx = assetImages.Images.Count - 1;
                                        }
                                    }
                                    catch
                                    {
                                        try
                                        {
                                            string ph = MakePlaceholderTile(cache, it.Id + "_ph", it.Kind == "video" ? "视频" : (it.Kind == "audio" ? "音频" : "图片"), 96, 96);
                                            if (ph.Length > 0 && File.Exists(ph))
                                            {
                                                using (FileStream fs = new FileStream(ph, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                                                using (Image im = Image.FromStream(fs))
                                                using (Bitmap bmp = new Bitmap(im))
                                                {
                                                    assetImages.Images.Add(bmp);
                                                    idx = assetImages.Images.Count - 1;
                                                }
                                            }
                                        }
                                        catch { }
                                    }
                                }
                                string name = it.Name ?? Path.GetFileName(it.Path);
                                // 网格里只显示画面；文件名放悬停提示和下方详情，避免一堆“输出 · 文件名”文字
                                ListViewItem lvi = new ListViewItem("");
                                lvi.ToolTipText = (it.IsOutput ? "项目输出 · " : "素材库 · ") + name;
                                if (idx >= 0) lvi.ImageIndex = idx;
                                lvi.Tag = it;
                                lvAssets.Items.Add(lvi);
                            }
                        }
                        finally { lvAssets.EndUpdate(); }
                        if (lblAssetCount != null)
                        {
                            int lib = 0, outp = 0;
                            foreach (AssetItem it in found) { if (it.IsOutput) outp++; else lib++; }
                            lblAssetCount.Text = trash ? ("回收站 " + found.Count + " 个") : ("素材 " + lib + " · 输出 " + outp);
                        }
                        ShowAssetInfo();
                        if (err.Length > 0) Log(err);
                    });
                }
                catch { assetLoading = false; }
            });
        }

        void ShowAssetInfo()
        {
            if (lblAssetInfo == null) return;
            if (lvAssets == null || lvAssets.SelectedItems.Count == 0)
            {
                lblAssetInfo.Text = "（选中一个素材查看详情）";
                UpdateAssetButtons();
                return;
            }
            AssetItem it = lvAssets.SelectedItems[0].Tag as AssetItem;
            if (it == null) { UpdateAssetButtons(); return; }
            string kindText = it.Kind == "image" ? "图片" : (it.Kind == "video" ? "视频" : (it.Kind == "audio" ? "音频" : "文件"));
            if (it.IsOutput)
            {
                if (it.Trashed)
                {
                    lblAssetInfo.Text = "项目输出（回收站）｜" + kindText + "｜" + AssetSizeText(it.Bytes) + "｜" + it.Created
                        + "\r\n点「恢复」放回 output 原目录，或「永久删除」。";
                }
                else
                {
                    lblAssetInfo.Text = "项目输出｜" + kindText + "｜" + AssetSizeText(it.Bytes) + "｜" + it.Created
                        + "\r\n点「再次生成」复用生成参数；点「移入回收站」删除；也可「复制到素材库」长期保存。";
                }
            }
            else
            {
                lblAssetInfo.Text = "素材库｜" + kindText + "｜" + AssetSizeText(it.Bytes)
                    + (it.Trashed ? "｜回收站 " + it.TrashedAt : "｜导入 " + it.Created)
                    + (it.Trashed ? "\r\n可点「恢复」放回素材库，或「永久删除」。" : "\r\n可移入回收站；或点「再次生成」复用生成参数。");
            }
            UpdateAssetButtons();
        }

        void UpdateAssetButtons()
        {
            AssetItem it = SelectedAsset();
            bool trash = chkAssetTrash != null && chkAssetTrash.Checked;
            bool have = it != null;
            if (btnAssetOpen != null) btnAssetOpen.Enabled = have;
            if (btnAssetDir != null) btnAssetDir.Enabled = have;
            if (btnAssetCopyToLib != null) btnAssetCopyToLib.Enabled = have && it.IsOutput && !it.Trashed && !trash;
            if (btnAssetMoveTrash != null) btnAssetMoveTrash.Enabled = have && !it.Trashed;
            if (btnAssetRestore != null)
            {
                btnAssetRestore.Text = trash ? "恢复" : "再次生成";
                btnAssetRestore.Enabled = trash
                    ? (have && it.Trashed)
                    : (have && !it.Trashed && (it.Kind == "image" || it.Kind == "video"));
            }
            if (btnAssetDeleteForever != null) btnAssetDeleteForever.Enabled = have && it.Trashed;
        }

        /// <summary>「恢复 / 再次生成」共用一个按钮：回收站里是恢复，正常视图里是复用参数重新生成。</summary>
        void RestoreOrReplaySelected()
        {
            AssetItem it = SelectedAsset();
            if (it == null) return;
            if (chkAssetTrash != null && chkAssetTrash.Checked) RestoreSelectedAsset();
            else ReplaySelectedAssetGeneration();
        }

        HistoryEntry FindHistoryForAsset(AssetItem it)
        {
            if (it == null) return null;
            for (int i = 0; i < historyEntries.Count; i++)
            {
                HistoryEntry h = historyEntries[i];
                if (h == null || h.Job == null) continue;
                if (!string.IsNullOrEmpty(h.Output) && PathsEqual(h.Output, it.Path)) return h;
                if (!string.IsNullOrEmpty(h.Job.OutputPath) && PathsEqual(h.Job.OutputPath, it.Path)) return h;
                if (!string.IsNullOrEmpty(it.SourcePath) && !string.IsNullOrEmpty(h.Output)
                    && PathsEqual(h.Output, it.SourcePath)) return h;
                // 兼容没有 SourcePath 的旧素材：同名文件也认
                if (!string.IsNullOrEmpty(h.Output) && !string.IsNullOrEmpty(it.Name)
                    && string.Equals(Path.GetFileName(h.Output), it.Name, StringComparison.OrdinalIgnoreCase)) return h;
            }
            return null;
        }

        static bool PathsEqual(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
            catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        }

        /// <summary>复用素材的生成参数重新生图/生视频；有生成记录就直接按完整参数重跑。</summary>
        void ReplaySelectedAssetGeneration()
        {
            AssetItem it = SelectedAsset();
            if (it == null || it.Trashed) return;
            if (it.Kind != "image" && it.Kind != "video")
            {
                MessageBox.Show(this, "只有图片/视频素材可以再次生成。", "提示");
                return;
            }
            if (worker != null && worker.IsAlive)
            {
                MessageBox.Show(this, "现在有任务在跑，等它跑完再点「再次生成」。", "提示");
                return;
            }
            HistoryEntry h = FindHistoryForAsset(it);
            if (h != null)
            {
                ReplayHistoryEntry(h, "素材再次生成");
                return;
            }
            string perr = "";
            Dictionary<string, object> meta = null;
            try { meta = PresetStore.ReadOutputMetadata(it.Path, EnvFixer.FindFfprobe(), out perr); }
            catch (Exception ex) { perr = ex.Message; }
            if (meta == null)
            {
                MessageBox.Show(this, "这条素材没有生成记录，文件里也读不到生成参数，没法再次生成。\r\n\r\n"
                    + "0.8.0 之后生成并留下记录的素材、或带内嵌参数的成片才支持。\r\n"
                    + "也可以到「生成记录」页找带参数的记录复用。", "无法再次生成");
                return;
            }
            string mode = "";
            object mo;
            if (meta.TryGetValue("mode", out mo) && mo != null) mode = mo.ToString();
            if (mode.Length == 0 || !IsGenerationMode(mode)) mode = it.Kind == "video" ? "ref2va" : "image";
            if (mode == "magi2")
            {
                MessageBox.Show(this, "这条 MAGI-2 成片没有生成记录，内嵌参数也不足以还原 MAGI-2 页。\r\n\r\n"
                    + "请到「生成记录」页找对应记录点「复用参数」或「再来一次」；新的 MAGI-2 任务会自动留记录。", "无法再次生成");
                return;
            }
            if (!SelectTab(mode)) mode = "image";
            SelectTab(mode);
            SyncMode();
            ApplyPresetFields(meta, Path.GetFileName(it.Path));
            MessageBox.Show(this, "已按这条成片的内嵌参数填回「" + HistoryModeLabel(mode) + "」页。\r\n"
                + "老成片的内嵌参数不含参考素材，确认参数后请手动点开始生成。", "已填回参数");
        }

        void CopySelectedAssetToLibrary()
        {
            AssetItem it = SelectedAsset();
            if (it == null || !it.IsOutput) return;
            if (assetLoading) { Log("素材库正在刷新，稍等"); return; }
            string src = it.Path;
            assetLoading = true;
            SetStatus("正在复制到素材库…");
            ThreadPool.QueueUserWorkItem(delegate
            {
                string err = "";
                AssetItem imported = null;
                try { imported = AssetLibrary.Import(AssetLibrary.DefaultRoot, src, out err); }
                catch (Exception ex) { err = ex.Message; }
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        assetLoading = false;
                        SetStatus("就绪");
                        if (imported != null) Log("已复制到素材库：" + imported.Name);
                        else Log("复制到素材库失败：" + err);
                        LoadAssetsAsync();
                    });
                }
                catch { assetLoading = false; }
            });
        }

        void PickAssetsToImport()
        {
            OpenFileDialog d = new OpenFileDialog();
            d.Title = "导入素材到素材库";
            d.Multiselect = true;
            d.Filter = "图片/视频/音频|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif;*.mp4;*.webm;*.mov;*.mkv;*.wav;*.mp3;*.m4a;*.flac;*.ogg;*.aac|所有文件|*.*";
            if (d.ShowDialog(this) != DialogResult.OK) return;
            string[] files = d.FileNames;
            if (files == null || files.Length == 0) return;
            if (assetLoading) { Log("素材库正在刷新，稍等"); return; }
            assetLoading = true;
            SetStatus("正在导入素材…");
            ThreadPool.QueueUserWorkItem(delegate
            {
                int ok = 0, bad = 0;
                string lastErr = "";
                foreach (string f in files)
                {
                    string err;
                    AssetItem it = AssetLibrary.Import(AssetLibrary.DefaultRoot, f, out err);
                    if (it != null) ok++; else { bad++; lastErr = err; }
                }
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        assetLoading = false;
                        SetStatus("就绪");
                        Log("素材库导入：成功 " + ok + (bad > 0 ? "，失败 " + bad + "（" + lastErr + "）" : ""));
                        LoadAssetsAsync();
                    });
                }
                catch { assetLoading = false; }
            });
        }

        AssetItem SelectedAsset()
        {
            if (lvAssets == null || lvAssets.SelectedItems.Count == 0) return null;
            return lvAssets.SelectedItems[0].Tag as AssetItem;
        }

        void OpenSelectedAsset()
        {
            AssetItem it = SelectedAsset();
            if (it == null) return;
            if (string.IsNullOrEmpty(it.Path) || !File.Exists(it.Path)) { MessageBox.Show(this, "素材文件已经不在了。", "提示"); return; }
            try { Process.Start(it.Path); }
            catch (Exception ex) { MessageBox.Show(this, "打不开：" + ex.Message, "提示"); }
        }

        void OpenAssetFolder()
        {
            AssetItem it = SelectedAsset();
            if (it == null) return;
            if (!File.Exists(it.Path)) { MessageBox.Show(this, "素材文件已经不在了。", "提示"); return; }
            try { Process.Start("explorer.exe", "/select,\"" + it.Path + "\""); }
            catch (Exception ex) { MessageBox.Show(this, "打不开文件夹：" + ex.Message, "提示"); }
        }

        void MoveSelectedAssetToTrash(bool confirm = true)
        {
            AssetItem it = SelectedAsset();
            if (it == null || it.Trashed) return;
            if (it.IsOutput)
            {
                if (confirm && MessageBox.Show(this, "把这条项目输出移入 output 的 .trash？\r\n\r\n之后勾选「显示回收站」可以恢复。", "移入回收站",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                GalleryItem gi = new GalleryItem();
                gi.Path = it.Path;
                gi.Name = it.Name;
                gi.Kind = it.Kind;
                string oerr;
                string moved = OutputGallery.MoveToTrash(gi, out oerr);
                if (moved.Length == 0) { MessageBox.Show(this, oerr, "提示"); return; }
                Log("项目输出已移入回收站：" + it.Name);
                LoadAssetsAsync();
                return;
            }
            string err;
            if (!AssetLibrary.MoveToTrash(AssetLibrary.DefaultRoot, it.Id, out err)) { MessageBox.Show(this, err, "提示"); return; }
            Log("素材已移入回收站：" + it.Name);
            LoadAssetsAsync();
        }

        void RestoreSelectedAsset()
        {
            AssetItem it = SelectedAsset();
            if (it == null) return;
            if (it.IsOutput)
            {
                if (!it.Trashed) return;
                try
                {
                    string trashDir = Path.GetDirectoryName(it.Path);
                    string outDir = string.IsNullOrEmpty(trashDir) ? "" : Path.GetDirectoryName(trashDir);
                    if (string.IsNullOrEmpty(outDir) || !Directory.Exists(outDir))
                    {
                        MessageBox.Show(this, "找不到 output 原目录，恢复失败。", "提示");
                        return;
                    }
                    string dest = Path.Combine(outDir, Path.GetFileName(it.Path));
                    if (File.Exists(dest)) dest = Core.UniquePath(dest);
                    File.Move(it.Path, dest);
                    Log("项目输出已恢复：" + Path.GetFileName(dest));
                    LoadAssetsAsync();
                }
                catch (Exception ex) { MessageBox.Show(this, "恢复项目输出失败：" + ex.Message, "提示"); }
                return;
            }
            string err;
            if (!AssetLibrary.Restore(AssetLibrary.DefaultRoot, it.Id, out err)) { MessageBox.Show(this, err, "提示"); return; }
            Log("素材已恢复：" + it.Name);
            LoadAssetsAsync();
        }

        void DeleteSelectedAssetForever(bool confirm = true)
        {
            AssetItem it = SelectedAsset();
            if (it == null) return;
            if (!it.Trashed)
            {
                MessageBox.Show(this, "先「移入回收站」，再永久删除（这样有一步确认，不会手滑直接删掉）。", "提示");
                return;
            }
            if (it.IsOutput)
            {
                if (confirm && MessageBox.Show(this, "永久删除回收站里的项目输出？\r\n\r\n文件会真正从 output\\...\\.trash 删掉，不能恢复。", "确认",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                try
                {
                    if (File.Exists(it.Path)) File.Delete(it.Path);
                    Log("项目输出已永久删除：" + it.Name);
                    LoadAssetsAsync();
                }
                catch (Exception ex) { MessageBox.Show(this, "永久删除失败：" + ex.Message, "提示"); }
                return;
            }
            if (confirm && MessageBox.Show(this, "永久删除素材「" + it.Name + "」？\r\n\r\n文件会从回收站真正删掉，不能恢复。", "确认",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            string err;
            if (!AssetLibrary.DeleteForever(AssetLibrary.DefaultRoot, it.Id, out err)) { MessageBox.Show(this, err, "提示"); return; }
            Log("素材已永久删除：" + it.Name);
            LoadAssetsAsync();
        }

        /// <summary>选一条素材库条目；kindFilter 为空或 "media" 表示任意类型。</summary>
        string PickAssetFromLibrary(string kindFilter, string title)
        {
            string err;
            List<AssetItem> items = BuildAssetList(false, out err);
            if (err.Length > 0) Log(err);
            using (AssetPickerForm dlg = new AssetPickerForm(title, items, kindFilter))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return "";
                return dlg.Chosen ?? "";
            }
        }

        /// <summary>外部选择/拖入的文件统一进素材库；入库失败仍回退原路径，不打断操作。</summary>
        string EnsureLibraryPath(string file)
        {
            if (string.IsNullOrEmpty(file) || !File.Exists(file)) return file;
            string err;
            AssetItem it = AssetLibrary.Import(AssetLibrary.DefaultRoot, file, out err);
            if (it != null) return it.Path;
            if (err.Length > 0) Log("素材入库失败，仍用原路径：" + err);
            return file;
        }

        Button MakeAssetLibButton(TabPage parent, int x, int y, int w, string kind, string title, Action<string> add)
        {
            Button b = new Button();
            b.Text = "素材库…";
            b.SetBounds(x, y, w, 26);
            b.Click += delegate
            {
                string chosen = PickAssetFromLibrary(kind, title);
                if (chosen.Length > 0)
                {
                    chosen = EnsureLibraryPath(chosen);   // 选到项目输出时，也顺手复制一份进素材库
                    if (add != null) add(chosen);
                }
            };
            parent.Controls.Add(b);
            return b;
        }

        // ---------------- 开发/截图验证用 ----------------

        public bool WaitAssetsForTest(int timeoutMs)
        {
            DateTime end = DateTime.Now.AddMilliseconds(timeoutMs);
            while (assetLoading && DateTime.Now < end)
            {
                Application.DoEvents();
                Thread.Sleep(100);
            }
            Application.DoEvents();
            return !assetLoading;
        }

        public string DiagSelectFirstOutput()
        {
            if (lvAssets == null) return "no_list";
            foreach (ListViewItem lvi in lvAssets.Items)
            {
                AssetItem it = lvi.Tag as AssetItem;
                if (it == null || !it.IsOutput) continue;
                foreach (ListViewItem other in lvAssets.Items) other.Selected = false;
                lvi.Selected = true;
                lvi.Focused = true;
                ShowAssetInfo();
                return "selected_output=" + it.Name;
            }
            return "no_output";
        }

        public string DiagCopySelectedOutput()
        {
            AssetItem it = SelectedAsset();
            if (it == null || !it.IsOutput) return "no_output_selected";
            CopySelectedAssetToLibrary();
            return "copy_started=" + it.Name;
        }

        public string DiagAssetSummary()
        {
            string err;
            bool trashNow = chkAssetTrash != null && chkAssetTrash.Checked;
            List<AssetItem> list = BuildAssetList(trashNow, out err);
            int lib = 0, outp = 0;
            foreach (AssetItem it in list) { if (it.IsOutput) outp++; else lib++; }
            return (trashNow ? "trash" : "active") + "|library=" + lib + "|output=" + outp + (err.Length > 0 ? "|err=" + err : "");
        }

        public string DiagTrashFirstOutput()
        {
            string sel = DiagSelectFirstOutput();
            if (!sel.StartsWith("selected_output=")) return "no_output";
            MoveSelectedAssetToTrash(false);
            return "trash_started=" + sel.Substring("selected_output=".Length);
        }

        public string DiagToggleAssetTrash(bool on)
        {
            if (chkAssetTrash == null) return "no_checkbox";
            chkAssetTrash.Checked = on;
            return "trash=" + on;
        }

        public string DiagRestoreSelectedOutput()
        {
            AssetItem it = SelectedAsset();
            if (it == null) return "no_selection";
            RestoreSelectedAsset();
            return "restore_started=" + it.Name;
        }

        public string DiagReplayFirstAsset()
        {
            string sel = DiagSelectFirstOutput();
            if (!sel.StartsWith("selected_output=")) return "no_output";
            ReplaySelectedAssetGeneration();
            return "asset_replay=" + sel.Substring("selected_output=".Length);
        }

        // 缩略图路径的临时映射（不写进 index.json）
        static class ThumbMap
        {
            static readonly Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public static void Set(string id, string path) { lock (map) map[id] = path; }
            public static string Get(string id) { lock (map) { string p; return map.TryGetValue(id, out p) ? p : ""; } }
        }
    }
}
