// PullDialog.cs - tela pull 配方下载（0.5.26 起引擎自带按配方拉权重并校验 sha256）
// 为什么不复用 ModelDownloadForm：那个是按单个文件给直链的；pull 是引擎自己按 presets/recipes.json
// 拉一整套（DiT + 文本编码器 + VAE）并逐个校验，语义完全不同，混在一起只会让人看不懂。
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace TelaStudio
{
    public class PullDialog : Form
    {
        readonly string exe, modelsDir;
        TextBox txtRecipe, txtMirror, txtOut;
        CheckBox chkGpuAuto;
        Button btnList, btnGo, btnStop;
        Process proc;

        public PullDialog(string exePath, string modelsDir)
        {
            exe = exePath ?? "";
            this.modelsDir = modelsDir ?? "";
            Text = "配方下载（tela pull）";
            ClientSize = new Size(820, 520);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            BackColor = Color.White;

            Label t = new Label();
            t.Text = "按引擎自带的配方整套拉权重（DiT + 文本编码器 + VAE），下完逐个校验 sha256。整套动辄几十 GB，先看清体积再点。";
            t.SetBounds(12, 10, 790, 20);
            Controls.Add(t);

            Label r1 = new Label(); r1.Text = "配方名"; r1.SetBounds(12, 42, 50, 20);
            Controls.Add(r1);
            txtRecipe = new TextBox(); txtRecipe.SetBounds(62, 40, 180, 24);
            txtRecipe.Text = "ref2va";
            Controls.Add(txtRecipe);

            chkGpuAuto = new CheckBox();
            chkGpuAuto.Text = "按本机显卡自动挑量化档（--gpu auto）";
            chkGpuAuto.SetBounds(252, 40, 300, 24);
            chkGpuAuto.Checked = true;
            Controls.Add(chkGpuAuto);

            Label m1 = new Label(); m1.Text = "HF 镜像（可选）"; m1.SetBounds(560, 42, 100, 20);
            Controls.Add(m1);
            txtMirror = new TextBox(); txtMirror.SetBounds(660, 40, 148, 24);
            Controls.Add(txtMirror);

            btnList = new Button(); btnList.Text = "列出配方"; btnList.SetBounds(12, 72, 90, 28);
            btnList.Click += delegate { Run("pull --list", false); };
            Controls.Add(btnList);

            btnGo = new Button(); btnGo.Text = "开始下载"; btnGo.SetBounds(110, 72, 90, 28);
            btnGo.Click += delegate { StartPull(); };
            Controls.Add(btnGo);

            btnStop = new Button(); btnStop.Text = "停止"; btnStop.SetBounds(208, 72, 60, 28);
            btnStop.Enabled = false;
            btnStop.Click += delegate { try { if (proc != null && !proc.HasExited) proc.Kill(); } catch { } };
            Controls.Add(btnStop);

            Label d1 = new Label();
            d1.ForeColor = Color.Gray;
            d1.SetBounds(280, 74, 530, 40);
            d1.Text = "下到：" + modelsDir + "\r\n下载期间别关这个窗口；中断后重跑同一个配方会跳过已校验的文件。";
            Controls.Add(d1);

            txtOut = new TextBox();
            txtOut.SetBounds(12, 116, 796, 390);
            txtOut.Multiline = true;
            txtOut.ReadOnly = true;
            txtOut.ScrollBars = ScrollBars.Both;
            txtOut.WordWrap = false;
            txtOut.BackColor = Color.FromArgb(14, 20, 27);
            txtOut.ForeColor = Color.FromArgb(210, 235, 235);
            txtOut.Font = new Font("Consolas", 9f);
            Controls.Add(txtOut);

            FormClosing += delegate { try { if (proc != null && !proc.HasExited) proc.Kill(); } catch { } };
        }

        void Append(string s)
        {
            if (IsDisposed) return;
            if (InvokeRequired) { BeginInvoke((Action)delegate { Append(s); }); return; }
            txtOut.AppendText(s + Environment.NewLine);
        }

        void StartPull()
        {
            string recipe = txtRecipe.Text.Trim();
            if (recipe.Length == 0) { MessageBox.Show(this, "先填配方名（点「列出配方」看有哪些）", "提示"); return; }
            foreach (char c in recipe)
                if (!(char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.'))
                { MessageBox.Show(this, "配方名只能是字母数字和 _ - .", "提示"); return; }

            DialogResult dr = MessageBox.Show(this,
                "要把配方「" + recipe + "」整套下到：\r\n" + modelsDir + "\r\n\r\n"
                + "整套可能几十 GB，中途会占满磁盘和带宽。确定开始？",
                "确认下载", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (dr != DialogResult.Yes) return;

            string args = "pull " + recipe + " --models \"" + modelsDir + "\"";
            if (chkGpuAuto.Checked) args += " --gpu auto";
            args += " --yes";
            Run(args, true);
        }

        void Run(string args, bool useMirror)
        {
            if (proc != null && !proc.HasExited) { MessageBox.Show(this, "上一个命令还在跑", "提示"); return; }
            if (!File.Exists(exe)) { MessageBox.Show(this, "找不到 tela.exe", "提示"); return; }

            ProcessStartInfo si = new ProcessStartInfo(exe, args);
            si.UseShellExecute = false;
            si.CreateNoWindow = true;
            si.WorkingDirectory = Path.GetDirectoryName(exe);
            si.RedirectStandardOutput = true;
            si.RedirectStandardError = true;
            si.StandardOutputEncoding = Encoding.UTF8;
            si.StandardErrorEncoding = Encoding.UTF8;
            string mirror = txtMirror.Text.Trim();
            if (useMirror && mirror.Length > 0) si.EnvironmentVariables["HF_ENDPOINT"] = mirror;

            Append("$ tela " + args);
            proc = new Process();
            proc.StartInfo = si;
            proc.OutputDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) Append(e.Data); };
            proc.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) Append(e.Data); };
            try
            {
                proc.Start();
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
            }
            catch (Exception ex)
            {
                Append("启动失败：" + ex.Message);
                proc = null;
                return;
            }
            btnList.Enabled = false; btnGo.Enabled = false; btnStop.Enabled = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { proc.WaitForExit(); } catch { }
                int code = -1;
                try { code = proc.ExitCode; } catch { }
                Append("—— 结束，退出码 " + code + " ——");
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        btnList.Enabled = true; btnGo.Enabled = true; btnStop.Enabled = false;
                    });
                }
                catch { }
            });
        }
    }
}
