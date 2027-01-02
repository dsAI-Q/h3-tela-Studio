// ModelDownloadForm.cs - 一键下载 tela 程序与模型
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Threading;
using System.Windows.Forms;

namespace TelaStudio
{
    public class ModelDownloadForm : Form
    {
        TextBox txtDir;
        Button btnPickDir, btnTela, btnModels, btnExtra, btnControl, btnClose;
        Button btnNetdisk, btnRelay, btnSeed, btnInt8;
        ProgressBar bar;
        Label lblStatus, lblFile;
        RichTextBox txtLog;
        Thread worker;
        volatile bool cancel;
        volatile bool closeAfter;

        // tela 程序包：0.5.20 起 Windows 分 cu128 / cu134，按驱动 CUDA 版本自动选
        const string TelaRepo = "https://github.com/sfumato-ai/tela/releases/latest/download/";

        /// <summary>从 nvidia-smi 输出挑包：CUDA 13.x → cu134（约 476 MB），否则 cu128（约 600 MB）。
        /// 新驱动头部写的是 "CUDA UMD Version: 13.4"（没有 "CUDA Version:"），两种都要认。</summary>
        public static string PickTelaAsset(string smiOutput, out string why)
        {
            why = "";
            if (!string.IsNullOrEmpty(smiOutput))
            {
                System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(
                    smiOutput, @"CUDA(?:\s+UMD)?\s+Version:\s*(\d+)\.(\d+)",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    int major;
                    int.TryParse(m.Groups[1].Value, out major);
                    string ver = m.Groups[1].Value + "." + m.Groups[2].Value;
                    if (major >= 13)
                    {
                        why = "驱动 CUDA " + ver + " → cu134（L2 缓存优化）";
                        return "tela-windows-x86_64-cu134.zip";
                    }
                    why = "驱动 CUDA " + ver + " → cu128";
                    return "tela-windows-x86_64-cu128.zip";
                }
            }
            why = "读不到 nvidia-smi 的 CUDA 版本 → 默认 cu128（驱动 R570+ 可用）";
            return "tela-windows-x86_64-cu128.zip";
        }

        string ChooseTelaAsset(out string why)
        {
            try
            {
                string smi = FindNvidiaSmi();
                if (!string.IsNullOrEmpty(smi))
                {
                    ProcessStartInfo si = new ProcessStartInfo(smi);
                    si.UseShellExecute = false;
                    si.CreateNoWindow = true;
                    si.RedirectStandardOutput = true;
                    using (Process p = Process.Start(si))
                    {
                        string outp = p.StandardOutput.ReadToEnd();
                        try { p.WaitForExit(5000); } catch { }
                        return PickTelaAsset(outp, out why);
                    }
                }
            }
            catch { }
            return PickTelaAsset("", out why);
        }

        static string FindNvidiaSmi()
        {
            try
            {
                string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe");
                if (File.Exists(p)) return p;
                string sys = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
                if (File.Exists(sys)) return sys;
                // 再找 PATH
                foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                {
                    if (dir.Trim().Length == 0) continue;
                    try
                    {
                        string f = Path.Combine(dir.Trim(), "nvidia-smi.exe");
                        if (File.Exists(f)) return f;
                    }
                    catch { }
                }
            }
            catch { }
            return "";
        }

        // 模型清单：文件名、下载地址、目标子目录、字节数
        class Item
        {
            public string File, Url, Sub;
            public long Size;
        }

        readonly List<Item> models = new List<Item>
        {
            new Item { File = "minimax-h3-ref2va-int4.safetensors", Sub = "diffusion_models",
                Url = "https://hf-mirror.net/sfumato-ai/MiniMax-H3-INT4/resolve/main/dit/minimax-h3-ref2va-int4.safetensors",
                Size = 11773628456 },
            new Item { File = "minimax-h3-fl2va-int4.safetensors", Sub = "diffusion_models",
                Url = "https://hf-mirror.net/sfumato-ai/MiniMax-H3-INT4/resolve/main/dit/minimax-h3-fl2va-int4.safetensors",
                Size = 11776375210 },
            new Item { File = "minimax-h3-image-int4.safetensors", Sub = "diffusion_models",
                Url = "https://hf-mirror.net/sfumato-ai/MiniMax-H3-INT4/resolve/main/dit/minimax-h3-image-int4.safetensors",
                Size = 11785306586 },
            new Item { File = "minimax_h3_image_vae_fp16.safetensors", Sub = "vae",
                Url = "https://hf-mirror.net/Comfy-Org/MiniMax-H3-Image/resolve/main/vae/minimax_h3_image_vae_fp16.safetensors",
                Size = 1168505312 },
        };

        readonly List<Item> extras = new List<Item>
        {
            new Item { File = "viggle_remake_swap_pruned_int8_convrot.safetensors", Sub = "diffusion_models",
                Url = "https://hf-mirror.net/Viggle/Viggle-Remake/resolve/main/int8/viggle_remake_swap_pruned_int8_convrot.safetensors",
                Size = 20970379616 },
            new Item { File = "viggle_remake_edit_pruned_int8_convrot.safetensors", Sub = "diffusion_models",
                Url = "https://hf-mirror.net/Viggle/Viggle-Remake/resolve/main/int8/viggle_remake_edit_pruned_int8_convrot.safetensors",
                Size = 20970379616 },
            new Item { File = "pi_h3_1_5_4step_dwd_adapter_int8_convrot.safetensors", Sub = "loras",
                Url = "https://hf-mirror.net/Lakonik/pi-H3/resolve/main/pi_h3_1_5_4step_dwd_adapter_int8_convrot.safetensors",
                Size = 2192176240 },
            // ControlNet-Union（H3 Fun 专用，0.5.20 的 --controlnet 用它）
            new Item { File = "MiniMax-H3-Fun-Controlnet-Union.safetensors", Sub = "model_patches",
                Url = "https://hf-mirror.net/alibaba-pai/MiniMax-H3-Fun-Controlnet-Union/resolve/main/MiniMax-H3-Fun-Controlnet-Union.safetensors",
                Size = 6806843904 },
        };

        readonly List<Item> upscalers = new List<Item>
        {
            // 放大模型放 models\diffusion_models（tela 的 --upscaler 裸名就在这找），解码 VAE 放 models\vae
            new Item { File = "relayvsr_x2_lightx2v_int8_convrot.safetensors", Sub = "diffusion_models",
                Url = "https://hf-mirror.net/Comfy-Org/RelayVSR/resolve/main/diffusion_models/relayvsr_x2_lightx2v_int8_convrot.safetensors",
                Size = 5163295248 },
            new Item { File = "relayvsr_flash_vae_x2_fp32.safetensors", Sub = "vae",
                Url = "https://hf-mirror.net/Comfy-Org/RelayVSR/resolve/main/vae/relayvsr_flash_vae_x2_fp32.safetensors",
                Size = 127759464 },
            new Item { File = "seedvr2_3b_int8_convrot.safetensors", Sub = "diffusion_models",
                Url = "https://hf-mirror.net/Comfy-Org/SeedVR2/resolve/main/diffusion_models/seedvr2_3b_int8_convrot.safetensors",
                Size = 3458259704 },
            new Item { File = "ema_vae_fp16.safetensors", Sub = "vae",
                Url = "https://hf-mirror.net/Comfy-Org/SeedVR2/resolve/main/vae/ema_vae_fp16.safetensors",
                Size = 501324814 },
        };

        readonly List<Item> int8bases = new List<Item>
        {
            // ControlNet 只认 INT8/BF16 的 DiT（INT4 会报 --controlnet needs --quant dit=int8 or dit=bf16）
            new Item { File = "minimax_h3_fl2va_pruned_int8_convrot.safetensors", Sub = "diffusion_models",
                Url = "https://hf-mirror.net/Comfy-Org/MiniMax-H3/resolve/main/diffusion_models/minimax_h3_fl2va_pruned_int8_convrot.safetensors",
                Size = 20971520000 },
            new Item { File = "minimax_h3_ref2va_pruned_int8_convrot.safetensors", Sub = "diffusion_models",
                Url = "https://hf-mirror.net/Comfy-Org/MiniMax-H3/resolve/main/diffusion_models/minimax_h3_ref2va_pruned_int8_convrot.safetensors",
                Size = 20971520000 },
        };

        public ModelDownloadForm() : this("") { }

        /// <summary>modelsDir：主界面当前选中的模型目录（空则用默认）。下载装到它的上一级\models。</summary>
        public ModelDownloadForm(string modelsDir)
        {
            Text = "下载 tela 与模型";
            ClientSize = new Size(760, 622);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;

            // 网盘：最上面、黄色、最大，一眼能看到
            btnNetdisk = new Button();
            btnNetdisk.Text = "网盘下载全部模型（夸克网盘，复制链接）";
            btnNetdisk.SetBounds(12, 8, 736, 36);
            btnNetdisk.BackColor = Color.FromArgb(255, 196, 0);
            btnNetdisk.ForeColor = Color.FromArgb(40, 32, 8);
            btnNetdisk.Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold);
            btnNetdisk.FlatStyle = FlatStyle.Flat;
            btnNetdisk.FlatAppearance.BorderSize = 0;
            btnNetdisk.Click += delegate { CopyNetdisk(); };
            Controls.Add(btnNetdisk);

            Label l1 = new Label();
            l1.Text = "安装目录（tela 会解压到这里，模型放这里\\models）：";
            l1.SetBounds(12, 50, 500, 20);
            Controls.Add(l1);

            txtDir = new TextBox();
            txtDir.SetBounds(12, 72, 600, 24);
            // 默认指向「已经在用的模型目录」的上一级，别在 exe 旁边另建一个空壳 models\
            // （以前默认 AppDir，结果下了一半的 gui\models 把真正的 E:\h3-tela\models 顶掉了）
            try
            {
                string used = string.IsNullOrEmpty(modelsDir) ? AppInfo.DefaultModels : modelsDir;
                string parent = Path.GetDirectoryName(used.TrimEnd(Path.DirectorySeparatorChar));
                txtDir.Text = string.IsNullOrEmpty(parent) ? AppInfo.AppDir : parent;
            }
            catch { txtDir.Text = AppInfo.AppDir; }
            Controls.Add(txtDir);

            btnPickDir = new Button();
            btnPickDir.Text = "选择…";
            btnPickDir.SetBounds(620, 71, 70, 26);
            btnPickDir.Click += delegate
            {
                FolderBrowserDialog d = new FolderBrowserDialog();
                d.Description = "选安装目录";
                if (d.ShowDialog(this) == DialogResult.OK) txtDir.Text = d.SelectedPath;
            };
            Controls.Add(btnPickDir);

            btnTela = new Button();
            btnTela.Text = "① 下载 tela 程序（自动选 cu128 / cu134）";
            btnTela.SetBounds(12, 104, 360, 34);
            btnTela.Click += delegate { StartTela(); };
            Controls.Add(btnTela);

            btnModels = new Button();
            btnModels.Text = "② 下载模型（3 个 INT4 + 2D VAE，约 36 GB）";
            btnModels.SetBounds(380, 104, 360, 34);
            btnModels.Click += delegate { StartModels(); };
            Controls.Add(btnModels);

            btnExtra = new Button();
            btnExtra.Text = "③ 下载扩展模型（Viggle 角色互换/视频剪辑 + pi-H3 DWD + ControlNet-Union，约 50 GB）";
            btnExtra.SetBounds(12, 142, 736, 28);
            btnExtra.Click += delegate { StartExtra(); };
            Controls.Add(btnExtra);

            // 只下 ControlNet（6.3 GB）：不想为控制网拖 44 GB 的 Viggle 时用这个
            btnControl = new Button();
            btnControl.Text = "④ 只下 ControlNet-Union（H3 Fun 控制网，6.3 GB）";
            btnControl.SetBounds(12, 172, 736, 26);
            btnControl.Click += delegate { StartControlNet(); };
            Controls.Add(btnControl);

            btnRelay = new Button();
            btnRelay.Text = "⑤ 下载放大模型 RelayVSR x2（int8 + Flash VAE，约 4.9 GB）";
            btnRelay.SetBounds(12, 200, 736, 26);
            btnRelay.Click += delegate { StartUpscale(true); };
            Controls.Add(btnRelay);

            btnSeed = new Button();
            btnSeed.Text = "⑥ 下载放大模型 SeedVR2 3B（int8 + EMA VAE，约 3.7 GB）";
            btnSeed.SetBounds(12, 228, 736, 26);
            btnSeed.Click += delegate { StartUpscale(false); };
            Controls.Add(btnSeed);

            btnInt8 = new Button();
            btnInt8.Text = "⑦ 下载 H3 INT8 基底（ControlNet 必需；FL2VA + Ref2VA，各约 19.5 GB）";
            btnInt8.SetBounds(12, 256, 736, 26);
            btnInt8.Click += delegate { StartInt8(); };
            Controls.Add(btnInt8);

            bar = new ProgressBar();
            bar.SetBounds(12, 292, 736, 22);
            Controls.Add(bar);

            lblFile = new Label();
            lblFile.SetBounds(12, 318, 736, 20);
            lblFile.Text = "就绪";
            Controls.Add(lblFile);

            lblStatus = new Label();
            lblStatus.SetBounds(12, 340, 736, 20);
            lblStatus.ForeColor = Color.Gray;
            lblStatus.Text = "提示：如果你装了 ComfyUI，text_encoders 和 video VAE 可以不用下，用目录联接复用就行（README 有命令）。";
            Controls.Add(lblStatus);

            txtLog = new RichTextBox();
            txtLog.SetBounds(12, 364, 736, 180);
            txtLog.ReadOnly = true;
            txtLog.BackColor = Color.FromArgb(18, 24, 26);
            txtLog.ForeColor = Color.FromArgb(210, 235, 235);
            txtLog.Font = new Font("Consolas", 9f);
            Controls.Add(txtLog);
            DarkScroll.Attach(txtLog);

            btnClose = new Button();
            btnClose.Text = "关闭";
            btnClose.SetBounds(660, 552, 88, 30);
            btnClose.Click += delegate
            {
                // 正在下载时点「取消」只发取消信号，等后台线程收尾后再自动关窗，
                // 不要在 worker 还活着时直接 Dispose（它的进度回调会打到已释放的控件上）
                if (worker != null && worker.IsAlive)
                {
                    cancel = true;
                    closeAfter = true;
                    Log("正在取消下载…");
                    return;
                }
                Close();
            };
            Controls.Add(btnClose);
            // 点窗口 X 也要走「取消并等后台线程收尾」：否则窗口关了下载还在后台继续，
            // 进度/日志回调还会打到已释放的控件上
            FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (worker != null && worker.IsAlive && !closeAfter)
                {
                    cancel = true;
                    closeAfter = true;
                    Log("正在取消下载…");
                    e.Cancel = true;
                }
            };
        }

        /// <summary>网盘：把链接复制到剪贴板，再提示怎么打开夸克网盘。</summary>
        void CopyNetdisk()
        {
            const string url = "https://pan.quark.cn/s/1250cdf308df";
            bool copied = false;
            try { Clipboard.SetText(url); copied = true; }
            catch { }
            Log((copied ? "已复制网盘链接：" : "请手动复制网盘链接：") + url);
            MessageBox.Show(this,
                (copied ? "网盘链接已复制到剪贴板：\r\n" : "网盘链接：\r\n") + url
                + "\r\n\r\n打开夸克网盘（网页版或 App 都行），粘贴到地址栏/搜索框打开，选中「全部模型」下载即可。"
                + "\r\n\r\n下完把里面的 diffusion_models / text_encoders / vae / loras / model_patches（有 plato_keys 也一起放）"
                + " 放进 安装目录\\models 对应子目录。",
                "网盘下载全部模型", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        void Log(string s)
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

        void SetBar(int pct)
        {
            if (IsDisposed || Disposing) return;
            try
            {
                if (InvokeRequired) { BeginInvoke((Action)delegate { SetBar(pct); }); return; }
                if (pct < 0) pct = 0; if (pct > 100) pct = 100;
                bar.Value = pct;
            }
            catch { }
        }

        void SetFileText(string s)
        {
            if (IsDisposed || Disposing) return;
            try
            {
                if (InvokeRequired) { BeginInvoke((Action)delegate { SetFileText(s); }); return; }
                lblFile.Text = s;
            }
            catch { }
        }

        void Busy(bool on)
        {
            if (IsDisposed || Disposing) return;
            try
            {
                if (InvokeRequired) { BeginInvoke((Action)delegate { Busy(on); }); return; }
                btnTela.Enabled = !on;
                btnModels.Enabled = !on;
                btnExtra.Enabled = !on;
                if (btnControl != null) btnControl.Enabled = !on;
                if (btnNetdisk != null) btnNetdisk.Enabled = !on;
                if (btnRelay != null) btnRelay.Enabled = !on;
                if (btnSeed != null) btnSeed.Enabled = !on;
                if (btnInt8 != null) btnInt8.Enabled = !on;
                btnClose.Text = on ? "取消" : "关闭";
            }
            catch { }
        }

        /// <summary>用户点了「取消」后，等后台线程停下来再把窗口关掉，避免回调打到已释放的控件上。</summary>
        void MaybeCloseAfterCancel()
        {
            if (!closeAfter) return;
            try
            {
                if (IsDisposed || Disposing) return;
                BeginInvoke((Action)delegate { if (!IsDisposed) Close(); });
            }
            catch { }
        }

        // ---------------- tela 程序 ----------------

        void StartTela()
        {
            if (worker != null && worker.IsAlive) return;
            string root = txtDir.Text.Trim();
            if (root.Length == 0) { Log("先把安装目录填上"); return; }
            string existingExe = Path.Combine(root, "tela", "bin", "tela.exe");
            if (File.Exists(existingExe))
            {
                string ver = Core.TelaVersion(existingExe);
                string cu = Core.EngineCudaVariant(existingExe);
                DialogResult r = MessageBox.Show(this,
                    "安装目录里已经有 tela 引擎"
                    + (ver.Length > 0 ? "（tela " + ver + (cu.Length > 0 ? "，" + cu : "") + "）" : "") + "：\r\n\r\n"
                    + existingExe + "\r\n\r\n"
                    + "点「是」重新下载最新版并覆盖它；点「否」取消，直接用现有引擎即可。",
                    "已有 tela 引擎", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r != DialogResult.Yes) return;
            }
            cancel = false;
            Busy(true);
            worker = new Thread(delegate ()
            {
                try
                {
                    Directory.CreateDirectory(root);
                    string why;
                    string asset = ChooseTelaAsset(out why);
                    string url = TelaRepo + asset;
                    string zip = Path.Combine(root, asset);
                    Log("选择：" + why + "（" + asset + "）");
                    Log("下载 tela：" + url);
                    if (!Download(url, zip, 0)) return;
                    string zipWhy;
                    if (!VerifyTelaZip(zip, out zipWhy))
                    {
                        Log("下载到的包没通过校验，已拒绝安装（原来的 tela 目录没动）：" + zipWhy);
                        return;
                    }
                    Log("解压到 " + root);
                    // 先解压到临时目录、确认有 bin\tela.exe 再替换：解压失败/包不对时原来的 tela 目录不能被删掉
                    string telaDir = Path.Combine(root, "tela");
                    string newDir = Path.Combine(root, "tela.new");
                    string oldDir = Path.Combine(root, "tela.old");
                    try { if (Directory.Exists(newDir)) Directory.Delete(newDir, true); } catch { }
                    System.IO.Compression.ZipFile.ExtractToDirectory(zip, newDir);
                    string newExe = Path.Combine(newDir, "bin", "tela.exe");
                    if (!File.Exists(newExe))
                    {
                        Log("解压后没找到 bin\\tela.exe，包结构不对（原来的 tela 目录没动）");
                        return;
                    }
                    bool movedOld = false;
                    try
                    {
                        try { if (Directory.Exists(oldDir)) Directory.Delete(oldDir, true); } catch { }
                        if (Directory.Exists(telaDir)) { Directory.Move(telaDir, oldDir); movedOld = true; }
                        Directory.Move(newDir, telaDir);
                        movedOld = false;
                        try { if (Directory.Exists(oldDir)) Directory.Delete(oldDir, true); } catch { }
                    }
                    catch (Exception exSwap)
                    {
                        Log("替换 tela 目录失败：" + exSwap.Message + "（已保留原来的 tela）");
                        try { if (movedOld && !Directory.Exists(telaDir) && Directory.Exists(oldDir)) Directory.Move(oldDir, telaDir); } catch { }
                        return;
                    }
                    string exe = Path.Combine(telaDir, "bin", "tela.exe");
                    // 打完就报一下版本：让「下到的是不是最新」有个凭据
                    string ver = File.Exists(exe) ? EnvFixer.RunAndRead(exe, "--version", 15000) : "";
                    Log(File.Exists(exe)
                        ? "完成：" + exe + (ver.Length > 0 ? "　（" + ver + "）" : "")
                        : "解压后没找到 bin\\tela.exe，请检查包结构");
                    try { File.Delete(zip); } catch { }
                }
                catch (Exception ex) { Log("失败：" + ex.Message); }
                finally { Busy(false); SetBar(0); SetFileText("就绪"); MaybeCloseAfterCancel(); }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        // ---------------- 模型 ----------------

        void StartModels()
        {
            if (worker != null && worker.IsAlive) return;
            cancel = false;
            Busy(true);
            string root = txtDir.Text.Trim();
            worker = new Thread(delegate ()
            {
                try
                {
                    string md = Path.Combine(root, "models");
                    long done = 0, total = 0;
                    List<Item> todo = new List<Item>();
                    foreach (Item it in models)
                    {
                        string dst = Path.Combine(md, it.Sub, it.File);
                        if (File.Exists(dst) && new FileInfo(dst).Length == it.Size) continue;
                        todo.Add(it);
                        total += it.Size;
                    }
                    if (todo.Count == 0) { Log("模型已经齐了，不用再下"); return; }
                    Log("要下载 " + todo.Count + " 个文件，共 " + (total / 1024.0 / 1024 / 1024).ToString("0.0") + " GB");
                    foreach (Item it in todo)
                    {
                        if (cancel) { Log("已取消"); return; }
                        string dst = Path.Combine(md, it.Sub, it.File);
                        Log("下载 " + it.File);
                        if (!Download(it.Url, dst, done, total, it.Size)) return;
                        done += it.Size;
                    }
                    Log("全部完成，模型在 " + md);
                }
                catch (Exception ex) { Log("失败：" + ex.Message); }
                finally { Busy(false); SetBar(0); SetFileText("就绪"); MaybeCloseAfterCancel(); }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        // ---------------- 扩展模型（Viggle / pi-H3 DWD） ----------------

        void StartExtra()
        {
            if (worker != null && worker.IsAlive) return;
            cancel = false;
            Busy(true);
            string root = txtDir.Text.Trim();
            worker = new Thread(delegate ()
            {
                try
                {
                    string md = Path.Combine(root, "models");
                    long done = 0, total = 0;
                    List<Item> todo = new List<Item>();
                    foreach (Item it in extras)
                    {
                        string dst = Path.Combine(md, it.Sub, it.File);
                        if (File.Exists(dst) && new FileInfo(dst).Length == it.Size) continue;
                        todo.Add(it);
                        total += it.Size;
                    }
                    if (todo.Count == 0) { Log("扩展模型已经齐了"); return; }
                    Log("要下载 " + todo.Count + " 个扩展模型，共 " + (total / 1024.0 / 1024 / 1024).ToString("0.0") + " GB");
                    foreach (Item it in todo)
                    {
                        if (cancel) { Log("已取消"); return; }
                        string dst = Path.Combine(md, it.Sub, it.File);
                        Log("下载 " + it.File);
                        if (!Download(it.Url, dst, done, total, it.Size)) return;
                        done += it.Size;
                    }
                    Log("扩展模型全部完成");
                }
                catch (Exception ex) { Log("失败：" + ex.Message); }
                finally { Busy(false); SetBar(0); SetFileText("就绪"); MaybeCloseAfterCancel(); }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        // ---------------- 只下 ControlNet-Union ----------------

        void StartControlNet()
        {
            if (worker != null && worker.IsAlive) return;
            cancel = false;
            Busy(true);
            string root = txtDir.Text.Trim();
            worker = new Thread(delegate ()
            {
                try
                {
                    Item it = null;
                    foreach (Item x in extras)
                        if (x.File.IndexOf("controlnet", StringComparison.OrdinalIgnoreCase) >= 0) { it = x; break; }
                    if (it == null) { Log("清单里没有 ControlNet 条目"); return; }
                    string md = Path.Combine(root, "models");
                    string dst = Path.Combine(md, it.Sub, it.File);
                    if (File.Exists(dst) && new FileInfo(dst).Length == it.Size)
                    {
                        Log("ControlNet 已经在了：" + dst);
                        return;
                    }
                    Log("下载 " + it.File + "（约 6.3 GB）→ models\\" + it.Sub);
                    Log("国内镜像走 hf-mirror；ModelScope 备用：https://www.modelscope.cn/models/PAI/MiniMax-H3-Fun-Controlnet-Union");
                    if (!Download(it.Url, dst, 0, it.Size, it.Size)) return;
                    Log("完成：" + dst);
                }
                catch (Exception ex) { Log("失败：" + ex.Message); }
                finally { Busy(false); SetBar(0); SetFileText("就绪"); MaybeCloseAfterCancel(); }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        // ---------------- 放大模型（RelayVSR / SeedVR2） ----------------

        void StartUpscale(bool relay)
        {
            if (worker != null && worker.IsAlive) return;
            cancel = false;
            Busy(true);
            string root = txtDir.Text.Trim();
            List<Item> list = new List<Item>();
            foreach (Item it in upscalers)
            {
                bool isRelay = it.File.IndexOf("relayvsr", StringComparison.OrdinalIgnoreCase) >= 0;
                if (isRelay == relay) list.Add(it);
            }
            worker = new Thread(delegate ()
            {
                try
                {
                    string md = Path.Combine(root, "models");
                    long done = 0, total = 0;
                    List<Item> todo = new List<Item>();
                    foreach (Item it in list)
                    {
                        string dst = Path.Combine(md, it.Sub, it.File);
                        if (File.Exists(dst) && new FileInfo(dst).Length == it.Size) continue;
                        todo.Add(it);
                        total += it.Size;
                    }
                    if (todo.Count == 0) { Log((relay ? "RelayVSR" : "SeedVR2") + " 已经在了，不用再下"); return; }
                    Log("要下载 " + todo.Count + " 个文件，共 " + (total / 1024.0 / 1024 / 1024).ToString("0.0") + " GB");
                    foreach (Item it in todo)
                    {
                        if (cancel) { Log("已取消"); return; }
                        string dst = Path.Combine(md, it.Sub, it.File);
                        Log("下载 " + it.File + " → models\\" + it.Sub);
                        if (!Download(it.Url, dst, done, total, it.Size)) return;
                        done += it.Size;
                    }
                    Log((relay ? "RelayVSR" : "SeedVR2") + " 下载完成。用法：放大页选 "
                        + (relay ? "RelayVSR（x2）" : "SeedVR2（3B）"));
                }
                catch (Exception ex) { Log("失败：" + ex.Message); }
                finally { Busy(false); SetBar(0); SetFileText("就绪"); MaybeCloseAfterCancel(); }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        // ---------------- H3 INT8 基底（ControlNet 用） ----------------

        void StartInt8()
        {
            if (worker != null && worker.IsAlive) return;
            cancel = false;
            Busy(true);
            string root = txtDir.Text.Trim();
            worker = new Thread(delegate ()
            {
                try
                {
                    string md = Path.Combine(root, "models", "diffusion_models");
                    List<Item> todo = new List<Item>();
                    foreach (Item it in int8bases)
                    {
                        string dst = Path.Combine(md, it.File);
                        // 已存在且确实接近完整大小才跳过（这两个文件约 19.5 GB）；5 GB 的阈值会把
                        // 旧版直接写正式名留下的半截文件误当完成
                        if (File.Exists(dst) && new FileInfo(dst).Length > 18L * 1024 * 1024 * 1024) continue;
                        todo.Add(it);
                    }
                    if (todo.Count == 0) { Log("INT8 基底已经在了"); return; }
                    Log("ControlNet 要 INT8/BF16 的 DiT；INT4 权重会被引擎拒。这次下 " + todo.Count + " 个文件（共约 39 GB）");
                    long done = 0, total = 0;
                    foreach (Item it in todo) total += it.Size;
                    foreach (Item it in todo)
                    {
                        if (cancel) { Log("已取消"); return; }
                        string dst = Path.Combine(md, it.File);
                        Log("下载 " + it.File + "（约 19.5 GB）");
                        if (!Download(it.Url, dst, done, total, it.Size)) return;
                        done += it.Size;
                    }
                    Log("INT8 基底完成。用法：模型下拉里选 *_pruned_int8_convrot，再勾 ControlNet。");
                }
                catch (Exception ex) { Log("失败：" + ex.Message); }
                finally { Busy(false); SetBar(0); SetFileText("就绪"); MaybeCloseAfterCancel(); }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        // ---------------- 下载核心（断点续传） ----------------

        /// <summary>解压前把包过一遍：读得开、里面有 bin\tela.exe、没有会写到目标目录外面的条目
        /// （../ 或绝对路径）。任何一条不满足就拒绝安装，不解压——包不对时原来的 tela 目录必须原样留着。</summary>
        internal static bool VerifyTelaZip(string zip, out string why)
        {
            why = "";
            try
            {
                if (!File.Exists(zip)) { why = "压缩包不存在"; return false; }
                bool hasExe = false;
                using (System.IO.Compression.ZipArchive z = System.IO.Compression.ZipFile.OpenRead(zip))
                {
                    if (z.Entries.Count == 0) { why = "压缩包是空的"; return false; }
                    foreach (System.IO.Compression.ZipArchiveEntry e in z.Entries)
                    {
                        string n = (e.FullName ?? "").Replace('\\', '/');
                        if (n.StartsWith("/", StringComparison.Ordinal) || n.IndexOf(":/", StringComparison.Ordinal) >= 0)
                        {
                            why = "包里有绝对路径条目：" + e.FullName;
                            return false;
                        }
                        foreach (string seg in n.Split('/'))
                        {
                            if (seg == "..") { why = "包里有会写到目录外的条目：" + e.FullName; return false; }
                        }
                        if (n.EndsWith("bin/tela.exe", StringComparison.OrdinalIgnoreCase) && e.Length > 0) hasExe = true;
                    }
                }
                if (!hasExe) { why = "包里没有 bin\\tela.exe"; return false; }
                return true;
            }
            catch (Exception ex)
            {
                why = "压缩包读不出来（可能没下完整）：" + ex.Message;
                return false;
            }
        }

        bool Download(string url, string path, long baseDone, long grandTotal = 0, long expectedSize = 0)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            // 先写 .part，校验长度够了才改成正式文件名：
            // 以前直接写正式名，断线/关窗口会留下一个几 MB 的「假模型」，程序还当成下好了。
            string part = path + ".part";
            long existing = File.Exists(part) ? new FileInfo(part).Length : 0;

            // 上次已经下完、只差改名（大小与清单一致）就别再请求服务器；否则会被 Range 416 卡死
            if (expectedSize > 0 && existing == expectedSize)
            {
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                    File.Move(part, path);
                    Log("完成 " + Path.GetFileName(path) + "（沿用已下完的 .part）");
                    return true;
                }
                catch { }
            }

            long expect = -1;
            WebResponse resp;
            // 走 EnvCheck.OpenUrl：开 TLS1.2、先系统代理再直连。
            // 以前这里 req.Proxy=null 且没开 TLS1.2，GitHub 一律握手失败。
            try { resp = EnvCheck.OpenUrl(url, existing, 60000); }
            catch (Exception ex)
            {
                if (existing > 0 && ex.Message.IndexOf("416") >= 0)
                {
                    Log("续传位置服务器不认（416），删掉旧 .part 从头下 " + Path.GetFileName(path));
                    try { File.Delete(part); } catch { }
                    existing = 0;
                    resp = EnvCheck.OpenUrl(url, 0, 60000);
                }
                else throw;
            }
            using (resp)
            {
                HttpWebResponse hr = resp as HttpWebResponse;
                // 服务器不认 Range（回 200 而不是 206）时不能接着往后写，否则文件会拼接错乱
                if (existing > 0 && hr != null && hr.StatusCode != HttpStatusCode.PartialContent)
                {
                    Log("服务器不支持续传，从头下 " + Path.GetFileName(path));
                    existing = 0;
                }
                long len = resp.ContentLength;
                long total = existing + len;
                if (len > 0) expect = total;
                using (Stream s = resp.GetResponseStream())
                using (FileStream fs = new FileStream(part, existing > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write))
                {
                    byte[] buf = new byte[1 << 20];
                    long got = 0;
                    DateTime last = DateTime.Now;
                    while (true)
                    {
                        if (cancel) { Log("已取消下载（保留 .part 以便续传）" + Path.GetFileName(path)); return false; }
                        int n = s.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        fs.Write(buf, 0, n);
                        got += n;
                        if ((DateTime.Now - last).TotalMilliseconds > 250)
                        {
                            last = DateTime.Now;
                            double mb = got / 1024.0 / 1024.0;
                            string pct = total > 0 ? (100.0 * (existing + got) / total).ToString("0.0") + "%" : "";
                            if (grandTotal > 0) pct = (100.0 * (baseDone + existing + got) / grandTotal).ToString("0.0") + "%";
                            SetBar(total > 0 ? (int)(100.0 * (existing + got) / total) : 0);
                            SetFileText(Path.GetFileName(path) + "  " + mb.ToString("0.0") + " MB  " + pct);
                        }
                    }
                }
            }

            long done = File.Exists(part) ? new FileInfo(part).Length : 0;
            if (expect > 0 && done < expect)
            {
                throw new Exception("下载不完整：" + Path.GetFileName(path) + " 到 "
                    + (done / 1048576.0).ToString("0.0") + " / " + (expect / 1048576.0).ToString("0.0")
                    + " MB（已保留 " + Path.GetFileName(part) + "，再点一次会接着下）");
            }
            // 清单里写了大小就必须对得上：镜像返回错文件、HTML 错误页、被截断的包，
            // 光看服务器给的 Content-Length 是发现不了的。不一致就拒绝改名安装（.part 留着方便排查）。
            if (expectedSize > 0 && done != expectedSize)
            {
                throw new Exception("大小和清单对不上：" + Path.GetFileName(path) + " 实际 "
                    + (done / 1048576.0).ToString("0.0") + " MB，清单 "
                    + (expectedSize / 1048576.0).ToString("0.0")
                    + " MB。已拒绝安装（保留 " + Path.GetFileName(part) + "）；清单可能过期，或下载被截断/替换。");
            }
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            File.Move(part, path);
            Log("完成 " + Path.GetFileName(path) + "　" + (done / 1048576.0).ToString("0.0") + " MB");
            return true;
        }
    }
}
