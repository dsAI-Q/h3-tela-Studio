// ServeHost.cs - 管理 tela serve 常驻进程（权重常驻 + KV 缓存）
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace TelaStudio
{
    public class ServeHost
    {
        Process proc;
        public string Port = AppInfo.DefaultPort;
        public string CurrentCheckpoint = "";
        public string CurrentLora = "";
        public string CurrentDwd = "";      // pi-H3 DWD 适配器路径（走 --dwd-adapter）
        public string CurrentEncoder = "";   // 文本编码器 + Plato Key 的组合签名
        public string LogPath = "";
        public string Version = "";          // tela 版本（从 /health 读，如 0.4.27）
        public int RamLimitMb = 0;           // >0 时给 tela 设 H3_HOST_PIN_LIMIT_MB（常驻内存上限）
        public string TextEncoder = "";      // 空 = 引擎自己挑 32B；填了就是小编码器（Plato Key 配套）
        public string PlatoKey = "";         // 小编码器投影 key（0.5.20 才有 --plato-key）
        public int GpuLimit = 0;             // GPU 占用上限百分比；0=不限（0.5.20 起 HTTP 不接受，只能 serve 启动时给）
        public int CurrentGpuLimit = -1;
        public string VramBudget = "";       // 显存预算，如 "8192mb"；""/"auto"=自动（同上，0.5.20 起只能 serve 启动时给）
        public string CurrentVramBudget = "";
        public int IdleUnloadSeconds = 0;     // >0：空闲这么多秒后自动释放显存（0.5.26+ --idle-unload-seconds）
        public bool StartFree = false;         // 启动时不加载权重，第一次请求再加载（0.5.26+ --start-free）
        public string VideoCodec = "";         // libx264 / h264_nvenc / auto（0.5.26+ serve 级默认）
        public string VideoPreset = "";        // 编码预设（0.5.26+）
        public bool AllowLegacyRender = false; // 0.5.26 起旧接口 /render 默认关闭，只有老引擎才用得上
        // 下面三个记「当前 serve 实际用的值」：和请求里的值不一致就得重启 serve，否则参数不会生效
        public int CurrentIdleUnloadSeconds = -1;
        public bool CurrentStartFree = false;
        public string CurrentVideoCodec = "";
        bool v1Usable = true;

        /// <summary>0.5.20 起显存/GPU 上限是"服务级"参数：HTTP 传会被 400 拒，只能在 serve 启动时给。</summary>
        public bool CapsAtServe
        {
            get { return Core.VersionAtLeast(Version, "0.5.20"); }
        }

        /// <summary>v0.4.24 起才有 /v1/videos + /v1/images/generations；老内核继续走 /render。</summary>
        public bool SupportsV1
        {
            get { return v1Usable && Core.VersionAtLeast(Version, "0.4.24"); }
        }

        /// <summary>v1 调用撞上 404 时降级，本次进程内不再试。</summary>
        public void DisableV1() { v1Usable = false; }

        public bool IsRunning
        {
            get { try { return proc != null && !proc.HasExited; } catch { return false; } }
        }

        /// <summary>拼 serve 的启动参数（抽出来是为了能被自检覆盖）。</summary>
        public static string BuildArgs(string modelsDir, string checkpoint, List<string> loraSpecs,
                                       string dwd, string port, bool allowLocalPaths,
                                       string textEncoder = "", string platoKey = "",
                                       int gpuLimit = 0, string vramBudget = "",
                                       int idleUnloadSeconds = 0, bool startFree = false,
                                       string videoCodec = "", string videoPreset = "",
                                       bool allowLegacyRender = false)
        {
            string args = "serve --models \"" + modelsDir + "\"";
            if (!string.IsNullOrEmpty(checkpoint)) args += " --checkpoint \"" + checkpoint + "\"";
            if (!string.IsNullOrEmpty(textEncoder)) args += " --text-encoder \"" + textEncoder + "\"";
            if (!string.IsNullOrEmpty(platoKey)) args += " --plato-key \"" + platoKey + "\"";
            if (gpuLimit > 0) args += " --gpu-limit " + gpuLimit;
            if (!string.IsNullOrEmpty(vramBudget) && vramBudget != "auto")
                args += " --vram-budget \"" + vramBudget + "\"";
            if (loraSpecs != null)
                foreach (string spec in loraSpecs)
                    if (!string.IsNullOrEmpty(spec)) args += " --lora \"" + spec + "\"";
            if (!string.IsNullOrEmpty(dwd)) args += " --dwd-adapter \"" + dwd + "\"";
            args += " --listen 127.0.0.1:" + port;
            // 0.5.5 起 HTTP 接口默认禁止本地路径：refs 传本地文件会被 400
            // ({"code":"invalid_value","message":"local file paths are not allowed over HTTP for 'refs'"})。
            // 这个开关是裸参数，带值反而会被当成未知参数。
            if (allowLocalPaths) args += " --allow-local-paths";
            // 0.5.26 的服务级新参数；调用方按引擎版本决定传不传（老引擎会被当成未知参数）
            if (idleUnloadSeconds > 0) args += " --idle-unload-seconds " + idleUnloadSeconds;
            if (startFree) args += " --start-free";
            if (!string.IsNullOrEmpty(videoCodec)) args += " --video-codec \"" + videoCodec + "\"";
            if (!string.IsNullOrEmpty(videoPreset)) args += " --video-preset \"" + videoPreset + "\"";
            if (allowLegacyRender) args += " --allow-legacy-render";
            return args;
        }

        /// <summary>启动 serve。checkpoint 是 models\diffusion_models 下的文件名。</summary>
        public void Start(string exePath, string modelsDir, string checkpoint, string lora, string port, Action<string> log)
        {
            Start(exePath, modelsDir, checkpoint, string.IsNullOrEmpty(lora) ? new List<string>() : new List<string> { lora }, "", port, log);
        }

        /// <summary>dwd 不为空时走 --dwd-adapter（pi-H3 适配器，不是 LoRA）。</summary>
        public void Start(string exePath, string modelsDir, string checkpoint, string lora, string dwd, string port, Action<string> log)
        {
            Start(exePath, modelsDir, checkpoint, string.IsNullOrEmpty(lora) ? new List<string>() : new List<string> { lora }, dwd, port, log);
        }

        /// <summary>多个 LoRA：每个 spec 都是「文件:强度:branch」，tela 的 --lora 可重复。</summary>
        public void Start(string exePath, string modelsDir, string checkpoint, List<string> loraSpecs, string dwd, string port, Action<string> log)
        {
            Stop();
            Port = string.IsNullOrEmpty(port) ? AppInfo.DefaultPort : port;
            Version = "";
            LogPath = Path.Combine(AppInfo.DataDir, "serve.log");
            try { if (File.Exists(LogPath)) File.Delete(LogPath); } catch { }

            List<string> specs = new List<string>();
            if (loraSpecs != null)
                foreach (string spec in loraSpecs)
                    if (!string.IsNullOrEmpty(spec)) specs.Add(spec);

            // 0.5.26 才有的服务级参数：老引擎传了会被当成未知参数直接退出
            bool newApi = Core.VersionAtLeast(Core.TelaVersion(exePath), "0.5.26");
            string args = BuildArgs(modelsDir, checkpoint, specs, dwd, Port,
                                    Core.ServeAllowsLocalPaths(exePath), TextEncoder, PlatoKey,
                                    GpuLimit, VramBudget,
                                    newApi ? IdleUnloadSeconds : 0,
                                    newApi && StartFree,
                                    newApi ? VideoCodec : "",
                                    newApi ? VideoPreset : "",
                                    newApi && AllowLegacyRender);
            if (log != null && Core.ServeAllowsLocalPaths(exePath))
                log("已允许 tela 读取本地参考文件（0.5.x 默认禁止，不带这个开关会报 local file paths are not allowed）");

            ProcessStartInfo si = new ProcessStartInfo(exePath, args);
            si.UseShellExecute = false;
            si.CreateNoWindow = true;
            si.WorkingDirectory = Path.GetDirectoryName(exePath);
            si.RedirectStandardOutput = true;
            si.RedirectStandardError = true;
            si.RedirectStandardInput = true;

            // 便携版 ffmpeg（tools\ffmpeg\bin）要能被 tela 找到，否则封装不了 mp4
            string ffDir = EnvFixer.FfmpegDirForPath();
            if (ffDir != null)
            {
                string oldPath = si.EnvironmentVariables["PATH"];
                si.EnvironmentVariables["PATH"] = ffDir + ";" + (oldPath == null ? "" : oldPath);
            }

            // 0.5.21 起引擎找不到 ffmpeg 会直接失败（不再悄悄降级），并且认 TELA_FFMPEG / TELA_FFPROBE：
            // 显式告诉它路径，比只靠子进程 PATH 稳。
            try
            {
                string ffExe = EnvFixer.FindFfmpeg();
                if (!string.IsNullOrEmpty(ffExe))
                {
                    si.EnvironmentVariables["TELA_FFMPEG"] = ffExe;
                    string probe = Path.Combine(Path.GetDirectoryName(ffExe), "ffprobe.exe");
                    if (File.Exists(probe)) si.EnvironmentVariables["TELA_FFPROBE"] = probe;
                }
            }
            catch { }

            // 多镜（shots）等路径只认默认模型根、不看 --models：把同一个目录写进 TELA_MODELS 才找得到权重。
            // 目录和 --models 一致，不会放宽隔离范围。
            try { si.EnvironmentVariables["TELA_MODELS"] = modelsDir; } catch { }

            // 内存上限：tela 支持 H3_HOST_PIN_LIMIT_MB（Windows 默认是 min(50% RAM, RAM-4GB)）。
            // 我们按"可用内存 − 4 GB"再收一次，跑长视频时优先走 mmap 分页，不跟系统抢。
            if (RamLimitMb > 0)
            {
                si.EnvironmentVariables["H3_HOST_PIN_LIMIT_MB"] = RamLimitMb.ToString();
                if (log != null) log("内存上限 " + RamLimitMb + " MB（给系统留出余量）");
            }

            proc = new Process();
            proc.StartInfo = si;
            proc.OutputDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) AppendLog(e.Data); };
            proc.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) AppendLog(e.Data); };
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            CurrentCheckpoint = checkpoint;
            CurrentLora = string.Join("|", specs.ToArray());
            CurrentDwd = dwd;
            CurrentEncoder = (TextEncoder ?? "") + "|" + (PlatoKey ?? "");
            CurrentGpuLimit = GpuLimit;
            CurrentVramBudget = VramBudget ?? "";
            CurrentIdleUnloadSeconds = newApi ? IdleUnloadSeconds : 0;
            CurrentStartFree = newApi && StartFree;
            CurrentVideoCodec = newApi ? (VideoCodec ?? "") : "";
            if (log != null) log("已启动 tela serve（端口 " + Port + "，checkpoint " + checkpoint + "）");
            if (log != null && GpuLimit > 0) log("GPU 占用上限 " + GpuLimit + "%（serve 启动参数 --gpu-limit）");
            if (log != null && !string.IsNullOrEmpty(VramBudget) && VramBudget != "auto")
                log("显存预算 " + VramBudget + "（serve 启动参数 --vram-budget）");
            if (log != null && !string.IsNullOrEmpty(TextEncoder))
                log("文本编码器：" + Path.GetFileName(TextEncoder) + (string.IsNullOrEmpty(PlatoKey) ? "" : "　+ Plato Key " + Path.GetFileName(PlatoKey)));
        }

        readonly object logLock = new object();

        void AppendLog(string line)
        {
            // stdout / stderr 两个线程同时写同一个文件：不加锁会互相打断、丢行；
            // 日志是出错时唯一的证据，不能丢
            lock (logLock)
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    try { File.AppendAllText(LogPath, line + Environment.NewLine, System.Text.Encoding.UTF8); return; }
                    catch { Thread.Sleep(10); }
                }
            }
        }

        /// <summary>轮询 /health 直到 ready。返回是否成功。</summary>
        public bool WaitReady(int timeoutSec, Action<string> log)
        {
            DateTime deadline = DateTime.Now.AddSeconds(timeoutSec);
            while (DateTime.Now < deadline)
            {
                if (proc == null || proc.HasExited)
                {
                    if (log != null) log("tela serve 已退出（退出码 " + (proc == null ? "?" : proc.ExitCode.ToString()) + "）");
                    return false;
                }
                System.Collections.Generic.Dictionary<string, object> h = Core.Health(Port);
                if (Core.IsReady(h))
                {
                    Version = Core.GetStr(h, "version");
                    if (log != null) log("tela serve 就绪（" + Core.GetStr(h, "gpu") + "，显存空闲 " + Core.GetLong(h, "vram_free_mb") + " MB）"
                        + (Version.Length > 0 ? "　tela " + Version : ""));
                    return true;
                }
                Thread.Sleep(1000);
            }
            if (log != null) log("等待 tela serve 就绪超时（" + timeoutSec + " 秒）");
            return false;
        }

        /// <summary>释放显存（POST /free），进程保留。</summary>
        public bool Free()
        {
            try { Core.HttpPostJson("http://127.0.0.1:" + Port + "/free", "{}", 30); return true; }
            catch { return false; }
        }

        public void Stop()
        {
            try
            {
                if (proc != null && !proc.HasExited)
                {
                    try { proc.Kill(); } catch { }
                    try { proc.WaitForExit(5000); } catch { }
                }
            }
            catch { }
            try { if (proc != null) proc.Dispose(); } catch { }
            proc = null;
        }

        /// <summary>读 serve 日志最后几行（给界面显示）。</summary>
        public string TailLog(int lines)
        {
            lock (logLock)
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    try
                    {
                        if (!File.Exists(LogPath)) return "";
                        string[] all = File.ReadAllLines(LogPath);
                        int start = Math.Max(0, all.Length - lines);
                        return string.Join(Environment.NewLine, all, start, all.Length - start);
                    }
                    catch { Thread.Sleep(10); }
                }
                return "";
            }
        }
    }
}
