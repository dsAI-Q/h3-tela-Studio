// EnvCheck.cs - 环境检测与一键安装
// 依据 tela 官方 doctor --json 的输出（最权威），再补上 tela 没报告的本地项：
// VC++ 运行库、ffmpeg、磁盘空间、输出目录、中文路径。
// 设计原则：tela 起不来也要能给出可读结论（退回 WMI 查显卡），绝不静默失败。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;

namespace TelaStudio
{
    public enum EnvState { Ok = 0, Warn = 1, Fail = 2, Unknown = 3 }

    /// <summary>缺什么、能用哪种一键安装补上。</summary>
    public enum EnvFix
    {
        None = 0,      // 已就绪
        Tela = 1,      // 下载 tela 程序包
        Models = 2,    // 下载模型
        Ffmpeg = 3,    // 下载 ffmpeg 免安装版
        VcRedist = 4,  // 安装 VC++ 运行库（会弹 UAC）
        Driver = 5,    // 更新 NVIDIA 驱动（只能打开下载页）
        Manual = 6     // 只能人工处理（硬件、路径、磁盘）
    }

    public class EnvItem
    {
        public string Name = "";
        public EnvState State = EnvState.Unknown;
        public string Detail = "";
        public EnvFix Fix = EnvFix.None;

        public EnvItem() { }

        public EnvItem(string name, EnvState state, string detail, EnvFix fix)
        {
            Name = name; State = state; Detail = detail; Fix = fix;
        }

        public string StateText
        {
            get
            {
                switch (State)
                {
                    case EnvState.Ok: return "正常";
                    case EnvState.Warn: return "注意";
                    case EnvState.Fail: return "缺失";
                    default: return "未知";
                }
            }
        }

        public string Mark
        {
            get
            {
                switch (State)
                {
                    case EnvState.Ok: return "√";
                    case EnvState.Warn: return "!";
                    case EnvState.Fail: return "×";
                    default: return "?";
                }
            }
        }
    }

    /// <summary>不需要 tela 也能采集到的本机事实（便于单测注入）。</summary>
    public class LocalFacts
    {
        public bool TelaExeExists;
        public List<string> MissingDlls = new List<string>();
        public bool FfmpegFound;
        public string FfmpegPath = "";
        public bool VcRuntimePresent;
        public long DiskFreeGb = -1;
        public bool OutputWritable;
        public bool RanDoctor;
        public string RunErr = "";
        public string GpuName = "";
        public string GpuDriver = "";
        public string TelaVersion = "";

        // 模型清单（直接看目录，tela 起不来也能判断）
        public int CheckpointCount;
        public bool TextEncoder;
        public bool VideoVae;
        public bool AudioVae;
        public bool ImageVae;
    }

    public class EnvReport
    {
        public List<EnvItem> Items = new List<EnvItem>();
        public Dictionary<string, object> Doctor;
        public string DoctorRaw = "";
        public bool DoctorOk;
        public bool RanDoctor;
        public string TelaExe = "";
        public string ModelsDir = "";

        public int CountOf(EnvState s)
        {
            int n = 0;
            foreach (EnvItem i in Items) if (i.State == s) n++;
            return n;
        }

        public int FailCount { get { return CountOf(EnvState.Fail); } }
        public int WarnCount { get { return CountOf(EnvState.Warn); } }
        public bool HasFatal { get { return FailCount > 0; } }

        public string Summary
        {
            get
            {
                if (Items.Count == 0) return "还没检测";
                if (FailCount == 0 && WarnCount == 0)
                    return "全部正常（" + Items.Count + " 项）";
                if (FailCount == 0)
                    return WarnCount + " 项需要注意，不影响生成";
                return FailCount + " 项缺失必须处理" + (WarnCount > 0 ? "，" + WarnCount + " 项需要注意" : "");
            }
        }

        /// <summary>缺什么（给一键安装按顺序处理）。</summary>
        public List<EnvFix> PendingFixes()
        {
            List<EnvFix> list = new List<EnvFix>();
            // 按依赖顺序跑：先程序，再模型，再运行库/ffmpeg，最后驱动
            EnvFix[] order = new EnvFix[] { EnvFix.Tela, EnvFix.Models, EnvFix.VcRedist, EnvFix.Ffmpeg, EnvFix.Driver };
            foreach (EnvFix f in order)
            {
                foreach (EnvItem i in Items)
                {
                    if (i.Fix == f && (i.State == EnvState.Fail || i.State == EnvState.Warn))
                    {
                        if (!list.Contains(f)) list.Add(f);
                        break;
                    }
                }
            }
            return list;
        }

        /// <summary>纯文本报告，方便用户贴出来核对。</summary>
        public string ToText()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("tela-Studio 环境检测　" + AppInfo.Version + "　" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("tela：" + TelaExe);
            sb.AppendLine("模型：" + ModelsDir);
            sb.AppendLine("结论：" + Summary);
            sb.AppendLine("----------------------------------------");
            foreach (EnvItem i in Items)
                sb.AppendLine("[" + i.StateText + "] " + i.Name + "：" + i.Detail);
            return sb.ToString();
        }
    }

    public static class EnvCheck
    {
        // ---------------- 网络：TLS 与代理 ----------------

        /// <summary>
        /// 打开 TLS 1.2/1.3。.NET 4.x 默认只开 SSL3+TLS1.0，而 GitHub 早就只收 1.2+，
        /// 不开就会报「请求被中止：未能创建 SSL/TLS 安全通道」。
        /// </summary>
        public static void EnableModernTls()
        {
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }   // TLS 1.2
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)12288; } catch { }  // TLS 1.3（.NET 4.8 才有）
        }

        /// <summary>把底层异常翻成人话：SSL/TLS、超时各自给一句下一步怎么办。</summary>
        public static string FriendlyNetError(Exception ex)
        {
            string m = ex == null ? "" : ex.Message;
            if (m.IndexOf("SSL", StringComparison.OrdinalIgnoreCase) >= 0
                || m.IndexOf("TLS", StringComparison.OrdinalIgnoreCase) >= 0)
                return m + "　（HTTPS 握手失败：系统没启用 TLS 1.2，或者加速器/杀毒软件在做 HTTPS 拦截）";
            if (m.IndexOf("超时", StringComparison.OrdinalIgnoreCase) >= 0
                || m.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0)
                return m + "　（连不上 GitHub：把加速器打开；加速器是「系统代理」模式时工具会自动走代理）";
            return m;
        }

        /// <summary>
        /// 打开一个下载请求：第一次走系统代理（加速器常见是系统代理模式），失败再直连（TUN 模式）。
        /// 两种都失败时把两条路径的原文都带上，方便定位。
        /// </summary>
        public static WebResponse OpenUrl(string url, long rangeFrom, int timeoutMs)
        {
            EnableModernTls();
            string firstErr = null, secondErr = null;
            for (int i = 0; i < 2; i++)
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = "tela-Studio/" + AppInfo.Version;
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                if (i == 1) req.Proxy = null;
                if (rangeFrom > 0) req.AddRange(rangeFrom);
                try { return req.GetResponse(); }
                catch (WebException we)
                {
                    if (i == 0) firstErr = we.Message; else secondErr = we.Message;
                }
            }
            string msg = secondErr ?? firstErr ?? "未知错误";
            if (firstErr != null && secondErr != null && firstErr != secondErr)
                msg = msg + "（走代理时：" + firstErr + "）";
            throw new Exception(FriendlyNetError(new Exception(msg)));
        }

        /// <summary>诊断用：只取前 2 MB，验证 HTTPS 能不能通（--dl-test）。</summary>
        public static string ProbeHttps(string url)
        {
            try
            {
                using (WebResponse resp = OpenUrl(url, 0, 30000))
                {
                    Stream s = resp.GetResponseStream();
                    byte[] buf = new byte[64 * 1024];
                    long got = 0;
                    while (got < 2 * 1024 * 1024)
                    {
                        int n = s.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        got += n;
                    }
                    return "OK　HTTPS 正常，已收到 " + (got / 1024.0).ToString("0") + " KB　HTTP "
                        + ((int)((HttpWebResponse)resp).StatusCode);
                }
            }
            catch (Exception ex)
            {
                return "FAIL　" + FriendlyNetError(ex);
            }
        }

        // ---------------- 探测 ----------------

        /// <summary>跑 tela doctor --json。返回解析后的树；失败返回 null 并给 RunErr。</summary>
        public static Dictionary<string, object> Probe(string telaExe, string modelsDir, out string raw, out string err)
        {
            raw = ""; err = "";
            if (string.IsNullOrEmpty(telaExe) || !File.Exists(telaExe))
            {
                err = "没找到 tela.exe";
                return null;
            }

            StringBuilder outBuf = new StringBuilder();
            StringBuilder errBuf = new StringBuilder();
            try
            {
                string args = "doctor --json";
                if (!string.IsNullOrEmpty(modelsDir) && Directory.Exists(modelsDir))
                    args += " --models \"" + modelsDir + "\"";

                ProcessStartInfo si = new ProcessStartInfo(telaExe, args);
                si.UseShellExecute = false;
                si.CreateNoWindow = true;
                si.RedirectStandardOutput = true;
                si.RedirectStandardError = true;
                si.WorkingDirectory = Path.GetDirectoryName(telaExe);
                try { si.StandardOutputEncoding = Encoding.UTF8; si.StandardErrorEncoding = Encoding.UTF8; } catch { }

                // 便携版 ffmpeg 要能被 tela 看到，否则 doctor 会报 ffmpeg=false
                string ffDir = EnvFixer.FfmpegDirForPath();
                if (ffDir != null)
                {
                    string old = si.EnvironmentVariables["PATH"];
                    si.EnvironmentVariables["PATH"] = ffDir + ";" + (old == null ? "" : old);
                }

                using (Process p = new Process())
                {
                    p.StartInfo = si;
                    p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
                    { if (e.Data != null) outBuf.AppendLine(e.Data); };
                    p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                    { if (e.Data != null) errBuf.AppendLine(e.Data); };
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(30000))
                    {
                        try { p.Kill(); } catch { }
                        err = "tela doctor 超过 30 秒没返回（被挂住或显卡驱动卡死）";
                        raw = outBuf.ToString();
                        return null;
                    }
                    p.WaitForExit(); // 等异步读取收尾
                }
            }
            catch (System.ComponentModel.Win32Exception we)
            {
                err = DecodeStartError(we.NativeErrorCode, we.Message);
                return null;
            }
            catch (Exception ex)
            {
                err = "启动 tela 失败：" + ex.Message;
                return null;
            }

            raw = outBuf.ToString();
            string trimmed = raw;
            int a = trimmed.IndexOf('{');
            int b = trimmed.LastIndexOf('}');
            if (a < 0 || b <= a)
            {
                string e2 = errBuf.ToString().Trim();
                if (e2.Length > 600) e2 = e2.Substring(0, 600);
                err = "tela doctor 没有输出 JSON。" + (e2.Length > 0 ? "它说：" + e2 : "");
                return null;
            }
            trimmed = trimmed.Substring(a, b - a + 1);

            Dictionary<string, object> doc = Core.ParseJson(trimmed);
            if (doc == null)
            {
                err = "tela doctor 的 JSON 解析失败（可能被中文/编码破坏）";
                return null;
            }
            return doc;
        }

        /// <summary>采集不依赖 tela 的本机事实。</summary>
        public static LocalFacts GatherLocal(string telaExe, string modelsDir)
        {
            LocalFacts lf = new LocalFacts();
            lf.TelaExeExists = !string.IsNullOrEmpty(telaExe) && File.Exists(telaExe);

            // tela 包自带的运行文件。
            // 0.5.20 起命名空间 h3 → tela（可能不再带 h3.dll，改为 tela.dll），
            // 且 Windows 分 cu128/cu134 两种包，CUDA 运行时是 _12 或 _13，不能写死。
            string[] need = new string[] { "tela.dll|h3.dll", "cudart64_12.dll|cudart64_13.dll", "cublasLt64_12.dll|cublasLt64_13.dll" };
            if (lf.TelaExeExists)
            {
                string dir = Path.GetDirectoryName(telaExe);
                foreach (string group in need)
                {
                    bool ok = false;
                    foreach (string n in group.Split('|'))
                    {
                        try { if (File.Exists(Path.Combine(dir, n))) { ok = true; break; } }
                        catch { }
                    }
                    if (!ok) lf.MissingDlls.Add(group.Replace("|", " 或 "));
                }
            }

            // ffmpeg
            string ff = EnvFixer.FindFfmpeg();
            lf.FfmpegFound = ff.Length > 0;
            lf.FfmpegPath = ff;

            // VC++ 运行库
            lf.VcRuntimePresent = EnvFixer.VcRuntimeInstalled();

            // 磁盘空间（模型盘优先）
            lf.DiskFreeGb = EnvFixer.FreeGb(Directory.Exists(modelsDir) ? modelsDir : AppInfo.AppDir);

            // 输出目录可写
            lf.OutputWritable = EnvFixer.CanWrite(Path.Combine(AppInfo.AppDir, "output"));

            // 模型清单：直接看目录
            try
            {
                string dm = Path.Combine(modelsDir, "diffusion_models");
                if (Directory.Exists(dm))
                {
                    // 几 MB 的下载残包不算权重（和 ModelDirScore 同一个口径），否则空壳目录也报“有模型”
                    int ck = 0;
                    foreach (string f in Directory.GetFiles(dm, "*.safetensors"))
                    {
                        try { if (new FileInfo(f).Length >= 16L * 1024 * 1024) ck++; } catch { }
                    }
                    lf.CheckpointCount = ck;
                }
                string te = Path.Combine(modelsDir, "text_encoders");
                if (Directory.Exists(te))
                    foreach (string f in Directory.GetFiles(te, "*.safetensors"))
                    {
                        try { if (new FileInfo(f).Length >= 16L * 1024 * 1024) lf.TextEncoder = true; } catch { }
                    }
                string vd = Path.Combine(modelsDir, "vae");
                if (Directory.Exists(vd))
                {
                    foreach (string f in Directory.GetFiles(vd, "*.safetensors"))
                    {
                        string n = Path.GetFileName(f).ToLowerInvariant();
                        // 必须按用途认名字：以前其它用途的 vae（flux / relayvsr / ema_vae）都掉进 else
                        // 被当成「视频 VAE 已就位」，真缺主视频 VAE 时也报正常
                        if (n.IndexOf("audio_vae") >= 0 || n.IndexOf("audio") >= 0) lf.AudioVae = true;
                        else if (n.IndexOf("image_vae") >= 0) lf.ImageVae = true;
                        else if (n.IndexOf("video_vae") >= 0) lf.VideoVae = true;
                    }
                }
            }
            catch { }

            // WMI 兜底：tela 起不来时也能说清是哪张卡、驱动多老
            EnvFixer.QueryGpu(out lf.GpuName, out lf.GpuDriver);

            // tela 版本（--version，不加载 CUDA，很快）
            lf.TelaVersion = Core.TelaVersion(telaExe);
            return lf;
        }

        /// <summary>完整检测（阻塞，放到后台线程里调）。</summary>
        public static EnvReport Run(string telaExe, string modelsDir)
        {
            LocalFacts lf = GatherLocal(telaExe, modelsDir);
            string raw, err;
            Dictionary<string, object> doc = Probe(telaExe, modelsDir, out raw, out err);
            lf.RanDoctor = doc != null;
            lf.RunErr = err;
            EnvReport r = Evaluate(doc, lf, telaExe, modelsDir);
            r.DoctorRaw = raw;
            return r;
        }

        // ---------------- 判定（纯函数，可单测） ----------------

        public static EnvReport Evaluate(Dictionary<string, object> doc, LocalFacts lf, string telaExe, string modelsDir)
        {
            EnvReport r = new EnvReport();
            r.Doctor = doc;
            r.RanDoctor = doc != null;
            r.TelaExe = telaExe;
            r.ModelsDir = modelsDir;
            if (doc != null) r.DoctorOk = B(doc, "ok");

            // 1. tela 程序本体
            if (lf.TelaExeExists)
                r.Items.Add(new EnvItem("tela 程序", EnvState.Ok, telaExe, EnvFix.None));
            else
                r.Items.Add(new EnvItem("tela 程序", EnvState.Fail, "没找到 tela.exe，用「下载…」→① 自动安装", EnvFix.Tela));

            // 2. tela 包内运行文件
            if (!lf.TelaExeExists)
                r.Items.Add(new EnvItem("tela 运行文件", EnvState.Unknown, "先装 tela 程序再看", EnvFix.None));
            else if (lf.MissingDlls.Count == 0)
                r.Items.Add(new EnvItem("tela 运行文件", EnvState.Ok, "tela.dll / h3.dll / cudart / cublasLt 齐全", EnvFix.None));
            else
                r.Items.Add(new EnvItem("tela 运行文件", EnvState.Fail,
                    "缺 " + string.Join("、", lf.MissingDlls.ToArray()) + "。"
                    + "要么包没解压完整，要么下错了 CUDA 分支（cu128 用 _12 的 DLL、cu134 用 _13 的 DLL）："
                    + "重新下载对应分支的 tela 包", EnvFix.Tela));

            // 3. tela 能否启动
            if (lf.RanDoctor)
                r.Items.Add(new EnvItem("tela 自检", EnvState.Ok, "doctor 正常（abi v" + S(doc, "abi_version") + "）", EnvFix.None));
            else
                r.Items.Add(new EnvItem("tela 自检", EnvState.Fail,
                    lf.RunErr.Length > 0 ? lf.RunErr : "tela doctor 跑不起来", GuessStartFix(lf)));

            // 3b. tela 版本（0.4.24 才有 /v1 接口：真进度条、参考缓存、静帧 b64）
            if (lf.TelaVersion.Length > 0)
            {
                if (Core.VersionAtLeast(lf.TelaVersion, AppInfo.EngineMin))
                    r.Items.Add(new EnvItem("tela 版本", EnvState.Ok,
                        lf.TelaVersion + "（本工具按 " + AppInfo.EngineMin + " 适配：原生多镜/实时预览/配方下载/省内存/放大/ControlNet 全支持）", EnvFix.None));
                else if (Core.VersionAtLeast(lf.TelaVersion, "0.4.24"))
                    r.Items.Add(new EnvItem("tela 版本", EnvState.Warn,
                        lf.TelaVersion + "：基础出片正常，但没有 0.5.20 起的省内存（Plato Key/GPU 节流）、放大、ControlNet，"
                        + "也没有 " + AppInfo.EngineMin + " 的原生多镜、实时预览、配方下载；"
                        + "对应项目在界面上会自动置灰。要全功能用「下载…」→① 装最新版", EnvFix.Tela));
                else
                    r.Items.Add(new EnvItem("tela 版本", EnvState.Warn,
                        lf.TelaVersion + "：旧内核，没有 /v1 接口和 FaceFix/RefMod/分镜等新功能（本工具会自动退回旧接口）；" +
                        "用「下载…」→① 可装最新版", EnvFix.Tela));
            }

            Dictionary<string, object> gpu = Sub(doc, "gpu");
            long vramTotal = 0, vramFree = 0;

            // 4. 显卡与驱动
            if (!lf.TelaExeExists)
            {
                // 没装 tela 就说驱动有问题，是瞎猜——只报事实
                r.Items.Add(new EnvItem("显卡 / 驱动", EnvState.Unknown,
                    (lf.GpuName.Length > 0 ? "检测到 " + lf.GpuName : "还没法判断") +
                    "；装好 tela 程序后再确认驱动够不够新（cu128 要 CUDA 12.8 / R570+，cu134 要 CUDA 13.0 / R580+）", EnvFix.None));
                r.Items.Add(new EnvItem("CUDA 运行时", EnvState.Unknown, "装好 tela 程序再检测（tela 包自带运行时）", EnvFix.None));
            }
            else if (gpu != null)
            {
                string nm = S(gpu, "name");
                long cc = L(gpu, "cc");
                string support = S(gpu, "support");
                long drv = L(gpu, "driver_version");
                long rt = L(gpu, "runtime_version");
                bool ok = B(gpu, "ok");
                vramTotal = L(gpu, "vram_total_mb");
                vramFree = L(gpu, "vram_free_mb");

                if (ok && (support == "supported" || support.Length == 0))
                    r.Items.Add(new EnvItem("显卡 / 驱动", EnvState.Ok,
                        nm + "（sm_" + cc + "）　驱动 CUDA " + FmtVer(drv) + "　运行时 CUDA " + FmtVer(rt), EnvFix.None));
                else if (ok && cc > 0 && cc < 89)
                    r.Items.Add(new EnvItem("显卡 / 驱动", EnvState.Fail,
                        nm + "（sm_" + cc + "）tela 只支持 sm_89 以上的卡（RTX 40/50 系、RTX 30 系部分）", EnvFix.Manual));
                else
                    r.Items.Add(new EnvItem("显卡 / 驱动", EnvState.Fail,
                        (nm.Length > 0 ? nm + "：" : "") + "tela 报的支持状态是 " + (support.Length > 0 ? support : "unknown") +
                        "；要 NVIDIA 驱动 R570+（cu128 / CUDA 12.8）或 R580+（cu134 / CUDA 13.0），可以用「驱动下载页」更新", EnvFix.Driver));

                // 5. CUDA 运行时
                if (rt > 0)
                    r.Items.Add(new EnvItem("CUDA 运行时", EnvState.Ok, "tela 包自带 " + FmtVer(rt) + "，不用装 CUDA Toolkit", EnvFix.None));
                else
                    r.Items.Add(new EnvItem("CUDA 运行时", EnvState.Warn, "读不到运行时版本，tela 包可能不完整", EnvFix.Tela));
            }
            else
            {
                // tela 起不来：先说已知事实，再指出最可能的原因（不下定论）
                string gpuTxt = lf.GpuName.Length > 0
                    ? "检测到 " + lf.GpuName + "（驱动 " + lf.GpuDriver + "）"
                    : "没检测到 NVIDIA 显卡（tela 必须用 NVIDIA 卡）";
                string why = !lf.VcRuntimePresent
                    ? "tela 起不来，而且缺 VC++ 运行库（0xC0000135 就是这个），先装运行库"
                    : "tela 起不来，原因见「tela 自检」那一行；" + gpuTxt +
                      "，可以先更新到最新 NVIDIA 驱动再试";
                r.Items.Add(new EnvItem("显卡 / 驱动", EnvState.Fail, why,
                    !lf.VcRuntimePresent ? EnvFix.VcRedist : (lf.GpuName.Length > 0 ? EnvFix.Driver : EnvFix.Manual)));
                r.Items.Add(new EnvItem("CUDA 运行时", EnvState.Unknown, "tela 没跑起来，读不到；先把上面两项修好", EnvFix.None));
            }

            // 6. 显存（够不够跑）
            if (vramTotal > 0)
            {
                if (vramTotal < 6000)
                    r.Items.Add(new EnvItem("显存", EnvState.Fail,
                        "共 " + (vramTotal / 1024) + " GB，tela 最低要 6 GB（起步档）", EnvFix.Manual));
                else if (vramTotal < 8200)
                    r.Items.Add(new EnvItem("显存", EnvState.Warn,
                        "共 " + (vramTotal / 1024) + " GB（空闲 " + (vramFree / 1024) + " GB）：能用 6GB/8GB 档，速度慢，长视频会走磁盘分页", EnvFix.None));
                else
                    r.Items.Add(new EnvItem("显存", EnvState.Ok,
                        "共 " + (vramTotal / 1024) + " GB，当前空闲 " + (vramFree / 1024) + " GB", EnvFix.None));
            }

            // 7. VC++ 运行库
            if (lf.VcRuntimePresent)
                r.Items.Add(new EnvItem("VC++ 运行库", EnvState.Ok, "vcruntime140 / msvcp140 已装", EnvFix.None));
            else
                r.Items.Add(new EnvItem("VC++ 运行库", EnvState.Fail,
                    "缺 vcruntime140.dll，tela 会启动不了（0xC0000135）；点「一键安装」自动装（会弹 UAC）", EnvFix.VcRedist));

            // 8. ffmpeg
            if (lf.FfmpegFound)
                r.Items.Add(new EnvItem("ffmpeg", EnvState.Ok, lf.FfmpegPath, EnvFix.None));
            else
                r.Items.Add(new EnvItem("ffmpeg", EnvState.Fail,
                    "PATH 里没有 ffmpeg/ffprobe，tela 封装不了 mp4；点「一键安装」下免安装版（约 119 MB）", EnvFix.Ffmpeg));

            // 9. 内存
            Dictionary<string, object> host = Sub(doc, "host");
            long ramTotal = host != null ? L(host, "ram_total_mb") : Core.TotalPhysMB();
            if (ramTotal > 0)
            {
                if (ramTotal < 12 * 1024)
                    r.Items.Add(new EnvItem("内存", EnvState.Warn,
                        "共 " + (ramTotal / 1024) + " GB，勉强够跑 832×480 短片；长视频/高分辨率会卡", EnvFix.None));
                else if (ramTotal < 24 * 1024)
                    r.Items.Add(new EnvItem("内存", EnvState.Warn,
                        "共 " + (ramTotal / 1024) + " GB，能跑但要走磁盘分页；建议 32 GB 以上", EnvFix.None));
                else
                    r.Items.Add(new EnvItem("内存", EnvState.Ok, "共 " + (ramTotal / 1024) + " GB", EnvFix.None));
            }

            // 10-12. 模型
            bool ckOk = (lf.CheckpointCount > 0) || (gpu != null && CountArr(Sub(doc, "models"), "checkpoints") > 0);
            if (ckOk)
            {
                int n = lf.CheckpointCount;
                if (n == 0) n = CountArr(Sub(doc, "models"), "checkpoints");
                r.Items.Add(new EnvItem("模型：主权重", EnvState.Ok, "找到 " + n + " 个 checkpoint", EnvFix.None));
            }
            else
                r.Items.Add(new EnvItem("模型：主权重", EnvState.Fail,
                    "没找到 diffusion_models\\*int4.safetensors；用「下载…」→② 下三个模式（约 36 GB）", EnvFix.Models));

            // 0.5.26 起 doctor 的 models 下是名字数组（text_encoders / vaes / loras），
            // 老引擎还是布尔字段（text_encoder / video_vae_enc / audio_vae / image_vae），两种都认。
            Dictionary<string, object> models = Sub(doc, "models");
            List<string> docVaes = Names(models, "vaes");
            bool teOk = lf.TextEncoder || B(models, "text_encoder") || Names(models, "text_encoders").Count > 0;
            if (teOk)
                r.Items.Add(new EnvItem("模型：文本编码器", EnvState.Ok, "qwen3vl 已就位", EnvFix.None));
            else
                r.Items.Add(new EnvItem("模型：文本编码器", EnvState.Fail,
                    "缺 text_encoders\\*.safetensors；装了 ComfyUI 的话可以用目录联接复用，省 25 GB", EnvFix.Models));

            bool vvOk = lf.VideoVae || HasVaeKind(docVaes, "video");
            if (gpu != null) vvOk = vvOk || (B(models, "video_vae_enc") && B(models, "video_vae_dec"));
            if (vvOk)
                r.Items.Add(new EnvItem("模型：视频 VAE", EnvState.Ok, "编解码器都在", EnvFix.None));
            else
                r.Items.Add(new EnvItem("模型：视频 VAE", EnvState.Fail,
                    "缺 vae\\minimax_h3_video_vae_int8_convrot.safetensors", EnvFix.Models));

            bool avOk = lf.AudioVae || B(models, "audio_vae") || HasVaeKind(docVaes, "audio");
            if (avOk)
                r.Items.Add(new EnvItem("模型：音频 VAE", EnvState.Ok, "能生成声音", EnvFix.None));
            else
                r.Items.Add(new EnvItem("模型：音频 VAE", EnvState.Warn,
                    "缺 audio_vae，视频没有声音（画面能生成）", EnvFix.Models));

            bool ivOk = lf.ImageVae || HasVaeKind(docVaes, "image") ||
                        (models != null && S(models, "image_vae").Length > 0);

            // 引擎自己说缺什么（0.5.26 的 doctor 会给 missing_components），直接告诉用户
            List<string> missing = Names(models, "missing_components");
            if (missing.Count > 0)
                r.Items.Add(new EnvItem("模型：引擎报告缺件", EnvState.Warn,
                    "tela 自己说还缺：" + string.Join("、", missing.ToArray()), EnvFix.Models));
            if (ivOk)
                r.Items.Add(new EnvItem("模型：2D 图片 VAE", EnvState.Ok, "AI 生图（静帧）可用", EnvFix.None));
            else
                r.Items.Add(new EnvItem("模型：2D 图片 VAE", EnvState.Warn,
                    "缺 vae\\minimax_h3_image_vae_fp16.safetensors（约 1.1 GB）：AI 生图页会掉回 3D VAE 并可能报 400", EnvFix.Models));

            // 13. 磁盘
            if (lf.DiskFreeGb >= 0)
            {
                if (lf.DiskFreeGb < 5)
                    r.Items.Add(new EnvItem("磁盘空间", EnvState.Fail,
                        "只剩 " + lf.DiskFreeGb + " GB，模型/输出会写不下", EnvFix.Manual));
                else if (lf.DiskFreeGb < 40 && !ckOk)
                    r.Items.Add(new EnvItem("磁盘空间", EnvState.Warn,
                        "剩 " + lf.DiskFreeGb + " GB，下载完整模型（约 36 GB）可能不够", EnvFix.Manual));
                else
                    r.Items.Add(new EnvItem("磁盘空间", EnvState.Ok, "剩 " + lf.DiskFreeGb + " GB", EnvFix.None));
            }

            // 14. 输出目录
            if (lf.OutputWritable)
                r.Items.Add(new EnvItem("输出目录", EnvState.Ok, Path.Combine(AppInfo.AppDir, "output") + " 可写", EnvFix.None));
            else
                r.Items.Add(new EnvItem("输出目录", EnvState.Fail,
                    "output 目录写不进去（只读或没权限），换个安装目录试试", EnvFix.Manual));

            // 15. 中文路径
            bool cn = Core.HasNonAscii(telaExe) || Core.HasNonAscii(modelsDir);
            if (cn)
                r.Items.Add(new EnvItem("路径", EnvState.Warn,
                    "tela / 模型路径里有中文，tela 按 ANSI 读路径会失败，建议放到纯英文目录（如 E:\\h3-tela）", EnvFix.Manual));
            else
                r.Items.Add(new EnvItem("路径", EnvState.Ok, "纯英文路径", EnvFix.None));

            return r;
        }

        static EnvFix GuessStartFix(LocalFacts lf)
        {
            if (!lf.TelaExeExists) return EnvFix.Tela;
            if (lf.MissingDlls.Count > 0) return EnvFix.Tela;
            if (!lf.VcRuntimePresent) return EnvFix.VcRedist;
            if (lf.GpuName.Length > 0) return EnvFix.Driver;
            return EnvFix.Manual;
        }

        // ---------------- 小工具 ----------------

        /// <summary>CUDA 版本号 12080 → "12.8"，13040 → "13.4"。</summary>
        public static string FmtVer(long v)
        {
            if (v <= 0) return "—";
            long maj = v / 1000;
            long min = (v % 1000) / 10;
            long pat = v % 10;
            string s = maj + "." + min;
            if (pat > 0) s += "." + pat;
            return s;
        }

        /// <summary>进程起不来的 Windows 错误码翻译成人话。</summary>
        public static string DecodeStartError(int code, string msg)
        {
            uint u = unchecked((uint)code);
            if (u == 0xC0000135u)
                return "tela 启动失败：找不到依赖 DLL（0xC0000135）——通常是缺 VC++ 运行库，或 tela 包解压不完整";
            if (u == 0xC000007Bu)
                return "tela 启动失败：映像无效（0xC000007B）——tela 包解压损坏，重新解压";
            if (u == 0xC0000142u)
                return "tela 启动失败：DLL 初始化失败（0xC0000142），一般重装 VC++ 运行库可解";
            if (code == 5)
                return "tela 启动失败：没有执行权限（拒绝访问）";
            return "tela 启动失败（错误码 " + code + "）：" + msg;
        }

        /// <summary>
        /// doctor 里某个数组字段的名字列表。0.5.26 起 models.vaes / text_encoders / loras / missing_components
        /// 都是数组（元素是字符串，老版本或个别字段可能是带 name 的对象），两种都认。
        /// </summary>
        public static List<string> Names(Dictionary<string, object> d, string key)
        {
            List<string> list = new List<string>();
            if (d == null || !d.ContainsKey(key) || d[key] == null) return list;
            System.Collections.IEnumerable en = d[key] as System.Collections.IEnumerable;
            if (en == null) return list;
            foreach (object o in en)
            {
                if (o == null) continue;
                string s = o as string;
                if (s == null)
                {
                    Dictionary<string, object> item = o as Dictionary<string, object>;
                    if (item != null) s = S(item, "name");
                }
                if (!string.IsNullOrEmpty(s)) list.Add(s);
            }
            return list;
        }

        /// <summary>
        /// 按用途认 VAE 名字（video / audio / image）。
        /// 必须按用途认：flux / relayvsr / ema_vae 这些别的用途的 vae 不能当视频 VAE，
        /// 否则真缺主视频 VAE 时也报「正常」。
        /// </summary>
        public static bool HasVaeKind(List<string> names, string kind)
        {
            if (names == null) return false;
            foreach (string raw in names)
            {
                string s = (raw ?? "").ToLowerInvariant();
                if (kind == "audio" && (s.IndexOf("audio_vae") >= 0 || s.IndexOf("audio") >= 0)) return true;
                if (kind == "image" && s.IndexOf("image_vae") >= 0) return true;
                if (kind == "video" && s.IndexOf("video_vae") >= 0) return true;
            }
            return false;
        }

        public static Dictionary<string, object> Sub(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key)) return null;
            return d[key] as Dictionary<string, object>;
        }

        public static string S(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return "";
            return Convert.ToString(d[key], System.Globalization.CultureInfo.InvariantCulture);
        }

        public static bool B(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return false;
            try { return Convert.ToBoolean(d[key]); } catch { return false; }
        }

        public static long L(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return 0;
            try { return Convert.ToInt64(d[key], System.Globalization.CultureInfo.InvariantCulture); } catch { return 0; }
        }

        static int CountArr(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return 0;
            object o = d[key];
            object[] arr = o as object[];                 // JavaScriptSerializer 有时给 object[]
            if (arr != null) return arr.Length;
            System.Collections.IList list = o as System.Collections.IList;   // 有时给 ArrayList
            return list == null ? 0 : list.Count;
        }
    }

    /// <summary>一键安装：ffmpeg、VC++ 运行库、打开驱动页。</summary>
    public static class EnvFixer
    {
        // ffmpeg 免安装包：GitHub(BtbN) 通常最快，gyan.dev 作备选；慢的那个会自动跳过
        public static readonly string[] FfmpegUrls = new string[]
        {
            "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip",
            "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip",
        };
        public const string VcRedistUrl = "https://aka.ms/vs/17/release/vc_redist.x64.exe";
        public const string DriverUrl = "https://www.nvidia.cn/geforce/drivers/";

        public static string SettingsPath
        {
            get { return Path.Combine(AppInfo.DataDir, "env.json"); }
        }

        /// <summary>本程序自带的 ffmpeg（tools\ffmpeg\bin）。</summary>
        public static string PortableDir
        {
            get { return Path.Combine(AppInfo.AppDir, "tools", "ffmpeg", "bin"); }
        }

        public static string CustomFfmpegDir()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return "";
                Dictionary<string, object> o = Core.ParseJson(File.ReadAllText(SettingsPath, Encoding.UTF8));
                string d = EnvCheck.S(o, "ffmpeg_dir");
                if (d.Length > 0) return d;
            }
            catch { }
            return "";
        }

        public static void SaveCustomFfmpegDir(string dir)
        {
            try
            {
                Dictionary<string, object> o = new Dictionary<string, object>();
                o["ffmpeg_dir"] = dir;
                File.WriteAllText(SettingsPath, Core.ToJson(o), new UTF8Encoding(false));
            }
            catch { }
        }

        /// <summary>ffprobe.exe：优先跟 ffmpeg 放一起，其次按 PATH 找。找不到返回空串。</summary>
        public static string FindFfprobe()
        {
            try
            {
                string ff = FindFfmpeg();
                if (ff.Length > 0)
                {
                    string p = Path.Combine(Path.GetDirectoryName(ff), "ffprobe.exe");
                    if (File.Exists(p)) return p;
                }
            }
            catch { }
            try
            {
                foreach (string d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                {
                    string t = d.Trim();
                    if (t.Length == 0) continue;
                    try
                    {
                        string p = Path.Combine(t, "ffprobe.exe");
                        if (File.Exists(p)) return p;
                    }
                    catch { }
                }
            }
            catch { }
            return "";
        }

        /// <summary>数视频有多少帧 + 时长（秒）。读不到返回 0，不抛异常。</summary>
        public static int VideoFrameCount(string video, out double seconds)
        {
            seconds = 0;
            string probe = FindFfprobe();
            if (probe.Length == 0 || string.IsNullOrEmpty(video) || !File.Exists(video)) return 0;
            int frames = 0;
            try
            {
                ProcessStartInfo si = new ProcessStartInfo(probe,
                    "-v error -select_streams v:0 -count_frames -show_entries stream=nb_read_frames -of csv=p=0 \"" + video + "\"");
                si.UseShellExecute = false;
                si.CreateNoWindow = true;
                si.RedirectStandardOutput = true;
                si.RedirectStandardError = true;
                using (Process p = Process.Start(si))
                {
                    string line = p.StandardOutput.ReadLine();
                    p.WaitForExit(30000);
                    if (line != null) int.TryParse(line.Trim().Trim(','), out frames);
                }
            }
            catch { }
            try
            {
                ProcessStartInfo si = new ProcessStartInfo(probe,
                    "-v error -show_entries format=duration -of csv=p=0 \"" + video + "\"");
                si.UseShellExecute = false;
                si.CreateNoWindow = true;
                si.RedirectStandardOutput = true;
                si.RedirectStandardError = true;
                using (Process p = Process.Start(si))
                {
                    string line = p.StandardOutput.ReadLine();
                    p.WaitForExit(30000);
                    double d;
                    if (line != null && double.TryParse(line.Trim(), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out d)) seconds = d;
                }
            }
            catch { }
            return frames;
        }

        /// <summary>手机竖拍视频常是横着编码 + 旋转元数据（90/270）：显示宽高必须对调。</summary>
        public static void ApplyVideoRotation(int rotation, ref int w, ref int h)
        {
            int r = Math.Abs(rotation) % 360;
            if (r == 90 || r == 270)
            {
                int t = w; w = h; h = t;
            }
        }

        static string RunFfprobe(string probe, string args)
        {
            try
            {
                ProcessStartInfo si = new ProcessStartInfo(probe, args);
                si.UseShellExecute = false;
                si.CreateNoWindow = true;
                si.RedirectStandardOutput = true;
                si.RedirectStandardError = true;
                using (Process p = Process.Start(si))
                {
                    string outp = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(30000);
                    return outp ?? "";
                }
            }
            catch { return ""; }
        }

        /// <summary>读视频显示分辨率（宽, 高，已按旋转元数据校正）。读不到返回 false，不抛异常。</summary>
        public static bool VideoSize(string video, out int w, out int h)
        {
            w = 0; h = 0;
            string probe = FindFfprobe();
            if (probe.Length == 0 || string.IsNullOrEmpty(video) || !File.Exists(video)) return false;
            int rotation = 0;
            bool hasSideRotation = false;
            // 新版 ffprobe：同时拿宽高和旋转元数据（side_data 的 rotation 或旧式 tags.rotate）
            string txt = RunFfprobe(probe,
                "-v error -select_streams v:0 -show_entries stream=width,height:stream_tags=rotate:stream_side_data=rotation -of default=nw=1 \""
                + video + "\"");
            if (txt.Length > 0)
            {
                foreach (string raw in txt.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string line = raw.Trim();
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string v = line.Substring(eq + 1).Trim();
                    if (k == "width") int.TryParse(v, out w);
                    else if (k == "height") int.TryParse(v, out h);
                    else if (k == "rotation") { if (int.TryParse(v, out rotation)) hasSideRotation = true; }
                    else if (k == "rotate" && !hasSideRotation) int.TryParse(v, out rotation);
                }
            }
            if (w <= 0 || h <= 0)
            {
                // 老 ffprobe 不认 stream_side_data 时退回原来的宽高读取
                string line = RunFfprobe(probe,
                    "-v error -select_streams v:0 -show_entries stream=width,height -of csv=p=0:s=x \"" + video + "\"");
                int nl = line.IndexOf('\n');
                if (nl >= 0) line = line.Substring(0, nl);
                string[] ab = line.Trim().Trim(',').Split('x');
                if (ab.Length >= 2)
                {
                    int.TryParse(ab[0], out w);
                    int.TryParse(ab[1], out h);
                }
            }
            if (w > 0 && h > 0) ApplyVideoRotation(rotation, ref w, ref h);
            return w > 0 && h > 0;
        }

        /// <summary>找 ffmpeg.exe 全路径；找不到返回空串。</summary>
        public static string FindFfmpeg()
        {
            // 1) 便携版（一键安装装到这里）
            try
            {
                string p = Path.Combine(PortableDir, "ffmpeg.exe");
                if (File.Exists(p)) return p;
            }
            catch { }

            // 2) 用户指定过的
            try
            {
                string d = CustomFfmpegDir();
                if (d.Length > 0)
                {
                    if (File.Exists(d)) return d;
                    string p = Path.Combine(d, "ffmpeg.exe");
                    if (File.Exists(p)) return p;
                    p = Path.Combine(d, "bin", "ffmpeg.exe");
                    if (File.Exists(p)) return p;
                }
            }
            catch { }

            // 3) PATH
            try
            {
                string[] parts = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';');
                foreach (string p in parts)
                {
                    if (p.Trim().Length == 0) continue;
                    try
                    {
                        string f = Path.Combine(p.Trim(), "ffmpeg.exe");
                        if (File.Exists(f)) return f;
                    }
                    catch { }
                }
            }
            catch { }

            // 4) 常见安装位置
            string[] dirs = new string[]
            {
                Path.Combine(AppInfo.AppDir, "ffmpeg", "bin"),
                Path.Combine(AppInfo.AppDir, "..", "ffmpeg", "bin"),
                @"C:\ffmpeg\bin", @"D:\ffmpeg\bin", @"E:\ffmpeg\bin",
                @"C:\ffmpeg\ffmpeg\bin", @"D:\ffmpeg\ffmpeg\bin",
                @"C:\ProgramData\chocolatey\bin",
            };
            foreach (string d in dirs)
            {
                try
                {
                    string f = Path.Combine(d, "ffmpeg.exe");
                    if (File.Exists(f)) return Path.GetFullPath(f);
                }
                catch { }
            }
            return "";
        }

        /// <summary>给 tela 子进程补 PATH 的目录；不需要补返回 null。</summary>
        public static string FfmpegDirForPath()
        {
            try
            {
                string f = FindFfmpeg();
                if (f.Length == 0) return null;
                string dir = Path.GetDirectoryName(f);
                if (string.IsNullOrEmpty(dir)) return null;
                string cur = Environment.GetEnvironmentVariable("PATH") ?? "";
                if (cur.IndexOf(dir, StringComparison.OrdinalIgnoreCase) >= 0) return null;
                return dir;
            }
            catch { return null; }
        }

        public static bool VcRuntimeInstalled()
        {
            try
            {
                string sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
                return File.Exists(Path.Combine(sys, "vcruntime140.dll"))
                    && File.Exists(Path.Combine(sys, "msvcp140.dll"));
            }
            catch { return false; }
        }

        public static long FreeGb(string anyPath)
        {
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(anyPath));
                if (string.IsNullOrEmpty(root)) return -1;
                DriveInfo di = new DriveInfo(root);
                if (!di.IsReady) return -1;
                return di.AvailableFreeSpace / (1024L * 1024L * 1024L);
            }
            catch { return -1; }
        }

        public static bool CanWrite(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string f = Path.Combine(dir, ".wtest_" + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(f, "x");
                File.Delete(f);
                return true;
            }
            catch { return false; }
        }

        /// <summary>用 WMI 查 NVIDIA 显卡名和驱动版本（tela 起不来时的兜底）。</summary>
        public static void QueryGpu(out string name, out string driver)
        {
            name = ""; driver = "";
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(
                    "SELECT Name,DriverVersion FROM Win32_VideoController"))
                {
                    foreach (ManagementBaseObject o in s.Get())
                    {
                        string n = "";
                        try { n = Convert.ToString(o["Name"]); } catch { }
                        if (n.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            name = n;
                            try { driver = Convert.ToString(o["DriverVersion"]); } catch { }
                            return;
                        }
                    }
                }
            }
            catch { }
        }

        // ---------------- ffmpeg 一键安装 ----------------

        /// <summary>下载并解压免安装 ffmpeg 到 tools\ffmpeg\bin。返回 true=装好了。</summary>
        public static bool InstallFfmpeg(Action<string> log, Action<int> pct)
        {
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
                string dl = Path.Combine(AppInfo.DataDir, "downloads");
                Directory.CreateDirectory(dl);
                string zip = Path.Combine(dl, "ffmpeg-portable.zip");
                string tmp = Path.Combine(dl, "ffmpeg_x");

                // 多个源：哪个快用哪个。慢于 60 KB/s 就换源（实测 gyan 有时只有 50 KB/s，
                // GitHub 能到 700 KB/s，差十几倍，不能让用户干等半小时）
                bool got = false;
                string lastErr = "";
                for (int i = 0; i < FfmpegUrls.Length && !got; i++)
                {
                    string url = FfmpegUrls[i];
                    try { if (File.Exists(zip)) File.Delete(zip); } catch { }
                    if (pct != null) pct(0);
                    log("下载 ffmpeg（约 120~200 MB，源 " + (i + 1) + "/" + FfmpegUrls.Length + "）：" + url);
                    try
                    {
                        DownloadWithGuard(url, zip, pct);
                        got = true;
                    }
                    catch (Exception ex)
                    {
                        lastErr = ex.Message;
                        log("这个源不行：" + ex.Message + "，换下一个");
                    }
                }
                if (!got)
                {
                    log("所有源都没下下来（" + lastErr + "）。也可以点「指定 ffmpeg…」用你机器上已有的 ffmpeg.exe");
                    return false;
                }

                log("解压…");
                try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
                System.IO.Compression.ZipFile.ExtractToDirectory(zip, tmp);

                string src = null;
                foreach (string f in Directory.GetFiles(tmp, "ffmpeg.exe", SearchOption.AllDirectories))
                {
                    src = Path.GetDirectoryName(f);
                    break;
                }
                if (src == null) { log("压缩包里没找到 ffmpeg.exe，下载的包可能不对"); return false; }

                Directory.CreateDirectory(PortableDir);
                foreach (string f in Directory.GetFiles(src))
                    File.Copy(f, Path.Combine(PortableDir, Path.GetFileName(f)), true);

                string exe = Path.Combine(PortableDir, "ffmpeg.exe");
                if (!File.Exists(exe)) { log("复制失败：" + exe + " 不存在"); return false; }
                string ver = RunAndRead(exe, "-version", 15000);
                log("ffmpeg 装好了：" + exe);
                if (ver.Length > 0) log("版本：" + ver);

                try { File.Delete(zip); } catch { }
                try { Directory.Delete(tmp, true); } catch { }
                return true;
            }
            catch (Exception ex)
            {
                log("安装 ffmpeg 失败：" + ex.Message);
                return false;
            }
        }

        /// <summary>下载，但前 15 秒平均速度不到 60 KB/s 就放弃（换源）。</summary>
        static void DownloadWithGuard(string url, string path, Action<int> pct)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            try { if (File.Exists(path)) File.Delete(path); } catch { }

            DateTime t0 = DateTime.Now;
            using (WebResponse resp = EnvCheck.OpenUrl(url, 0, 30000))
            {
                long total = resp.ContentLength;
                using (Stream s = resp.GetResponseStream())
                using (FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write))
                {
                    byte[] buf = new byte[1 << 20];
                    long got = 0;
                    while (true)
                    {
                        int n = s.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        fs.Write(buf, 0, n);
                        got += n;
                        if (pct != null && total > 0) pct((int)(100L * got / total));

                        double sec = (DateTime.Now - t0).TotalSeconds;
                        if (sec > 15 && got < 900 * 1024)
                        {
                            double kbs = got / 1024.0 / sec;
                            throw new IOException("太慢（" + kbs.ToString("0") + " KB/s）");
                        }
                    }
                    if (total > 0 && got < total * 0.99)
                        throw new IOException("只下到 " + (got / 1024 / 1024) + " MB / " + (total / 1024 / 1024) + " MB");
                }
            }
        }

        // ---------------- 数字签名校验 ----------------
        // 下载来的 exe 要用 runas 提权跑之前必须过这一关：只校验「下完了」不够，
        // 被截断/被替换的包同样能跑起来，只是跑的不是微软的安装程序。

        static readonly Guid WINTRUST_ACTION_GENERIC_VERIFY_V2 = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WINTRUST_FILE_INFO
        {
            public int cbStruct;
            [MarshalAs(UnmanagedType.LPTStr)] public string pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WINTRUST_DATA
        {
            public int cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public int dwUIChoice;
            public int fdwRevocationChecks;
            public int dwUnionChoice;
            public IntPtr pFile;
            public int dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public int dwProvFlags;
            public int dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
        static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid pgActionID, ref WINTRUST_DATA pWVTData);

        /// <summary>校验 exe 的 Authenticode 签名：签名必须有效，且签发者名称里要含 expectSigner。
        /// 不联网（不查吊销、不取时间戳），断网环境下也能给出确定结论。</summary>
        public static bool VerifySignedBy(string path, string expectSigner, out string why)
        {
            why = "";
            IntPtr fileInfoPtr = IntPtr.Zero;
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) { why = "文件不存在"; return false; }

                WINTRUST_FILE_INFO fi = new WINTRUST_FILE_INFO();
                fi.cbStruct = Marshal.SizeOf(typeof(WINTRUST_FILE_INFO));
                fi.pcwszFilePath = path;
                fi.hFile = IntPtr.Zero;
                fi.pgKnownSubject = IntPtr.Zero;
                fileInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)));
                Marshal.StructureToPtr(fi, fileInfoPtr, false);

                WINTRUST_DATA wd = new WINTRUST_DATA();
                wd.cbStruct = Marshal.SizeOf(typeof(WINTRUST_DATA));
                wd.pPolicyCallbackData = IntPtr.Zero;
                wd.pSIPClientData = IntPtr.Zero;
                wd.dwUIChoice = 2;            // WTD_UI_NONE：不弹窗
                wd.fdwRevocationChecks = 0;   // WTD_REVOKE_NONE：不联网查吊销
                wd.dwUnionChoice = 1;         // WTD_CHOICE_FILE
                wd.pFile = fileInfoPtr;
                wd.dwStateAction = 1;         // WTD_STATEACTION_VERIFY
                wd.hWVTStateData = IntPtr.Zero;
                wd.pwszURLReference = IntPtr.Zero;
                wd.dwProvFlags = 0x00001000;  // WTD_CACHE_ONLY_URL_RETRIEVAL：只用手头缓存的证书
                wd.dwUIContext = 0;
                wd.pSignatureSettings = IntPtr.Zero;

                Guid action = WINTRUST_ACTION_GENERIC_VERIFY_V2;
                int rc = WinVerifyTrust(IntPtr.Zero, action, ref wd);
                wd.dwStateAction = 2;         // WTD_STATEACTION_CLOSE：必须关掉，否则 wintrust 一直占着句柄
                WinVerifyTrust(IntPtr.Zero, action, ref wd);

                if (rc != 0)
                {
                    string hint = rc == unchecked((int)0x800B0100) ? "，文件没有数字签名"
                        : rc == unchecked((int)0x800B0101) ? "，文件被改过（摘要对不上）"
                        : rc == unchecked((int)0x800B0109) ? "，证书链不可信" : "";
                    why = "签名校验没通过（0x" + rc.ToString("X8") + hint + "）";
                    return false;
                }

                if (!string.IsNullOrEmpty(expectSigner))
                {
                    string subj = "";
                    try
                    {
                        System.Security.Cryptography.X509Certificates.X509Certificate cert =
                            System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(path);
                        if (cert != null) subj = cert.Subject ?? "";
                    }
                    catch { }
                    if (subj.IndexOf(expectSigner, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        why = "签名有效，但签发者不是 " + expectSigner + "（实际：" + subj + "）";
                        return false;
                    }
                }
                return true;
            }
            catch (Exception ex) { why = "签名校验出错：" + ex.Message; return false; }
            finally { if (fileInfoPtr != IntPtr.Zero) Marshal.FreeHGlobal(fileInfoPtr); }
        }

        // ---------------- VC++ 运行库 ----------------

        /// <summary>下载并静默安装 VC++ 2015-2022 x64（会弹 UAC）。返回 true=装好了。</summary>
        public static bool InstallVcRedist(Action<string> log)
        {
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
                string dl = Path.Combine(AppInfo.DataDir, "downloads");
                Directory.CreateDirectory(dl);
                string exe = Path.Combine(dl, "vc_redist.x64.exe");

                if (!File.Exists(exe) || new FileInfo(exe).Length < 10 * 1024 * 1024)
                {
                    log("下载 VC++ 运行库（约 25 MB）：" + VcRedistUrl);
                    HttpDownload(VcRedistUrl, exe, null);
                }

                // 提权执行之前先验签名：没签名 / 摘要对不上 / 不是微软签的，一律拒绝运行
                string sigWhy;
                if (!VerifySignedBy(exe, "Microsoft", out sigWhy))
                {
                    log("下载到的 VC++ 安装包没通过签名校验，已拒绝运行（不会弹 UAC）：" + sigWhy);
                    log("可以删掉 " + exe + " 后重试；或自己到微软官网下载安装 VC++ 2015-2022 x64。");
                    return false;
                }
                log("签名校验通过（Microsoft）");

                log("开始安装（会弹一个 UAC 授权框，点「是」）…");
                ProcessStartInfo si = new ProcessStartInfo(exe, "/install /quiet /norestart");
                si.UseShellExecute = true;
                si.Verb = "runas";
                using (Process p = Process.Start(si))
                {
                    if (!p.WaitForExit(300000))
                    {
                        log("安装超过 5 分钟没结束，请手动运行：" + exe);
                        return false;
                    }
                    log("安装程序退出码 " + p.ExitCode + "（0 或 3010 表示成功）");
                }
                if (VcRuntimeInstalled())
                {
                    log("VC++ 运行库已就绪");
                    return true;
                }
                log("装完还是读不到 vcruntime140.dll，可能被拒绝或需要重启");
                return false;
            }
            catch (System.ComponentModel.Win32Exception we)
            {
                // 用户在 UAC 上点了「否」
                log(we.NativeErrorCode == 1223
                    ? "你取消了 UAC 授权，没装。需要时再点一次「一键安装」"
                    : "安装 VC++ 失败：" + we.Message);
                return false;
            }
            catch (Exception ex)
            {
                log("安装 VC++ 失败：" + ex.Message);
                return false;
            }
        }

        public static void OpenDriverPage()
        {
            try { Process.Start(DriverUrl); } catch { }
        }

        // ---------------- 下载工具 ----------------

        public static void HttpDownload(string url, string path, Action<int> pct)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            // 用 .part 续传；服务器回 200（不认 Range）时从头写，不能往后 Append 把文件拼坏
            string part = path + ".part";
            long have = File.Exists(part) ? new FileInfo(part).Length : 0;
            using (WebResponse resp = EnvCheck.OpenUrl(url, have, 60000))
            {
                HttpWebResponse hr = resp as HttpWebResponse;
                bool resume = have > 0 && (hr == null || hr.StatusCode == HttpStatusCode.PartialContent);
                long startAt = resume ? have : 0;
                long total = startAt + resp.ContentLength;
                using (Stream s = resp.GetResponseStream())
                using (FileStream fs = new FileStream(part, resume ? FileMode.Append : FileMode.Create, FileAccess.Write))
                {
                    byte[] buf = new byte[1 << 20];
                    long got = 0;
                    while (true)
                    {
                        int n = s.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        fs.Write(buf, 0, n);
                        got += n;
                        if (pct != null && total > 0)
                            pct((int)(100L * (startAt + got) / total));
                    }
                    if (resp.ContentLength > 0 && got < resp.ContentLength)
                        throw new IOException("下载不完整：" + (got / 1024 / 1024) + " / " + (resp.ContentLength / 1024 / 1024) + " MB");
                }
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(part, path);
        }

        /// <summary>跑一个程序读第一行输出（用于验证 ffmpeg 装好没）。</summary>
        public static string RunAndRead(string exe, string args, int timeoutMs)
        {
            try
            {
                ProcessStartInfo si = new ProcessStartInfo(exe, args);
                si.UseShellExecute = false;
                si.CreateNoWindow = true;
                si.RedirectStandardOutput = true;
                si.RedirectStandardError = true;
                using (Process p = Process.Start(si))
                {
                    string line = p.StandardOutput.ReadLine();
                    try { p.StandardError.ReadLine(); } catch { }
                    p.WaitForExit(timeoutMs);
                    return line == null ? "" : line.Trim();
                }
            }
            catch { return ""; }
        }
    }
}
