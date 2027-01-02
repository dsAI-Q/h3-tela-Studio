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
                int rc;
                try { rc = SelfTest.Run(); }
                catch (Exception ex)
                {
                    // 未捕获异常时 .NET 打印 ex.ToString() 可能二次失败，终端上只剩一句
                    // 「Exception.ToString() 失败」，根本看不出坏在哪；这里逐项打印。
                    Console.WriteLine("SELFTEST CRASH: " + (ex.GetType().FullName ?? "?"));
                    Console.WriteLine("MESSAGE: " + (ex.Message ?? ""));
                    Console.WriteLine("STACK: " + (ex.StackTrace ?? ""));
                    Exception inner = ex.InnerException;
                    int depth = 0;
                    while (inner != null && depth++ < 5)
                    {
                        Console.WriteLine("INNER " + depth + ": " + (inner.GetType().FullName ?? "?") + " " + (inner.Message ?? ""));
                        inner = inner.InnerException;
                    }
                    Console.Out.Flush();
                    Environment.Exit(2);
                    return;
                }
                Console.WriteLine(rc == 0 ? "SELFTEST OK" : "SELFTEST FAILED");
                Console.Out.Flush();
                Environment.Exit(rc);
            }

            // --plato-check [--models 目录]：体检小编码器和 Plato Key（维度、schema、能不能配对）
            if (args.Length > 0 && args[0] == "--plato-check")
            {
                if (!AttachConsole(-1)) AllocConsole();
                FixConsoleEncoding();
                Environment.Exit(PlatoKeyCheck(Arg(args, "--models", AppInfo.DefaultModels), Arg(args, "--out", "")));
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
            // 开发用：验证「在生成页配好参数 → 切到队列页 → 加入队列」
            string diagQueue = Arg(args, "--diag-queue", "");
            if (diagQueue.Length > 0)
            {
                Console.WriteLine(form.DiagQueueAdd(diagQueue, "队列自检：一只橘猫在窗台晒太阳"));
                return;
            }
            // 开发用：走真实的画幅下拉/宽高 Value 改动，打印 MAGI-2 尺寸联动结果
            if (Arg(args, "--diag-magi2-ui", "") == "1")
            {
                Console.WriteLine(form.DiagMagi2UiSizes());
                return;
            }
            string diagMagi2Audio = Arg(args, "--diag-magi2-audio", "");
            if (diagMagi2Audio.Length > 0)
            {
                Console.WriteLine(form.DiagMagi2AudioEncode(diagMagi2Audio));
                return;
            }
            // 开发用：真的从界面走一次 MAGI-2（可带 Refiner 二采），跑完把结论写文件并退出。
            // 先做一遍预检：参数不对就直接写结果退出，别让校验弹窗把无人值守的测试卡住。
            string magi2Run = Arg(args, "--magi2-run-test", "");
            if (magi2Run.Length > 0)
            {
                if (!AttachConsole(-1)) AllocConsole();
                FixConsoleEncoding();
                string m2out = Arg(args, "--magi2-out", "");
                form.Show();
                System.Windows.Forms.Application.DoEvents();
                System.Threading.Thread.Sleep(600);
                form.ShowTab("magi2");
                System.Windows.Forms.Application.DoEvents();
                System.Threading.Thread.Sleep(400);
                // 参数必须在 Show 之后再摆：窗体 Load 时会 ApplySession() 把上次填的东西套回来，
                // 先摆的话提示词会被清空，开跑时弹出「先写 MAGI-2 的提示词」把无人值守测试卡死。
                // 预检也放到后面，检的才是真正要跑的那份界面状态。
                form.SetMagi2PathsForTest(Arg(args, "--magi2-root", ""), Arg(args, "--magi2-exe", ""));
                form.SetMagi2RunParamsForTest(magi2Run, Arg(args, "--magi2-size", ""),
                    Arg(args, "--magi2-steps", "6"), Arg(args, "--magi2-seed", "-1"),
                    Arg(args, "--magi2-sec", "1"), Arg(args, "--magi2-refiner", "0") == "1",
                    Arg(args, "--magi2-ref-scale", "trained"), Arg(args, "--magi2-ref-noise", "220"),
                    Arg(args, "--magi2-ref-dir", ""), Arg(args, "--magi2-ref-lora", ""),
                    Arg(args, "--magi2-ref-python", ""), Arg(args, "--magi2-ref-auto", "1") == "1");
                string m2pre = form.DiagMagi2Preflight();
                if (!m2pre.StartsWith("ok", StringComparison.Ordinal))
                {
                    string bad = "preflight=" + m2pre;
                    if (m2out.Length > 0) { try { System.IO.File.WriteAllText(m2out, bad, new System.Text.UTF8Encoding(false)); } catch { } }
                    Console.WriteLine(bad);
                    Console.Out.Flush();
                    return;
                }
                form.StartMagi2ForTest();
                bool m2done = form.WaitForWorkerForTest(3600000);
                string m2res = "done=" + m2done + Environment.NewLine + form.DiagMagi2RunResult();
                if (m2out.Length > 0) { try { System.IO.File.WriteAllText(m2out, m2res, new System.Text.UTF8Encoding(false)); } catch { } }
                Console.WriteLine(m2res);
                Console.Out.Flush();
                form.Close();
                return;
            }
            // 开发用：只跑第二步（等价于点「只精修上次原片」），跑完把结论写文件并退出。
            // 参数同样要在 Show 之后再摆：窗体 Load 时 ApplySession 会把上次填的东西套回来。
            string magi2RefOnly = Arg(args, "--magi2-refine-only-test", "");
            if (magi2RefOnly.Length > 0)
            {
                if (!AttachConsole(-1)) AllocConsole();
                FixConsoleEncoding();
                string ro = Arg(args, "--magi2-out", "");
                form.Show();
                System.Windows.Forms.Application.DoEvents();
                System.Threading.Thread.Sleep(600);
                form.ShowTab("magi2");
                System.Windows.Forms.Application.DoEvents();
                System.Threading.Thread.Sleep(400);
                form.SetMagi2PathsForTest(Arg(args, "--magi2-root", ""), Arg(args, "--magi2-exe", ""));
                int rnoise = 220;
                int.TryParse(Arg(args, "--magi2-ref-noise", "220"), out rnoise);
                form.SetMagi2RefinerForTest(true, Arg(args, "--magi2-ref-scale", "trained"), rnoise,
                    Arg(args, "--magi2-ref-dir", ""), Arg(args, "--magi2-ref-lora", ""),
                    Arg(args, "--magi2-ref-python", ""));
                form.StartMagi2RefineOnlyForTest();
                bool rdone = form.WaitForWorkerForTest(3600000);
                string rres = "done=" + rdone + Environment.NewLine + form.DiagMagi2RunResult();
                if (ro.Length > 0) { try { System.IO.File.WriteAllText(ro, rres, new System.Text.UTF8Encoding(false)); } catch { } }
                Console.WriteLine(rres);
                Console.Out.Flush();
                form.Close();
                return;
            }
            // 开发用：把一个文件导入素材库（不建窗口，方便脚本核对）
            string importAsset = Arg(args, "--import-asset", "");
            if (importAsset.Length > 0)
            {
                string aerr;
                AssetItem ai = AssetLibrary.Import(AssetLibrary.DefaultRoot, importAsset, out aerr);
                Console.WriteLine(ai != null ? ("asset=" + ai.Path + "|id=" + ai.Id + "|kind=" + ai.Kind + "|bytes=" + ai.Bytes) : ("asset error=" + aerr));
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
                    string dsz = Arg(args, "--size", "");
                    if (dsz.Length > 0)
                    {
                        string[] ab = dsz.ToLower().Split('x');
                        int dw, dh;
                        if (ab.Length == 2 && int.TryParse(ab[0], out dw) && int.TryParse(ab[1], out dh))
                            form.SetClientSizeForTest(dw, dh);
                    }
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
                // 开发用：--shot-plato 文件.png [--models 目录] → 截图「Plato Key 管理」对话框后退出
                string shotPk = Arg(args, "--shot-plato", "");
                if (shotPk.Length > 0)
                {
                    string pmd = Arg(args, "--models", AppInfo.DefaultModels);
                    using (PlatoKeyForm dlg = new PlatoKeyForm(pmd, "", ""))
                    {
                        dlg.Show();
                        System.Windows.Forms.Application.DoEvents();
                        System.Threading.Thread.Sleep(700);
                        System.Windows.Forms.Application.DoEvents();
                        SaveShot(dlg, shotPk);
                        dlg.Close();
                    }
                    return;
                }
                // 开发用：--shot-download 文件.png → 截图「下载」对话框后退出
                string shotDl = Arg(args, "--shot-download", "");
                if (shotDl.Length > 0)
                {
                    using (ModelDownloadForm dlg = new ModelDownloadForm())
                    {
                        dlg.Show();
                        System.Windows.Forms.Application.DoEvents();
                        System.Threading.Thread.Sleep(500);
                        System.Windows.Forms.Application.DoEvents();
                        SaveShot(dlg, shotDl);
                        dlg.Close();
                    }
                    return;
                }
                // 开发用：--shot-neg 文件.png → 截图「反向提示词」对话框后退出
                string shotNeg = Arg(args, "--shot-neg", "");
                if (shotNeg.Length > 0)
                {
                    System.Windows.Forms.TextBox tbNeg;
                    using (System.Windows.Forms.Form f = form.BuildNegativePromptFormForShot(out tbNeg))
                    {
                        f.Show();
                        System.Windows.Forms.Application.DoEvents();
                        System.Threading.Thread.Sleep(700);
                        System.Windows.Forms.Application.DoEvents();
                        SaveShot(f, shotNeg);
                        f.Close();
                    }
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
                    // --mp：测试用，设百万像素（验证"= W×H · MP"这行排版）
                    string mpOpt = Arg(args, "--mp", "");
                    if (mpOpt.Length > 0)
                    {
                        double mv;
                        if (double.TryParse(mpOpt, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out mv))
                            form.SetMpForTest(mv);
                    }
                    form.Show();
                    System.Windows.Forms.Application.DoEvents();
                    System.Threading.Thread.Sleep(900);
                    System.Windows.Forms.Application.DoEvents();
                    // 开发用：按真实流程验证——默认页启动后再切到目标页（不能用 --tab 直接当初始页）
                    string lateTab = Arg(args, "--late-tab", "");
                    if (lateTab.Length > 0)
                    {
                        form.ShowTab(lateTab);
                        System.Windows.Forms.Application.DoEvents();
                        System.Threading.Thread.Sleep(500);
                        System.Windows.Forms.Application.DoEvents();
                    }
                    // 开发用：给 MAGI-2 页选分辨率档/画幅，验证预设联动和截图
                    string mTier = Arg(args, "--magi2-tier", "");
                    string mAspect = Arg(args, "--magi2-aspect", "");
                    if (mTier.Length > 0 || mAspect.Length > 0)
                    {
                        int mt = 0, ma = 0;
                        if (mTier.Length > 0) int.TryParse(mTier, out mt);
                        if (mAspect.Length > 0) int.TryParse(mAspect, out ma);
                        form.SetMagi2PresetForTest(mt, ma);
                        System.Windows.Forms.Application.DoEvents();
                    }
                    string msz = Arg(args, "--magi2-size", "");
                    if (msz.Length > 0)
                    {
                        string[] mab = msz.ToLower().Split('x');
                        int mmw, mmh;
                        if (mab.Length == 2 && int.TryParse(mab[0], out mmw) && int.TryParse(mab[1], out mmh))
                        {
                            form.SetMagi2CustomSizeForTest(mmw, mmh);
                            System.Windows.Forms.Application.DoEvents();
                        }
                    }
                    string mmodel = Arg(args, "--magi2-model", "");
                    if (mmodel.Length > 0) { form.SetMagi2ModelForTest(mmodel); System.Windows.Forms.Application.DoEvents(); }
                    string mte = Arg(args, "--magi2-text-encoder", "");
                    if (mte.Length > 0) { form.SetMagi2TextEncoderForTest(mte); System.Windows.Forms.Application.DoEvents(); }
                    string mimgs = Arg(args, "--magi2-images", "");
                    if (mimgs.Length > 0) form.SetMagi2ImagesForTest(mimgs.Split('|'));
                    string mvid = Arg(args, "--magi2-video", "");
                    if (mvid.Length > 0) form.SetMagi2VideoPath(mvid);
                    string maud = Arg(args, "--magi2-audio-ref", "");
                    if (maud.Length > 0) form.SetMagi2AudioRefPath(maud);
                    // 开发用：指定 MAGI-2 模型目录/引擎（.next 放在 build 目录时默认探测不到）
                    string mroot2 = Arg(args, "--magi2-root", "");
                    string mexe2 = Arg(args, "--magi2-exe", "");
                    if (mroot2.Length > 0 || mexe2.Length > 0) form.SetMagi2PathsForTest(mroot2, mexe2);
                    // 开发用：把 Refiner 二采开关和参数摆上界面（截图核对排版用）
                    if (Arg(args, "--magi2-refiner", "0") == "1")
                    {
                        int rn = 220;
                        int.TryParse(Arg(args, "--magi2-ref-noise", "220"), out rn);
                        form.SetMagi2RefinerForTest(true, Arg(args, "--magi2-ref-scale", "trained"), rn,
                            Arg(args, "--magi2-ref-dir", ""), Arg(args, "--magi2-ref-lora", ""),
                            Arg(args, "--magi2-ref-python", ""));
                        System.Windows.Forms.Application.DoEvents();
                    }
                    // 开发用：截图确认「自定义…」弹窗排版（--shot-magi2-dialog 文件.png [--shot-magi2-dialog-aspect 1]）
                    string mds = Arg(args, "--shot-magi2-dialog", "");
                    if (mds.Length > 0)
                    {
                        bool asAspect = Arg(args, "--shot-magi2-dialog-aspect", "0") == "1";
                        using (Magi2SizeDialog dlg = new Magi2SizeDialog((int)form.GetMagi2WForTest(), (int)form.GetMagi2HForTest(), asAspect))
                        {
                            dlg.Show();
                            System.Windows.Forms.Application.DoEvents();
                            System.Threading.Thread.Sleep(500);
                            System.Windows.Forms.Application.DoEvents();
                            SaveShot(dlg, mds);
                            dlg.Close();
                        }
                        System.Windows.Forms.Application.DoEvents();
                    }
                    // --focus-prompt 1 [--prompt 文本]：把焦点放进提示词框（验证聚焦描边不遮字）
                    if (Arg(args, "--focus-prompt", "") == "1")
                    {
                        string fpText = Arg(args, "--prompt", "");
                        if (fpText.Length > 0) form.SetPromptForTest(fpText);
                        form.FocusPromptForTest();
                        System.Windows.Forms.Application.DoEvents();
                        System.Threading.Thread.Sleep(250);
                        System.Windows.Forms.Application.DoEvents();
                    }
                    // 开发用：往预览框塞一张图，截图验证预览区域（不依赖 GPU）
                    string pdemo = Arg(args, "--preview-demo", "");
                    if (pdemo.Length > 0) form.ShowPreviewForTest(pdemo, "预览演示帧　1280 × 720");
                    // 开发用：验证队列页「加入队列」并让列表显示排队的条目
                    string qtest = Arg(args, "--queue-test", "");
                    if (qtest.Length > 0)
                    {
                        Console.WriteLine(form.DiagQueueAdd(qtest, "队列自检：一只橘猫在窗台晒太阳"));
                        System.Windows.Forms.Application.DoEvents();
                    }
                    // 开发用：模拟 Finish → 生成记录落盘（截图验证）
                    string hdemo = Arg(args, "--history-demo", "");
                    if (hdemo.Length > 0)
                    {
                        Console.WriteLine(form.DiagSeedHistory(hdemo));
                        System.Windows.Forms.Application.DoEvents();
                        System.Threading.Thread.Sleep(700);
                        System.Windows.Forms.Application.DoEvents();
                    }
                    // 开发用：模拟一次 MAGI-2 成功任务写生成记录（可接 --history-reuse 1 验证套回 MAGI-2 页）
                    string mhdemo = Arg(args, "--magi2-history-demo", "");
                    if (mhdemo.Length > 0)
                    {
                        Console.WriteLine(form.DiagSeedMagi2History(mhdemo));
                        System.Windows.Forms.Application.DoEvents();
                        System.Threading.Thread.Sleep(500);
                        System.Windows.Forms.Application.DoEvents();
                    }
                    // 开发用：验证「复用参数」会把记录里的参数填回生成页
                    if (Arg(args, "--history-reuse", "") == "1")
                    {
                        Console.WriteLine(form.DiagReuseLatestHistory());
                        System.Windows.Forms.Application.DoEvents();
                        System.Threading.Thread.Sleep(500);
                        System.Windows.Forms.Application.DoEvents();
                    }
                    // 开发用：塞一条图片记录 → 点「再来一次」真实重跑 → 打印新记录
                    string replaySeed = Arg(args, "--history-replay-test", "");
                    if (replaySeed.Length > 0)
                    {
                        Console.WriteLine(form.DiagSeedImageHistory(replaySeed));
                        Console.WriteLine(form.DiagReplayImageTest());
                        bool done = form.WaitForWorkerForTest(180000);
                        Console.WriteLine("replay_done=" + done);
                        Console.WriteLine(form.DiagHistorySummary());
                        System.Windows.Forms.Application.DoEvents();
                    }
                    // 开发用：验证素材库默认列出 output、选中项目输出并「复制到素材库」
                    if (Arg(args, "--asset-copy-test", "") == "1")
                    {
                        form.WaitAssetsForTest(15000);
                        Console.WriteLine(form.DiagAssetSummary());
                        Console.WriteLine(form.DiagSelectFirstOutput());
                        Console.WriteLine(form.DiagCopySelectedOutput());
                        Console.WriteLine("copy_done=" + form.WaitAssetsForTest(30000));
                        Console.WriteLine(form.DiagAssetSummary());
                        System.Windows.Forms.Application.DoEvents();
                    }
                    if (Arg(args, "--asset-select-output", "") == "1")
                    {
                        form.WaitAssetsForTest(15000);
                        Console.WriteLine(form.DiagSelectFirstOutput());
                        System.Windows.Forms.Application.DoEvents();
                    }
                    // 开发用：模拟正常启动（默认不在素材库页），稍后再切到素材库
                    if (Arg(args, "--asset-late-open", "") == "1")
                    {
                        System.Threading.Thread.Sleep(1200);
                        System.Windows.Forms.Application.DoEvents();
                        form.ShowTab("assets");
                        Console.WriteLine("late_open_wait=" + form.WaitAssetsForTest(120000));
                        System.Windows.Forms.Application.DoEvents();
                        System.Threading.Thread.Sleep(500);
                        System.Windows.Forms.Application.DoEvents();
                    }
                    // 开发用：项目输出移入回收站 → 回收站恢复 的往返测试（无确认弹窗）
                    if (Arg(args, "--asset-trash-test", "") == "1")
                    {
                        form.WaitAssetsForTest(15000);
                        Console.WriteLine("before=" + form.DiagAssetSummary());
                        Console.WriteLine(form.DiagTrashFirstOutput());
                        Console.WriteLine("trash_wait=" + form.WaitAssetsForTest(30000));
                        Console.WriteLine("after_trash=" + form.DiagAssetSummary());
                        Console.WriteLine(form.DiagToggleAssetTrash(true));
                        Console.WriteLine("trash_view_wait=" + form.WaitAssetsForTest(30000));
                        Console.WriteLine("trash_view=" + form.DiagAssetSummary());
                        Console.WriteLine(form.DiagSelectFirstOutput());
                        Console.WriteLine(form.DiagRestoreSelectedOutput());
                        Console.WriteLine("restore_wait=" + form.WaitAssetsForTest(30000));
                        Console.WriteLine("after_restore_trash_view=" + form.DiagAssetSummary());
                        Console.WriteLine(form.DiagToggleAssetTrash(false));
                        Console.WriteLine("active_wait=" + form.WaitAssetsForTest(30000));
                        Console.WriteLine("restored_active=" + form.DiagAssetSummary());
                        System.Windows.Forms.Application.DoEvents();
                    }
                    // 开发用：素材库选中项目输出 → 按生成记录「再次生成」真实重跑
                    string assetReplaySeed = Arg(args, "--asset-replay-test", "");
                    if (assetReplaySeed.Length > 0)
                    {
                        form.WaitAssetsForTest(15000);
                        Console.WriteLine(form.DiagSeedImageHistory(assetReplaySeed));
                        Console.WriteLine(form.DiagReplayFirstAsset());
                        bool arDone = form.WaitForWorkerForTest(180000);
                        Console.WriteLine("asset_replay_done=" + arDone);
                        Console.WriteLine(form.DiagHistorySummary());
                        System.Windows.Forms.Application.DoEvents();
                    }
                    // --resizes：连续改多次尺寸，模拟用户拖窗口（验证布局不会错位/漏控件）
                    string rz = Arg(args, "--resizes", "");
                    if (rz.Length > 0)
                    {
                        foreach (string one in rz.Split(','))
                        {
                            string[] abr = one.Trim().ToLower().Split('x');
                            int rw, rh;
                            if (abr.Length == 2 && int.TryParse(abr[0], out rw) && int.TryParse(abr[1], out rh))
                            {
                                form.SetClientSizeForTest(rw, rh);
                                System.Windows.Forms.Application.DoEvents();
                                System.Threading.Thread.Sleep(120);
                                System.Windows.Forms.Application.DoEvents();
                            }
                        }
                    }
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

        /// <summary>Plato Key 体检：编码器隐藏维度、key 的 schema/维度、配对能不能过。返回退出码。</summary>
        static int PlatoKeyCheck(string models, string outPath)
        {
            System.Collections.Generic.List<string> L = new System.Collections.Generic.List<string>();
            L.Add("模型目录：" + models);
            int target = PlatoKey.H3TargetHidden(models);
            L.Add("H3 目标隐藏维度：" + target + "（本地有 32B 编码器就读它的，否则用默认 5120）");

            System.Collections.Generic.List<EncoderInfo> encs = PlatoKey.ListEncoders(models);
            L.Add("小编码器 " + encs.Count + " 个：");
            foreach (EncoderInfo e in encs)
                L.Add("  " + e.Name + "　隐藏维度 "
                    + (e.Hidden > 0 ? e.Hidden.ToString() : "读不到") + (e.Is32B ? "（32B，目标）" : "")
                    + "　视觉塔 " + (PlatoKey.HasVisionTower(e.Path) ? "有" : "无")
                    + "　embed " + (PlatoKey.EmbedDtype(e.Path).Length > 0 ? PlatoKey.EmbedDtype(e.Path) : "?"));

            string dir = System.IO.Path.Combine(models ?? "", "plato_keys");
            string[] files = System.IO.Directory.Exists(dir)
                ? System.IO.Directory.GetFiles(dir, "*.safetensors") : new string[0];
            L.Add("Plato Key " + files.Length + " 个（" + dir + "）：");
            int bad = 0;
            foreach (string f in files)
            {
                PlatoKeyProbe p = PlatoKey.Probe(f);
                L.Add("  " + p.FileName + "　" + p.SizeText + "　"
                    + (p.Schema.Length > 0 ? p.Schema : "认不出") + "　" + p.DimText
                    + (p.HasVision ? "　有 vision" : "　无 vision"));
                foreach (string e in p.Errors) { L.Add("    ✗ " + e); bad++; }
                foreach (string w in p.Warnings) L.Add("    ! " + w);
                if (!p.Ok) continue;
                System.Collections.Generic.List<EncoderInfo> hit = PlatoKey.MatchingEncoders(encs, p.SourceDim);
                if (hit.Count == 0)
                {
                    L.Add("    ✗ 没有 " + p.SourceDim + " 维的小编码器，用不了");
                    bad++;
                    continue;
                }
                System.Collections.Generic.List<string> names = new System.Collections.Generic.List<string>();
                System.Collections.Generic.List<EncoderInfo> usable = new System.Collections.Generic.List<EncoderInfo>();
                foreach (EncoderInfo e in hit)
                {
                    string nm = e.Name;
                    bool embedOk = PlatoKey.EmbedProblem(e.Path).Length == 0;
                    bool visionOk = PlatoKey.HasVisionTower(e.Path);
                    if (!embedOk) nm += "（embed 量化，tela 不收）";
                    else if (!visionOk) nm += "（无视觉塔，不能带参考图）";
                    names.Add(nm);
                    if (embedOk && visionOk) usable.Add(e);
                }
                if (usable.Count == 0)
                {
                    L.Add("    ✗ 维度能对上，但没有 tela 能用的编码器：" + string.Join("、", names.ToArray()));
                    bad++;
                    continue;
                }
                string problem = PlatoKey.CheckPair(models, usable[0].Path, f);
                if (problem.Length == 0)
                    L.Add("    → 可配 " + string.Join("、", names.ToArray()) + "，配对通过");
                else
                {
                    L.Add("    ✗ 可配 " + string.Join("、", names.ToArray()) + "，但 "
                        + problem.Replace("\r\n", " ").Trim());
                    bad++;
                }
            }
            L.Add(bad == 0 ? "结论：没问题" : "结论：有 " + bad + " 处问题");

            foreach (string s in L) Console.WriteLine(s);
            // 控制台被重定向/新建时抓不到输出，所以给文件也写一份
            if (!string.IsNullOrEmpty(outPath))
            {
                try
                {
                    System.IO.File.WriteAllText(outPath, string.Join(Environment.NewLine, L.ToArray()) + Environment.NewLine,
                        new System.Text.UTF8Encoding(false));
                    Console.WriteLine("（报告已写入 " + outPath + "）");
                }
                catch (Exception ex) { Console.WriteLine("写报告失败：" + ex.Message); }
            }
            Console.Out.Flush();
            return bad == 0 ? 0 : 1;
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
            if (int.TryParse(Arg(a, "--queue-count", "0"), out v)) f.AutoQueueCount = v;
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
