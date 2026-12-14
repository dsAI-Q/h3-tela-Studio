// RefModDialog.cs - 把参考图固化成 RefMod 文件（tela refmod）
// RefMod 是原生"参考调制"，比每次丢参考图更稳，也能和局部重绘叠加。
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
    public class RefModDialog : Form
    {
        string telaExe, modelsDir, vramBudget;
        ListBox lst;
        TextBox txtName;
        ComboBox cboDtype;
        NumericUpDown numStrength;
        Button btnAdd, btnClear, btnBuild, btnClose;
        RichTextBox txtLog;
        Label lblState;
        Thread worker;
        volatile bool busy;

        /// <summary>成功生成的 refmod 名字（不含目录、不含扩展名）。</summary>
        public string BuiltName = "";
        /// <summary>成功生成后的完整路径。</summary>
        public string BuiltPath = "";

        public RefModDialog(string tela, string models, string vram = "")
        {
            telaExe = tela ?? "";
            modelsDir = models ?? "";
            vramBudget = vram ?? "";

            Text = "生成 RefMod（把参考图固化成角色调制）";
            ClientSize = new Size(720, 560);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = Color.FromArgb(245, 247, 247);

            Label l1 = new Label();
            l1.Text = "参考图（1~4 张，同一角色不同角度最好）";
            l1.SetBounds(12, 10, 400, 20);
            Controls.Add(l1);

            lst = new ListBox();
            lst.SetBounds(12, 32, 696, 110);
            lst.HorizontalScrollbar = true;
            Controls.Add(lst);

            btnAdd = new Button();
            btnAdd.Text = "添加图片…";
            btnAdd.SetBounds(12, 148, 100, 28);
            btnAdd.Click += delegate
            {
                OpenFileDialog d = new OpenFileDialog();
                d.Filter = "图片|*.png;*.jpg;*.jpeg;*.webp;*.bmp";
                d.Multiselect = true;
                if (d.ShowDialog(this) != DialogResult.OK) return;
                foreach (string f in d.FileNames)
                    if (lst.Items.Count < 4) lst.Items.Add(f);
            };
            Controls.Add(btnAdd);

            btnClear = new Button();
            btnClear.Text = "清空";
            btnClear.SetBounds(120, 148, 70, 28);
            btnClear.Click += delegate { lst.Items.Clear(); };
            Controls.Add(btnClear);

            Label l2 = new Label();
            l2.Text = "名字（英文/数字）";
            l2.SetBounds(206, 153, 120, 20);
            Controls.Add(l2);

            txtName = new TextBox();
            txtName.SetBounds(326, 150, 150, 24);
            txtName.Text = "char_" + DateTime.Now.ToString("MMddHHmm");
            Controls.Add(txtName);

            Label l3 = new Label();
            l3.Text = "精度";
            l3.SetBounds(490, 153, 40, 20);
            Controls.Add(l3);

            cboDtype = new ComboBox();
            cboDtype.SetBounds(528, 150, 70, 24);
            cboDtype.DropDownStyle = ComboBoxStyle.DropDownList;
            cboDtype.Items.AddRange(new object[] { "f16", "bf16", "f32" });
            cboDtype.SelectedIndex = 0;
            Controls.Add(cboDtype);

            Label l4 = new Label();
            l4.Text = "强度";
            l4.SetBounds(608, 153, 40, 20);
            Controls.Add(l4);

            numStrength = new NumericUpDown();
            numStrength.SetBounds(644, 150, 64, 24);
            numStrength.DecimalPlaces = 2;
            numStrength.Increment = 0.1m;
            numStrength.Minimum = 0.1m;
            numStrength.Maximum = 2m;
            numStrength.Value = 1m;
            Controls.Add(numStrength);

            lblState = new Label();
            lblState.SetBounds(12, 184, 696, 20);
            lblState.ForeColor = Color.Gray;
            lblState.Text = "生成的 .safetensors 会存到 模型目录\\refmods\\，之后在 Ref2VA 页选它就行。";
            Controls.Add(lblState);

            btnBuild = new Button();
            btnBuild.Text = "开始生成 RefMod";
            btnBuild.SetBounds(12, 212, 160, 32);
            btnBuild.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            btnBuild.BackColor = Color.FromArgb(22, 130, 110);
            btnBuild.ForeColor = Color.White;
            btnBuild.Click += delegate { Build(); };
            Controls.Add(btnBuild);

            txtLog = new RichTextBox();
            txtLog.SetBounds(12, 254, 696, 250);
            txtLog.ReadOnly = true;
            txtLog.BackColor = Color.FromArgb(18, 24, 26);
            txtLog.ForeColor = Color.FromArgb(210, 235, 235);
            txtLog.Font = new Font("Consolas", 9f);
            Controls.Add(txtLog);
            DarkScroll.Attach(txtLog);

            btnClose = new Button();
            btnClose.Text = "关闭";
            btnClose.SetBounds(618, 514, 90, 32);
            btnClose.Click += delegate { Close(); };
            Controls.Add(btnClose);
            // 生成期间别让窗口被 X 关掉：后台 tela refmod 还在跑，关了看不见结果也停不下来
            FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (busy)
                {
                    e.Cancel = true;
                    Log("正在生成 RefMod，请等它完成（完成后可以关闭）…");
                }
            };

            Log("说明：RefMod = 把参考图编码成可复用的「角色调制」文件（v1~v5 格式）。");
            Log("好处：不用每次重编码参考图，能和局部重绘/长视频叠加；坏处：换角色要重新生成一个。");
            ShowExisting();
        }

        void ShowExisting()
        {
            try
            {
                string dir = Path.Combine(modelsDir, "refmods");
                if (!Directory.Exists(dir)) return;
                string[] fs = Directory.GetFiles(dir, "*.safetensors");
                if (fs.Length == 0) return;
                Log("已经有的 RefMod（" + fs.Length + " 个）：");
                foreach (string f in fs)
                    Log("  " + Path.GetFileNameWithoutExtension(f) + "　" + (new FileInfo(f).Length / 1024) + " KB");
            }
            catch { }
        }

        void Build()
        {
            if (busy) return;
            if (lst.Items.Count == 0) { Log("先添加至少一张参考图"); return; }
            if (telaExe.Length == 0 || !File.Exists(telaExe)) { Log("tela.exe 路径不对：" + telaExe); return; }
            string name = txtName.Text.Trim();
            foreach (char c in name)
                if (c > 127) { Log("名字只能用英文/数字（中文名 tela 读不了）"); return; }
            if (name.Length == 0) { Log("名字不能为空"); return; }
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains(".."))
            { Log("名字里有不能做文件名的字符（如 \\ / : * ? \" < > |），换一个"); return; }

            busy = true;
            btnBuild.Enabled = false;
            string dtype = cboDtype.SelectedItem.ToString();
            string strengthText = numStrength.Value.ToString("0.00");   // 控件值在 UI 线程取好，别让子线程读

            worker = new Thread(delegate ()
            {
                try
                {
                    List<string> tempRefs = new List<string>();
                    StringBuilder args = new StringBuilder("refmod");
                    foreach (object o in lst.Items)
                    {
                        string note;
                        string safe = Core.SafePath(o.ToString(), out note);
                        if (note.Length > 0) Log(note);
                        if (safe != o.ToString()) tempRefs.Add(safe);
                        args.Append(" --ref \"").Append(safe).Append("\"");
                    }
                    args.Append(" -o \"").Append(name).Append("\"");
                    args.Append(" --models \"").Append(modelsDir).Append("\"");
                    args.Append(" --dtype ").Append(dtype);
                    if (vramBudget.Length > 0) args.Append(" --vram-budget \"").Append(vramBudget).Append("\"");

                    Log("运行：tela " + args.ToString().Substring(6));
                    DateTime t0 = DateTime.Now;
                    string output;
                    int code = Core.RunTool(telaExe, args.ToString(), 600000, out output);
                    if (output.Length > 0) Log(output.Trim());
                    double sec = (DateTime.Now - t0).TotalSeconds;

                    string path = Path.Combine(modelsDir, "refmods", name + ".safetensors");
                    if (code == 0 && File.Exists(path))
                    {
                        BuiltName = name;
                        BuiltPath = path;
                        Log("完成：" + path + "（" + (new FileInfo(path).Length / 1024) + " KB，" + sec.ToString("0.0") + " 秒）");
                        Log("回到 Ref2VA 页选「" + name + "」，强度用 " + strengthText);
                        try { BeginInvoke((Action)delegate { lblState.ForeColor = Color.FromArgb(20, 110, 60); lblState.Text = "已生成：" + name + "（可以关了）"; }); } catch { }
                    }
                    else
                    {
                        string hint = "常见原因：参考图路径含中文、磁盘满、名字已存在。";
                        if (output.IndexOf("out of memory", StringComparison.OrdinalIgnoreCase) >= 0
                            || output.IndexOf("preflight", StringComparison.OrdinalIgnoreCase) >= 0)
                            hint = "显存不够：别的程序或另一个 tela 进程占着显存。关掉占显存的程序、等出片任务跑完再试，"
                                 + "或在主界面把「显存预算」调低。";
                        Log("失败（退出码 " + code + "）。" + hint);
                        try { BeginInvoke((Action)delegate { lblState.ForeColor = Color.FromArgb(190, 40, 40); lblState.Text = "生成失败，看下面日志"; }); } catch { }
                    }
                    foreach (string t in tempRefs) { try { if (File.Exists(t)) File.Delete(t); } catch { } }
                }
                catch (Exception ex) { Log("出错：" + ex.Message); }
                finally
                {
                    busy = false;
                    try { BeginInvoke((Action)delegate { btnBuild.Enabled = true; }); } catch { }
                }
            });
            worker.IsBackground = true;
            worker.Start();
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
