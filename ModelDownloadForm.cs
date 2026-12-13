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
        ProgressBar bar;
        Label lblStatus, lblFile;
        RichTextBox txtLog;
        Thread worker;
        volatile bool cancel;

        // tela 程序包：0.5.20 起 Windows 分 cu128 / cu134，按驱动 CUDA 版本自动选
        const string TelaRepo = "https://github.com/sfumato-ai/tela/releases/latest/download/";

        /// <summary>按 nvidia-smi 的 CUDA 版本选包：13.x → cu134（476 MB），否则 cu128（600 MB）。</summary>
        string ChooseTelaAsset(out string why)
        {
            why = "";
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
                        System.Text.RegularExpressions.Match m =
                            System.Text.RegularExpressions.Regex.Match(outp, @"CUDA Version:\s*(\d+)\.(\d+)");
                        if (m.Success)
                        {
                            int major = int.Parse(m.Groups[1].Value);
                            if (major >= 13)
                            {
                                why = "驱动 CUDA " + m.Groups[1].Value + "." + m.Groups[2].Value + " → cu134（L2 缓存优化）";
                                return "tela-windows-x86_64-cu134.zip";
                            }
                            why = "驱动 CUDA " + m.Groups[1].Value + "." + m.Groups[2].Value + " → cu128";
                            return "tela-windows-x86_64-cu128.zip";
                        }
                    }
                }
            }
            catch { }
            why = "读不到 nvidia-smi 的 CUDA 版本 → 默认 cu128（驱动 R570+ 可用）";
            return "tela-windows-x86_64-cu128.zip";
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
                Size = 1110000000 },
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

        public ModelDownloadForm()
        {
            Text = "下载 tela 与模型";
            ClientSize = new Size(760, 524);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;

            Label l1 = new Label();
            l1.Text = "安装目录（tela 会解压到这里，模型放这里\\models）：";
            l1.SetBounds(12, 10, 500, 20);
            Controls.Add(l1);

            txtDir = new TextBox();
            txtDir.SetBounds(12, 32, 600, 24);
            txtDir.Text = AppInfo.AppDir;
            Controls.Add(txtDir);

            btnPickDir = new Button();
            btnPickDir.Text = "选择…";
            btnPickDir.SetBounds(620, 31, 70, 26);
            btnPickDir.Click += delegate
            {
                FolderBrowserDialog d = new FolderBrowserDialog();
                d.Description = "选安装目录";
                if (d.ShowDialog(this) == DialogResult.OK) txtDir.Text = d.SelectedPath;
            };
            Controls.Add(btnPickDir);

            btnTela = new Button();
            btnTela.Text = "① 下载 tela 程序（自动选 cu128 / cu134）";
            btnTela.SetBounds(12, 70, 360, 34);
            btnTela.Click += delegate { StartTela(); };
            Controls.Add(btnTela);

            btnModels = new Button();
            btnModels.Text = "② 下载模型（3 个 INT4 + 2D VAE，约 36 GB）";
            btnModels.SetBounds(380, 70, 360, 34);
            btnModels.Click += delegate { StartModels(); };
            Controls.Add(btnModels);

            btnExtra = new Button();
            btnExtra.Text = "\u2462 \u4e0b\u8f7d\u6269\u5c55\u6a21\u578b\uff08Viggle \u89d2\u8272\u4e92\u6362/\u89c6\u9891\u526a\u8f91 + pi-H3 DWD + ControlNet-Union\uff0c\u7ea6 50 GB\uff09";
            btnExtra.SetBounds(12, 104, 736, 30);
            btnExtra.Click += delegate { StartExtra(); };
            Controls.Add(btnExtra);

            // 只下 ControlNet（6.3 GB）：不想为控制网拖 44 GB 的 Viggle 时用这个
            btnControl = new Button();
            btnControl.Text = "③ 只下 ControlNet-Union（H3 Fun 控制网，6.3 GB）";
            btnControl.SetBounds(12, 140, 736, 28);
            btnControl.Click += delegate { StartControlNet(); };
            Controls.Add(btnControl);

            bar = new ProgressBar();
            bar.SetBounds(12, 176, 736, 22);
            Controls.Add(bar);

            lblFile = new Label();
            lblFile.SetBounds(12, 202, 736, 20);
            lblFile.Text = "就绪";
            Controls.Add(lblFile);

            lblStatus = new Label();
            lblStatus.SetBounds(12, 224, 736, 20);
            lblStatus.ForeColor = Color.Gray;
            lblStatus.Text = "提示：如果你装了 ComfyUI，text_encoders 和 video VAE 可以不用下，用目录联接复用就行（README 有命令）。";
            Controls.Add(lblStatus);

            txtLog = new RichTextBox();
            txtLog.SetBounds(12, 248, 736, 194);
            txtLog.ReadOnly = true;
            txtLog.BackColor = Color.FromArgb(18, 24, 26);
            txtLog.ForeColor = Color.FromArgb(210, 235, 235);
            txtLog.Font = new Font("Consolas", 9f);
            Controls.Add(txtLog);

            btnClose = new Button();
            btnClose.Text = "关闭";
            btnClose.SetBounds(660, 452, 88, 30);
            btnClose.Click += delegate { cancel = true; Close(); };
            Controls.Add(btnClose);
        }

        void Log(string s)
        {
            if (InvokeRequired) { BeginInvoke((Action)delegate { Log(s); }); return; }
            txtLog.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + s + Environment.NewLine);
            txtLog.SelectionStart = txtLog.TextLength;
            txtLog.ScrollToCaret();
        }

        void SetBar(int pct)
        {
            if (InvokeRequired) { BeginInvoke((Action)delegate { SetBar(pct); }); return; }
            if (pct < 0) pct = 0; if (pct > 100) pct = 100;
            bar.Value = pct;
        }

        void SetFileText(string s)
        {
            if (InvokeRequired) { BeginInvoke((Action)delegate { SetFileText(s); }); return; }
            lblFile.Text = s;
        }

        void Busy(bool on)
        {
            if (InvokeRequired) { BeginInvoke((Action)delegate { Busy(on); }); return; }
            btnTela.Enabled = !on;
            btnModels.Enabled = !on;
            btnExtra.Enabled = !on;
            if (btnControl != null) btnControl.Enabled = !on;
            btnClose.Text = on ? "取消" : "关闭";
        }

        // ---------------- tela 程序 ----------------

        void StartTela()
        {
            if (worker != null && worker.IsAlive) return;
            cancel = false;
            Busy(true);
            string root = txtDir.Text.Trim();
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
                    Download(url, zip, 0);
                    Log("解压到 " + root);
                    string telaDir = Path.Combine(root, "tela");
                    try { if (Directory.Exists(telaDir)) Directory.Delete(telaDir, true); } catch { }
                    System.IO.Compression.ZipFile.ExtractToDirectory(zip, telaDir);
                    string exe = Path.Combine(telaDir, "bin", "tela.exe");
                    // 打完就报一下版本：让「下到的是不是最新」有个凭据
                    string ver = File.Exists(exe) ? EnvFixer.RunAndRead(exe, "--version", 15000) : "";
                    Log(File.Exists(exe)
                        ? "完成：" + exe + (ver.Length > 0 ? "　（" + ver + "）" : "")
                        : "解压后没找到 bin\\tela.exe，请检查包结构");
                    try { File.Delete(zip); } catch { }
                }
                catch (Exception ex) { Log("失败：" + ex.Message); }
                finally { Busy(false); SetBar(0); SetFileText("就绪"); }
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
                        Download(it.Url, dst, done, total);
                        done += it.Size;
                    }
                    Log("全部完成，模型在 " + md);
                }
                catch (Exception ex) { Log("失败：" + ex.Message); }
                finally { Busy(false); SetBar(0); SetFileText("就绪"); }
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
                        Download(it.Url, dst, done, total);
                        done += it.Size;
                    }
                    Log("扩展模型全部完成");
                }
                catch (Exception ex) { Log("失败：" + ex.Message); }
                finally { Busy(false); SetBar(0); SetFileText("就绪"); }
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
                    Download(it.Url, dst, 0, it.Size);
                    Log("完成：" + dst);
                }
                catch (Exception ex) { Log("失败：" + ex.Message); }
                finally { Busy(false); SetBar(0); SetFileText("就绪"); }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        // ---------------- 下载核心（断点续传） ----------------

        void Download(string url, string path, long baseDone, long grandTotal = 0)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            long existing = File.Exists(path) ? new FileInfo(path).Length : 0;
            // 走 EnvCheck.OpenUrl：开 TLS1.2、先系统代理再直连。
            // 以前这里 req.Proxy=null 且没开 TLS1.2，GitHub 一律握手失败。
            using (WebResponse resp = EnvCheck.OpenUrl(url, existing, 60000))
            {
                long len = resp.ContentLength;
                long total = existing + len;
                using (Stream s = resp.GetResponseStream())
                using (FileStream fs = new FileStream(path, existing > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write))
                {
                    byte[] buf = new byte[1 << 20];
                    long got = 0;
                    DateTime last = DateTime.Now;
                    while (true)
                    {
                        if (cancel) { Log("已取消下载 " + Path.GetFileName(path)); return; }
                        int n = s.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        fs.Write(buf, 0, n);
                        got += n;
                        if ((DateTime.Now - last).TotalMilliseconds > 250)
                        {
                            last = DateTime.Now;
                            double mb = got / 1024.0 / 1024.0;
                            double sp = mb / Math.Max(0.001, (DateTime.Now - last).TotalSeconds + 0.25);
                            string pct = total > 0 ? (100.0 * (existing + got) / total).ToString("0.0") + "%" : "";
                            if (grandTotal > 0) pct = (100.0 * (baseDone + got) / grandTotal).ToString("0.0") + "%";
                            SetBar(total > 0 ? (int)(100.0 * (existing + got) / total) : 0);
                            SetFileText(Path.GetFileName(path) + "  " + mb.ToString("0.0") + " MB  " + pct);
                        }
                    }
                }
            }
            Log("完成 " + Path.GetFileName(path));
        }
    }
}
