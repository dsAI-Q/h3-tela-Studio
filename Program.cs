// Program.cs - 入口
using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace TelaStudio
{
    static class Program
    {
        [DllImport("kernel32.dll")]
        static extern bool AttachConsole(int dwProcessId);

        [DllImport("kernel32.dll")]
        static extern bool AllocConsole();

        // 让窗口按物理像素排版：不声明 DPI 感知时，150% 缩放下 Windows 会把 1340×940
        // 的界面放大到 2000×1410，小屏用户底部会跑到屏幕外。
        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch { }
            // 先开 TLS 1.2/1.3：GitHub 只收 1.2+，不开就是「未能创建 SSL/TLS 安全通道」
            EnvCheck.EnableModernTls();

            // --dl-test <url>：只取前 2 MB，验证 HTTPS 通不通（排查下载问题用）
            if (args.Length > 0 && args[0] == "--dl-test")
            {
                if (!AttachConsole(-1)) AllocConsole();
                FixConsoleEncoding();
                string u = Arg(args, "--url", "");
                if (u.Length == 0) u = "https://github.com/sfumato-ai/tela/releases/latest/download/tela-windows-x86_64.zip";
                Console.WriteLine("测试：" + u);
                string r = EnvCheck.ProbeHttps(u);
                Console.WriteLine(r);
                Console.Out.Flush();
                Environment.Exit(r.StartsWith("OK") ? 0 : 1);
            }

            // --vig-probe <video>：数源视频帧数，并算出 Viggle 能跑多少帧（排查帧数不匹配用）
            if (args.Length > 0 && args[0] == "--vig-probe")
            {
                if (!AttachConsole(-1)) AllocConsole();
                FixConsoleEncoding();
                string vp = Arg(args, "--url", "");
                string wantS = Arg(args, "--want", "124");
                int want;
                if (!int.TryParse(wantS, out want)) want = 124;
                double sec;
                int n = EnvFixer.VideoFrameCount(vp, out sec);
                int fit = Core.FitViggleFrames(want, n);
                Console.WriteLine("源视频：" + vp);
                Console.WriteLine("帧数=" + n + "　时长=" + sec.ToString("0.00") + " 秒");
                Console.WriteLine("请求 " + want + " 帧 → 实际可跑 " + fit + " 帧（"
                    + (fit > 0 ? Core.FramesToSeconds(fit).ToString("0.00") + " 秒" : "源视频太短") + "）");
                Console.Out.Flush();
                Environment.Exit(fit > 0 ? 0 : 1);
            }

            if (args.Length > 0 && args[0] == "--selftest")
            {
                if (!AttachConsole(-1)) AllocConsole();
                FixConsoleEncoding();
                int rc = SelfTest.Run();
                Console.WriteLine(rc == 0 ? "SELFTEST OK" : "SELFTEST FAILED");
                Console.Out.Flush();
                Environment.Exit(rc);
            }

            // --env：命令行出环境报告（排查问题、贴给作者看）
            if (args.Length > 0 && args[0] == "--env")
            {
                if (!AttachConsole(-1)) AllocConsole();
                FixConsoleEncoding();
                string tela = Arg(args, "--tela", AppInfo.DefaultTelaExe);
                string models = Arg(args, "--models", AppInfo.DefaultModels);
                EnvReport rep = EnvCheck.Run(tela, models);
                Console.WriteLine(rep.ToText());
                Console.Out.Flush();
                Environment.Exit(rep.HasFatal ? 1 : 0);
            }

            // --env-fix：命令行把缺的环境（ffmpeg / VC++）装掉，再复检
            if (args.Length > 0 && args[0] == "--env-fix")
            {
                if (!AttachConsole(-1)) AllocConsole();
                FixConsoleEncoding();
                string tela = Arg(args, "--tela", AppInfo.DefaultTelaExe);
                string models = Arg(args, "--models", AppInfo.DefaultModels);
                EnvReport rep = EnvCheck.Run(tela, models);
                Console.WriteLine(rep.ToText());
                System.Collections.Generic.List<EnvFix> todo = rep.PendingFixes();
                foreach (EnvFix f in todo)
                {
                    if (f == EnvFix.Ffmpeg)
                        EnvFixer.InstallFfmpeg(delegate(string s) { Console.WriteLine("  " + s); }, null);
                    else if (f == EnvFix.VcRedist)
                        EnvFixer.InstallVcRedist(delegate(string s) { Console.WriteLine("  " + s); });
                    else if (f == EnvFix.Tela || f == EnvFix.Models)
                        Console.WriteLine("  跳过（大文件请在界面里点「下载…」）：" + f);
                    else
                        Console.WriteLine("  跳过（只能人工处理）：" + f);
                }
                rep = EnvCheck.Run(tela, models);
                Console.WriteLine("--- 装完再检测 ---");
                Console.WriteLine(rep.ToText());
                Console.Out.Flush();
                Environment.Exit(rep.HasFatal ? 1 : 0);
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // 界面线程出异常时别弹系统框卡死：写到程序目录，方便排查
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e)
            {
                try { System.IO.File.WriteAllText(System.IO.Path.Combine(AppInfo.AppDir, "last-error.txt"), e.Exception.ToString()); }
                catch { }
                try { Console.WriteLine(e.Exception.ToString()); } catch { }
            };

            MainForm form = new MainForm();
            ParseAutoRun(args, form);
            // 不带 --auto-run 也可以指定路径：做快捷方式换目录时有用
            string telaOpt = Arg(args, "--tela", "");
            string modelsOpt = Arg(args, "--models", "");
            if (telaOpt.Length > 0) form.SetTelaPath(telaOpt);
            if (modelsOpt.Length > 0) form.SetModelsPath(modelsOpt);
            // 支持逗号串，例如 --tab inpaint,ref2va：按顺序切一遍，
            // 用来复现「切进局部重绘页再切回来」的参数还原
            string tabOpt = Arg(args, "--tab", "");
            if (tabOpt.Length > 0)
            {
                foreach (string t in tabOpt.Split(','))
                {
                    string one = t.Trim();
                    if (one.Length > 0) form.ShowTab(one);
                }
            }
            // 开发/支持用：不开跑也能把源视频塞进 Viggle 页，看帧数读数
            string vigSrcOpt = Arg(args, "--vig-src", "");
            if (vigSrcOpt.Length > 0) form.SetVigSrc(vigSrcOpt);
            // 开发用：打完当前参数就退出，不建窗口（回归验证用）
            if (Arg(args, "--print-preset", "0") == "1")
            {
                Console.WriteLine(form.DiagPreset());
                Console.WriteLine("viggle_src_frames=" + form.VigSrcFrames);
                return;
            }

            bool created;
            // 开发用：exe 名字带 .next 时用独立的单例名，主程序正在跑也能并行开一个测界面
            string mutexName = "tela-Studio_SingleInstance_v1";
            try
            {
                if (System.IO.Path.GetFileName(System.Reflection.Assembly.GetExecutingAssembly().Location)
                    .IndexOf(".next", StringComparison.OrdinalIgnoreCase) >= 0)
                    mutexName += "_next";
            }
            catch { }
            using (Mutex mutex = new Mutex(true, mutexName, out created))
            {
                if (!created)
                {
                    MessageBox.Show("tela-Studio 已经在运行了。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                if (Arg(args, "--dump-layout", "") == "1")
                {
                    form.Show();
                    System.Windows.Forms.Application.DoEvents();
                    System.Threading.Thread.Sleep(600);
                    System.Windows.Forms.Application.DoEvents();
                    System.Text.StringBuilder sb = new System.Text.StringBuilder();
                    sb.AppendLine("client " + form.ClientSize);
                    sb.AppendLine("diag " + form.DiagLayout());
                    foreach (System.Windows.Forms.Control c in MainForm.Kids(form))
                        Dump(c, sb, 0);
                    System.IO.File.WriteAllText(@"E:\h3-tela\build\layout.txt", sb.ToString(), new System.Text.UTF8Encoding(false));
                    form.Close();
                    return;
                }
                // 开发用：--shot 文件.png → 显示窗口、等布局稳定、截图后自己退出（不用外部截图工具）
                string shotPath = Arg(args, "--shot", "");
                if (shotPath.Length > 0)
                {
                    string sz = Arg(args, "--size", "");
                    if (sz.Length > 0)
                    {
                        string[] ab = sz.ToLower().Split('x');
                        int sw, sh;
                        if (ab.Length == 2 && int.TryParse(ab[0], out sw) && int.TryParse(ab[1], out sh))
                            form.SetClientSizeForTest(sw, sh);
                    }
                    form.Show();
                    System.Windows.Forms.Application.DoEvents();
                    System.Threading.Thread.Sleep(900);
                    System.Windows.Forms.Application.DoEvents();
                    // --size2：显示之后再改一次尺寸，验证「拖动窗口时」的重排
                    string sz2 = Arg(args, "--size2", "");
                    if (sz2.Length > 0)
                    {
                        string[] ab2 = sz2.ToLower().Split('x');
                        int sw2, sh2;
                        if (ab2.Length == 2 && int.TryParse(ab2[0], out sw2) && int.TryParse(ab2[1], out sh2))
                        {
                            form.SetClientSizeForTest(sw2, sh2);
                            System.Windows.Forms.Application.DoEvents();
                            System.Threading.Thread.Sleep(700);
                            System.Windows.Forms.Application.DoEvents();
                        }
                    }
                    SaveShot(form, shotPath);
                    form.Close();
                    return;
                }
                Application.Run(form);
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr h, out RECT r);
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct RECT { public int L, T, R, B; }

        static void SaveShot(System.Windows.Forms.Form f, string path)
        {
            RECT r;
            GetWindowRect(f.Handle, out r);
            int w = r.R - r.L, h = r.B - r.T;
            if (w <= 0 || h <= 0) return;
            using (System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(w, h))
            {
                using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(bmp))
                {
                    IntPtr dc = g.GetHdc();
                    PrintWindow(f.Handle, dc, 2);
                    g.ReleaseHdc(dc);
                }
                bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        static string Arg(string[] a, string name, string def)
        {
            for (int i = 0; i < a.Length - 1; i++)
                if (a[i] == name) return a[i + 1];
            return def;
        }

        static void Dump(System.Windows.Forms.Control c, System.Text.StringBuilder sb, int depth)
        {
            if (depth > 3) return;
            string txt = "";
            try { txt = (c.Text ?? "").Replace("\r", " ").Replace("\n", " "); } catch { }
            if (txt.Length > 18) txt = txt.Substring(0, 18);
            sb.AppendLine(new string(' ', depth * 2) + c.GetType().Name + " " + c.Name + " [" + c.Bounds + "] '" + txt + "'"
                + " vis=" + c.Visible + " en=" + c.Enabled + " bk=" + c.BackColor.ToArgb().ToString("X6") + " fc=" + c.ForeColor.ToArgb().ToString("X6")
                + " hd=" + c.IsHandleCreated + " f=" + (int)(c.Font.Size * 10) + " pv=" + c.Parent.GetType().Name
                + " scr=" + c.PointToScreen(System.Drawing.Point.Empty) + " z=" + c.Parent.Controls.GetChildIndex(c));
            foreach (System.Windows.Forms.Control k in MainForm.Kids(c)) Dump(k, sb, depth + 1);
        }

        /// <summary>开关型参数（不带值），如 --facefix。</summary>
        static bool HasFlag(string[] a, string name)
        {
            foreach (string s in a) if (s == name) return true;
            return false;
        }

        /// <summary>
        /// 输出被重定向到文件时用 UTF-8，避免中文按 GBK 写出去变乱码
        /// （直接跑在 cmd 里时保持控制台代码页，中文照样正常）。
        /// </summary>
        static void FixConsoleEncoding()
        {
            try
            {
                System.Reflection.PropertyInfo p = typeof(Console).GetProperty("IsOutputRedirected");
                bool redir = p != null && (bool)p.GetValue(null, null);
                if (redir) Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            }
            catch { }
        }

        static bool ParseAutoRun(string[] a, MainForm f)
        {
            bool on = false;
            foreach (string s in a) if (s == "--auto-run") on = true;
            if (!on) return false;

            f.AutoRun = true;
            f.AutoMode = Arg(a, "--mode", "ref2va");
            f.AutoPrompt = Arg(a, "--prompt", "");
            string refs = Arg(a, "--refs", "");
            f.AutoRefs = refs.Length == 0 ? new string[0] : refs.Split(';');
            string rv = Arg(a, "--refvideos", "");
            f.AutoRefVideos = rv.Length == 0 ? new string[0] : rv.Split(';');
            string ra = Arg(a, "--refaudios", "");
            f.AutoRefAudios = ra.Length == 0 ? new string[0] : ra.Split(';');
            f.AutoFirst = Arg(a, "--first", "");
            f.AutoLast = Arg(a, "--last", "");
            int v;
            if (int.TryParse(Arg(a, "--w", "0"), out v)) f.AutoW = v;
            if (int.TryParse(Arg(a, "--h", "0"), out v)) f.AutoH = v;
            if (int.TryParse(Arg(a, "--steps", "0"), out v)) f.AutoSteps = v;
            if (int.TryParse(Arg(a, "--sec-ms", "0"), out v)) f.AutoSecMilli = v;
            f.AutoLora = Arg(a, "--lora", "");
            f.AutoSampler = Arg(a, "--sampler", "");
            double d;
            if (double.TryParse(Arg(a, "--cfg", "0"), out d)) f.AutoCfg = d;
            if (int.TryParse(Arg(a, "--crf", "0"), out v)) f.AutoCrf = v;
            f.AutoOut = Arg(a, "--out", "");
            f.AutoCanvas = Arg(a, "--canvas", "");
            f.AutoMask = Arg(a, "--mask", "");
            double d2;
            if (double.TryParse(Arg(a, "--denoise", "0.6"), out d2)) f.AutoDenoise = d2;
            f.AutoFaceFix = HasFlag(a, "--facefix");
            f.AutoDiffDiff = HasFlag(a, "--diff-diffusion");
            f.AutoRefMod = Arg(a, "--refmod", "");
            f.AutoShotsFile = Arg(a, "--shots", "");
            f.AutoAspect = Arg(a, "--aspect", "");
            double dMP;
            if (double.TryParse(Arg(a, "--mp", "0"), out dMP)) f.AutoMP = dMP;
            // Viggle 视频编辑
            f.AutoVigSrc = Arg(a, "--vig-src", "");
            string vrefs = Arg(a, "--vig-refs", "");
            f.AutoVigRefs = vrefs.Length == 0 ? new string[0] : vrefs.Split(';');
            f.AutoVigPins = Arg(a, "--vig-pins", "");
            f.AutoVigEdit = HasFlag(a, "--vig-edit");

            string tela = Arg(a, "--tela", "");
            string models = Arg(a, "--models", "");
            if (tela.Length > 0) f.SetTelaPath(tela);
            if (models.Length > 0) f.SetModelsPath(models);
            return true;
        }
    }
}
