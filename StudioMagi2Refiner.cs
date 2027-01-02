// StudioMagi2Refiner.cs - MAGI-2 Refiner 二采（第二步精修）
// 为什么单独一个文件：精修是「第一步导出采样数据 → 第二步独立 Python 进程」两段式，
// 和 StudioMagi2Page.cs 里的原片生成只在一点相接（第一步多设一个环境变量），
// 混在一起会把 2000 多行的生成页再撑大一半，出问题也不好定位。
//
// 关键事实（来自 TELA-MAGI2-Refiner 的 tools/tela-refiner.patch 与 tools/refine/worker.py，本机实测过）：
//   1. 原片必须用配套 tela.exe 生成，并设 TELA_MAGI2_REFINER_JOB=<32 位小写十六进制>，
//      引擎才会在采样结束后把视频潜变量 + 5120 维文字特征写到「进程工作目录/cache/refine-<id>/samples.safetensors」。
//      Studio 的工作目录是 tela.exe 所在目录，所以缓存落在 <exe目录>/cache/refine-<id>/。
//   2. 引擎只在 fps==12.5 时导出；精修输出固定 25 fps。
//   3. 第二步是独立 Python 进程（tools/refine/worker.py render），要 CUDA 版 PyTorch + safetensors + einops + numpy，
//      权重是独立的精修模型 + Refiner 专用一步 LoRA，另复用已连接的 Turbo VAE 和 FFmpeg。
//   4. 目标分辨率必须和 worker 自己算的一致（训练尺寸或精确 2 倍），否则 worker 直接报「目标分辨率与采样结果不符」。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace TelaStudio
{
    public partial class MainForm
    {
        // 与 TELA-MAGI2-Refiner/ui/refiner.mjs 的 filenames 一致：按「文件名 + 精确字节数」认权重，
        // 不读文件头、不扫整盘，避免把下了一半或同名的其它模型当成精修权重。
        internal const long Magi2RefinerInt8Bytes = 7010257912L;
        internal const long Magi2RefinerBf16Bytes = 13484643144L;
        internal const long Magi2RefinerLoraBytes = 1175492664L;
        internal const string Magi2RefinerInt8Name = "magi2_refiner_int8_convrot.safetensors";
        internal const string Magi2RefinerBf16Name = "magi2_refiner_bf16.safetensors";
        internal const string Magi2RefinerLoraName = "magi2_refiner_distill_1step_lora.safetensors";
        internal const string Magi2RefinerJobEnv = "TELA_MAGI2_REFINER_JOB";
        internal const string Magi2RefinerSourceFile = "studio-source.txt";

        /// <summary>一条已导出采样数据、可用于第二步的原片。</summary>
        internal class Magi2RefineSource
        {
            public string Id = "";            // 32 位十六进制（引擎要求）
            public string Output = "";        // 原片绝对路径
            public string Samples = "";       // samples.safetensors 绝对路径
            public int Width, Height, Seed;
            public int Frames, Steps;         // 原片的帧数/步数：只精修的记录要靠它把原片参数如实写进生成记录
            public bool Audio;
            public string Model = "";
            public long CreatedTicks;
        }

        // ---------------- 目标分辨率（必须和 worker.py 的 trained_size 完全一致） ----------------

        /// <summary>
        /// refiner.py trained_size() 的一边：先按 15/7（112 的倍数）或 17/8（128 的倍数）放大，
        /// 都不是倍数时退回 round(n*17/8/16)*16。Python 的 round 是「四舍六入五取偶」，
        /// C# 的 Math.Round 默认也是取偶，所以这里不能写 AwayFromZero。
        /// </summary>
        internal static int Magi2TrainedSide(int n, bool longer)
        {
            int[][] rules = longer
                ? new int[][] { new int[] { 15, 7, 112 }, new int[] { 17, 8, 128 } }
                : new int[][] { new int[] { 17, 8, 128 }, new int[] { 15, 7, 112 } };
            for (int i = 0; i < rules.Length; i++)
            {
                int up = rules[i][0], down = rules[i][1], mul = rules[i][2];
                if (n % mul == 0) return n * up / down;
            }
            double v = n * 17.0 / 8.0 / 16.0;
            return (int)Math.Round(v, MidpointRounding.ToEven) * 16;
        }

        /// <summary>训练尺寸：896×512 → 1920×1088，竖屏对应互换。</summary>
        internal static void Magi2TrainedSize(int w, int h, out int tw, out int th)
        {
            tw = Magi2TrainedSide(w, w > h);
            th = Magi2TrainedSide(h, h > w);
        }

        /// <summary>
        /// 校验精修参数并算出目标分辨率。返回 "" = 可以跑；否则是给用户看的原因。
        /// 口径和 ui/refiner.mjs 的 settings() 一致：必须 12.5 fps、倍率 trained/2x、重绘强度 1..600 的整数。
        /// </summary>
        internal static string Magi2RefinePlan(int w, int h, double fps, string scale, int noise, out int tw, out int th)
        {
            tw = 0; th = 0;
            if (w <= 0 || h <= 0) return "原片宽高无效。";
            if (Math.Abs(fps - 12.5) > 0.001) return "精修需要 12.5 fps 的原片（精修输出固定 25 fps）。";
            if (scale != "trained" && scale != "2x") return "精修倍率无效（只能是训练尺寸或精确 2 倍）。";
            if (noise < 1 || noise > 600) return "重绘强度应是 1 到 600 的整数。";
            if (scale == "2x") { tw = w * 2; th = h * 2; }
            else Magi2TrainedSize(w, h, out tw, out th);
            return "";
        }

        // ---------------- 路径 ----------------

        /// <summary>引擎工作目录下的 cache 根（引擎按「进程工作目录/cache/refine-&lt;id&gt;」写采样数据）。</summary>
        internal static string Magi2RefinerCacheRoot(string exe)
        {
            try
            {
                if (string.IsNullOrEmpty(exe)) return "";
                string dir = Path.GetDirectoryName(exe);
                if (string.IsNullOrEmpty(dir)) return "";
                return Path.GetFullPath(Path.Combine(dir, "cache"));
            }
            catch { return ""; }
        }

        internal static string Magi2RefinerFolder(string exe, string id)
        {
            string root = Magi2RefinerCacheRoot(exe);
            if (root.Length == 0 || string.IsNullOrEmpty(id)) return "";
            return Path.Combine(root, "refine-" + id);
        }

        /// <summary>TELA-MAGI2-Refiner 包根目录（tela.exe 所在目录的上一级）。</summary>
        internal static string Magi2RefinerPackRoot(string exe)
        {
            try
            {
                if (string.IsNullOrEmpty(exe)) return "";
                string dir = Path.GetDirectoryName(exe);
                if (string.IsNullOrEmpty(dir)) return "";
                return Path.GetFullPath(Path.Combine(dir, ".."));
            }
            catch { return ""; }
        }

        internal static string Magi2RefinerWorkerPy(string exe)
        {
            string root = Magi2RefinerPackRoot(exe);
            if (root.Length == 0) return "";
            return Path.Combine(root, "tools", "refine", "worker.py");
        }

        static string Magi2FileWithSize(string dir, string name, long bytes)
        {
            try
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return "";
                string f = Path.Combine(dir, name);
                if (!File.Exists(f)) return "";
                if (new FileInfo(f).Length != bytes) return "";
                if (File.Exists(f + ".aria2")) return "";     // 还在下载
                return f;
            }
            catch { return ""; }
        }

        /// <summary>
        /// 找精修模型和一步 LoRA。modelDir 里先找 INT8 再找 BF16；loraDir 为空时在模型目录里找。
        /// 返回 "" = 齐了；否则是缺什么（直接给用户看）。
        /// </summary>
        internal static string Magi2ResolveRefinerFiles(string modelDir, string loraDir, out string model, out string lora, out string precision)
        {
            model = ""; lora = ""; precision = "";
            string md = (modelDir ?? "").Trim();
            if (md.Length == 0) return "先选精修模型目录（里面放 " + Magi2RefinerInt8Name + " 或 " + Magi2RefinerBf16Name + "）。";
            if (!Directory.Exists(md)) return "精修模型目录不存在：" + md;
            model = Magi2FileWithSize(md, Magi2RefinerInt8Name, Magi2RefinerInt8Bytes);
            if (model.Length > 0) precision = "INT8";
            else
            {
                model = Magi2FileWithSize(md, Magi2RefinerBf16Name, Magi2RefinerBf16Bytes);
                if (model.Length > 0) precision = "BF16";
            }
            if (model.Length == 0)
                return "在 " + md + " 里没找到完整的精修模型（要 " + Magi2RefinerInt8Name + " 或 " + Magi2RefinerBf16Name + "，大小要完整）。";

            string ld = (loraDir ?? "").Trim();
            if (ld.Length == 0) ld = md;
            if (!Directory.Exists(ld)) return "一步 LoRA 目录不存在：" + ld;
            lora = Magi2FileWithSize(ld, Magi2RefinerLoraName, Magi2RefinerLoraBytes);
            if (lora.Length == 0)
                return "在 " + ld + " 里没找到完整的 Refiner 专用一步 LoRA（" + Magi2RefinerLoraName + "）。"
                    + "注意：它不是第一步的加速 LoRA，别选到那一份。";
            return "";
        }

        // ---------------- Python ----------------

        /// <summary>候选 Python：界面填的 → 环境变量 → PATH → 常见 ComfyUI 目录（只扫两层，不扫整盘）。</summary>
        internal static List<string> Magi2RefinerPythonCandidates(string prefer)
        {
            List<string> list = new List<string>();
            Action<string> add = delegate(string p)
            {
                try
                {
                    if (string.IsNullOrEmpty(p)) return;
                    string f = p.Trim().Trim('"');
                    if (f.Length == 0) return;
                    if (File.Exists(f) && !list.Contains(f)) list.Add(f);
                }
                catch { }
            };
            add(prefer);
            add(Environment.GetEnvironmentVariable("TELA_STUDIO_REFINER_PYTHON"));
            add(Environment.GetEnvironmentVariable("TELA_STUDIO_PYTHON"));
            try
            {
                string path = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (string d0 in path.Split(';'))
                {
                    string d = d0.Trim().Trim('"');
                    if (d.Length == 0) continue;
                    add(Path.Combine(d, "python.exe"));
                }
            }
            catch { }
            // ComfyUI 自带的 Python 往往就是带 CUDA 版 PyTorch 的那个；只认名字里带 comfy 的目录，最多两层。
            try
            {
                foreach (string drive in Directory.GetLogicalDrives())
                {
                    string[] level1;
                    try { level1 = Directory.GetDirectories(drive); } catch { continue; }
                    foreach (string d1 in level1)
                    {
                        if (d1.IndexOf("comfy", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        add(Path.Combine(d1, "python", "python.exe"));
                        string[] level2;
                        try { level2 = Directory.GetDirectories(d1); } catch { continue; }
                        foreach (string d2 in level2)
                        {
                            if (d2.IndexOf("comfy", StringComparison.OrdinalIgnoreCase) < 0) continue;
                            add(Path.Combine(d2, "python", "python.exe"));
                        }
                    }
                }
            }
            catch { }
            return list;
        }

        /// <summary>探一个 Python 能不能跑精修。返回 "" = 可用；否则是原因。</summary>
        internal static string Magi2ProbeRefinerPython(string py)
        {
            string script = "";
            try
            {
                script = Path.Combine(Path.GetTempPath(), "tela-studio-refiner-probe-" + Guid.NewGuid().ToString("N") + ".py");
                StringBuilder code = new StringBuilder();
                code.AppendLine("import sys");
                code.AppendLine("try:");
                code.AppendLine("    import torch, numpy, safetensors, einops");
                code.AppendLine("except Exception as e:");
                code.AppendLine("    print('TELA_PROBE_IMPORT:' + str(e))");
                code.AppendLine("    sys.exit(0)");
                code.AppendLine("if not torch.version.cuda:");
                code.AppendLine("    print('TELA_PROBE_CPU')");
                code.AppendLine("    sys.exit(0)");
                code.AppendLine("if not torch.cuda.is_available():");
                code.AppendLine("    print('TELA_PROBE_NOCUDA')");
                code.AppendLine("    sys.exit(0)");
                code.AppendLine("if not torch.cuda.is_bf16_supported():");
                code.AppendLine("    print('TELA_PROBE_NOBF16')");
                code.AppendLine("    sys.exit(0)");
                code.AppendLine("print('TELA_PROBE_OK:' + torch.__version__)");
                File.WriteAllText(script, code.ToString(), new UTF8Encoding(false));
                ProcessStartInfo si = new ProcessStartInfo(py, "-I -B " + Magi2Q(script));
                si.UseShellExecute = false;
                si.CreateNoWindow = true;
                si.RedirectStandardOutput = true;
                si.RedirectStandardError = true;
                using (Process p = new Process())
                {
                    p.StartInfo = si;
                    StringBuilder got = new StringBuilder();
                    DataReceivedEventHandler onLine = delegate(object s2, DataReceivedEventArgs e2)
                    {
                        if (e2.Data == null) return;
                        lock (got) { if (got.Length < 20000) got.AppendLine(e2.Data); }
                    };
                    p.OutputDataReceived += onLine;
                    p.ErrorDataReceived += onLine;
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    // 先用带超时的 WaitForExit：子进程挂住（驱动/torch 初始化卡死）或管道写满时，
                    // 同步 ReadToEnd 会一直等下去，超时根本执行不到；超时就杀掉，别把整条任务卡死
                    if (!p.WaitForExit(180000)) { try { p.Kill(); } catch { } return "探测超时（导入 PyTorch 太久）。"; }
                    try { p.WaitForExit(); } catch { }
                    string all;
                    lock (got) all = got.ToString();
                    if (all.IndexOf("TELA_PROBE_OK", StringComparison.Ordinal) >= 0) return "";
                    if (all.IndexOf("TELA_PROBE_CPU", StringComparison.Ordinal) >= 0) return "只有 CPU 版 PyTorch";
                    if (all.IndexOf("TELA_PROBE_NOCUDA", StringComparison.Ordinal) >= 0) return "PyTorch 用不了本机显卡";
                    if (all.IndexOf("TELA_PROBE_NOBF16", StringComparison.Ordinal) >= 0) return "PyTorch 不支持 BF16";
                    if (all.IndexOf("TELA_PROBE_IMPORT", StringComparison.Ordinal) >= 0)
                    {
                        string t = all.Length > 200 ? all.Substring(0, 200) : all;
                        return "缺依赖（" + t.Replace("\r", " ").Replace("\n", " ").Trim() + "）";
                    }
                    return "探测没有返回结果";
                }
            }
            catch (Exception ex) { return "探测失败：" + ex.Message; }
            finally { try { if (script.Length > 0 && File.Exists(script)) File.Delete(script); } catch { } }
        }

        /// <summary>挑一个能跑精修的 Python。prefer 是界面里填的（填了就只认它）。</summary>
        internal static string Magi2PickRefinerPython(string prefer, out string why)
        {
            why = "";
            if (!string.IsNullOrEmpty((prefer ?? "").Trim()))
            {
                string p = prefer.Trim().Trim('"');
                if (!File.Exists(p)) { why = "填的 Python 不存在：" + p; return ""; }
                string e0 = Magi2ProbeRefinerPython(p);
                if (e0.Length == 0) return p;
                why = "填的 Python 不能用：" + e0; return "";
            }
            List<string> cands = Magi2RefinerPythonCandidates("");
            if (cands.Count == 0)
            {
                why = "找不到 Python。请在「精修 Python」里填一个装了 CUDA 版 PyTorch、safetensors、einops、numpy 的 python.exe。";
                return "";
            }
            List<string> bad = new List<string>();
            foreach (string c in cands)
            {
                string e = Magi2ProbeRefinerPython(c);
                if (e.Length == 0) return c;
                bad.Add(Path.GetFileName(Path.GetDirectoryName(c)) + "：" + e);
            }
            why = "试了 " + cands.Count + " 个 Python 都不行（" + string.Join("；", bad.ToArray()) + "）。"
                + "请在「精修 Python」里填一个带 CUDA 版 PyTorch 的 python.exe。";
            return "";
        }

        // ---------------- 命令行 ----------------

        /// <summary>拼 worker.py render 的参数（抽出来给自检用）。</summary>
        internal static string BuildMagi2RefinerArgs(string workerPy, string model, string lora, string turbo,
            string input, string output, string source, string ffmpeg, string scale, int noise, int seed,
            int width, int height, bool audio)
        {
            List<string> a = new List<string>();
            a.Add("-I"); a.Add("-B"); a.Add("-u");
            a.Add(Magi2Q(workerPy));
            a.Add("render");
            a.Add("--model"); a.Add(Magi2Q(model));
            a.Add("--lora"); a.Add(Magi2Q(lora));
            a.Add("--turbo"); a.Add(Magi2Q(turbo));
            a.Add("--input"); a.Add(Magi2Q(input));
            a.Add("--output"); a.Add(Magi2Q(output));
            a.Add("--source"); a.Add(Magi2Q(source));
            a.Add("--ffmpeg"); a.Add(Magi2Q(ffmpeg));
            a.Add("--scale"); a.Add(scale);
            a.Add("--noise"); a.Add(noise.ToString(CultureInfo.InvariantCulture));
            a.Add("--seed"); a.Add(seed.ToString(CultureInfo.InvariantCulture));
            a.Add("--width"); a.Add(width.ToString(CultureInfo.InvariantCulture));
            a.Add("--height"); a.Add(height.ToString(CultureInfo.InvariantCulture));
            if (audio) a.Add("--audio");
            return string.Join(" ", a.ToArray());
        }

        // ---------------- 采样数据索引（跨次精修用） ----------------

        static string Magi2SourceLine(string text, string key)
        {
            string[] lines = (text ?? "").Split(new char[] { (char)10, (char)13 }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length <= key.Length + 1) continue;
                if (!line.StartsWith(key + "=", StringComparison.Ordinal)) continue;
                return line.Substring(key.Length + 1);
            }
            return "";
        }

        /// <summary>第一步成功后把原片信息记下来，之后才能「只精修上次原片」。</summary>
        internal static string Magi2WriteRefineSource(string folder, string id, string output, int w, int h,
            int seed, bool audio, string model, long latentBytes, int frames, int steps)
        {
            try
            {
                FileInfo fi = new FileInfo(output);
                StringBuilder sb = new StringBuilder();
                sb.Append("id=").Append(id).AppendLine();
                sb.Append("output=").Append(output).AppendLine();
                sb.Append("width=").Append(w.ToString(CultureInfo.InvariantCulture)).AppendLine();
                sb.Append("height=").Append(h.ToString(CultureInfo.InvariantCulture)).AppendLine();
                sb.Append("seed=").Append(seed.ToString(CultureInfo.InvariantCulture)).AppendLine();
            sb.Append("frames=").Append(frames.ToString(CultureInfo.InvariantCulture)).AppendLine();
            sb.Append("steps=").Append(steps.ToString(CultureInfo.InvariantCulture)).AppendLine();
                sb.Append("audio=").Append(audio ? "1" : "0").AppendLine();
                sb.Append("model=").Append(model ?? "").AppendLine();
                sb.Append("created=").Append(DateTime.Now.Ticks.ToString(CultureInfo.InvariantCulture)).AppendLine();
                sb.Append("bytes=").Append(fi.Length.ToString(CultureInfo.InvariantCulture)).AppendLine();
                sb.Append("mtime=").Append(fi.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture)).AppendLine();
                sb.Append("latent=").Append(latentBytes.ToString(CultureInfo.InvariantCulture)).AppendLine();
                File.WriteAllText(Path.Combine(folder, Magi2RefinerSourceFile), sb.ToString(), new UTF8Encoding(false));
                return "";
            }
            catch (Exception ex) { return ex.Message; }
        }

        /// <summary>列出还能用的原片：原片和采样数据都在、大小没变。新的排前面。</summary>
        internal static List<Magi2RefineSource> Magi2ListRefineSources(string exe)
        {
            List<Magi2RefineSource> list = new List<Magi2RefineSource>();
            string root = Magi2RefinerCacheRoot(exe);
            if (root.Length == 0 || !Directory.Exists(root)) return list;
            string[] dirs;
            try { dirs = Directory.GetDirectories(root, "refine-*"); } catch { return list; }
            foreach (string d in dirs)
            {
                try
                {
                    string id = Path.GetFileName(d);
                    if (!id.StartsWith("refine-", StringComparison.Ordinal)) continue;
                    id = id.Substring(7);
                    if (id.Length != 32) continue;
                    string idx = Path.Combine(d, Magi2RefinerSourceFile);
                    if (!File.Exists(idx) || new FileInfo(idx).Length > 8192) continue;
                    string text = File.ReadAllText(idx, Encoding.UTF8);
                    string output = Magi2SourceLine(text, "output");
                    if (output.Length == 0 || !File.Exists(output)) continue;
                    string samples = Path.Combine(d, "samples.safetensors");
                    if (!File.Exists(samples)) continue;
                    long latent, bytes, mtime;
                    if (!long.TryParse(Magi2SourceLine(text, "latent"), out latent) || latent < 128) continue;
                    if (new FileInfo(samples).Length != latent) continue;
                    FileInfo fo = new FileInfo(output);
                    if (!long.TryParse(Magi2SourceLine(text, "bytes"), out bytes) || fo.Length != bytes) continue;
                    if (!long.TryParse(Magi2SourceLine(text, "mtime"), out mtime) || fo.LastWriteTimeUtc.Ticks != mtime) continue;
                    Magi2RefineSource s = new Magi2RefineSource();
                    s.Id = id; s.Output = output; s.Samples = samples;
                    int.TryParse(Magi2SourceLine(text, "width"), out s.Width);
                    int.TryParse(Magi2SourceLine(text, "height"), out s.Height);
                    int.TryParse(Magi2SourceLine(text, "frames"), out s.Frames);   // 老索引没这两行就是 0，调用方退回界面值
                    int.TryParse(Magi2SourceLine(text, "steps"), out s.Steps);
                    int.TryParse(Magi2SourceLine(text, "seed"), out s.Seed);
                    s.Audio = Magi2SourceLine(text, "audio") == "1";
                    s.Model = Magi2SourceLine(text, "model");
                    long.TryParse(Magi2SourceLine(text, "created"), out s.CreatedTicks);
                    if (s.Width <= 0 || s.Height <= 0) continue;
                    list.Add(s);
                }
                catch { }
            }
            list.Sort(delegate(Magi2RefineSource a, Magi2RefineSource b) { return b.CreatedTicks.CompareTo(a.CreatedTicks); });
            return list;
        }

        // ---------------- 第二步 ----------------

        /// <summary>
        /// 跑第二步精修。成功返回 ""，并把成片路径写到 refined；失败返回给用户看的原因。
        /// 进度和日志直接进 Studio 的运行日志；worker 的中文报错原样带出来。
        /// </summary>
        string RunMagi2Refine(RenderJob job, Magi2RefineSource src, out string refined)
        {
            refined = "";
            if (job == null || src == null) return "精修参数不完整。";
            string exe = (job.Magi2Exe ?? "").Trim();
            if (exe.Length == 0 || !File.Exists(exe)) return "找不到 MAGI-2 引擎 tela.exe：" + exe;

            string workerPy = Magi2RefinerWorkerPy(exe);
            if (workerPy.Length == 0 || !File.Exists(workerPy))
                return "找不到精修脚本 worker.py（要用 TELA-MAGI2-Refiner 包里的 tela.exe）：" + workerPy;

            string model, lora, precision;
            string issue = Magi2ResolveRefinerFiles(job.Magi2RefinerDir, job.Magi2RefinerLoraDir, out model, out lora, out precision);
            if (issue.Length > 0) return issue;

            Magi2Paths p = ResolveMagi2Paths((job.Magi2Root ?? "").Trim(), job.Magi2Model, job.Magi2TextEncoder);
            if (p.Error.Length > 0) return "MAGI-2：" + p.Error;
            if (p.TurboVae.Length == 0) return "精修要用 Turbo VAE 解码，模型目录里没找到 turbo_vae 下的 model.safetensors。";

            string ffmpeg = EnvFixer.FindFfmpeg();
            if (string.IsNullOrEmpty(ffmpeg)) return "找不到 ffmpeg（精修输出要它编码）。";

            // 目标分辨率按采样数据自己的尺寸算（worker 就是这么算的），不是按原片请求值：
            // 引擎要是把请求尺寸取整过，用请求值算出来的目标会被 worker 判「目标分辨率与采样结果不符」
            int sw = src.Width, sh = src.Height;
            int rw, rh;
            if (Magi2ReadSamplesSize(src.Samples, out rw, out rh) && (rw != sw || rh != sh))
            {
                Log("MAGI-2 精修：采样数据实际是 " + rw + "×" + rh + "（原片请求 " + sw + "×" + sh + "），按采样数据算目标分辨率。");
                sw = rw; sh = rh;
            }
            int tw, th;
            string planErr = Magi2RefinePlan(sw, sh, 12.5, job.Magi2RefinerScale, job.Magi2RefinerNoise, out tw, out th);
            if (planErr.Length > 0) return planErr;

            string why;
            string py = Magi2PickRefinerPython(job.Magi2RefinerPython, out why);
            if (py.Length == 0) return why;

            string dir = Path.GetDirectoryName(src.Output);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return "原片所在目录不在了：" + src.Output;
            string baseName = Path.GetFileNameWithoutExtension(src.Output);
            string target = Core.UniquePath(Path.Combine(dir, baseName + "_refined.mp4"));
            string partial = target + "." + Guid.NewGuid().ToString("N") + ".part";

            Log("MAGI-2 精修：原片 " + Path.GetFileName(src.Output) + " · " + precision + " · "
                + sw + "×" + sh + " → " + tw + "×" + th + " · 25 fps · 重绘强度 "
                + job.Magi2RefinerNoise + " · 种子 " + src.Seed);
            Log("MAGI-2 精修 Python：" + py);

            string args = BuildMagi2RefinerArgs(workerPy, model, lora, p.TurboVae, src.Samples, partial, src.Output,
                ffmpeg, job.Magi2RefinerScale, job.Magi2RefinerNoise, src.Seed, tw, th, src.Audio);

            ProcessStartInfo si = new ProcessStartInfo(py, args);
            si.UseShellExecute = false;
            si.CreateNoWindow = true;
            si.RedirectStandardOutput = true;
            si.RedirectStandardError = true;
            si.StandardOutputEncoding = Encoding.UTF8;
            si.StandardErrorEncoding = Encoding.UTF8;
            si.WorkingDirectory = Magi2RefinerPackRoot(exe);
            try
            {
                // worker 只把这两个当提示用：显存分块大小和桌面余量，不是硬上限
                long vfree = 0, vtotal = 0;
                Core.GpuMemory(out vfree, out vtotal);
                if (vfree > 0)
                {
                    Magi2AutoBudget ab = PlanMagi2AutoBudget(true, false, vfree, vtotal, 0, 0, 0, false, false);
                    if (ab.Error.Length == 0)
                    {
                        si.EnvironmentVariables["TELA_REFINER_VRAM_GIB"] = ab.VramGb.ToString(CultureInfo.InvariantCulture);
                        si.EnvironmentVariables["TELA_REFINER_RESERVE_MIB"] = ab.VramReserveMiB.ToString(CultureInfo.InvariantCulture);
                        Log("MAGI-2 精修分块参考：显存 " + ab.VramGb + " GiB（空闲 " + vfree + " MiB / 总 " + vtotal + " MiB）");
                    }
                    else Log("MAGI-2 精修：算不出显存预算（" + ab.Error + "），交给 worker 自己按空闲显存选分块。");
                }
                // 精修是独立进程，别把第一步的环境变量带进去
                // 用 Remove 而不是赋 null：StringDictionary 赋 null 不保证真的把变量移除
                si.EnvironmentVariables.Remove(Magi2RefinerJobEnv);
                si.EnvironmentVariables.Remove("TELA_STUDIO_PROGRESS");
                si.EnvironmentVariables.Remove("TELA_MAGI2_PREVIEW_STEP");
            }
            catch { }

            List<string> tail = new List<string>();
            DataReceivedEventHandler onLine = delegate(object s, DataReceivedEventArgs e)
            {
                if (e.Data == null) return;
                string line = e.Data.Trim();
                if (line.Length == 0) return;
                lock (tail)
                {
                    tail.Add(line.Length > 300 ? line.Substring(0, 300) : line);
                    if (tail.Count > 20) tail.RemoveAt(0);
                }
                if (line.StartsWith("[refiner] ", StringComparison.Ordinal))
                {
                    string stage = line.Substring(10).Trim();
                    SetStatusQuiet("MAGI-2 精修：" + stage);
                    bool dense = stage.StartsWith("精修 ", StringComparison.Ordinal)
                        || stage.StartsWith("解码 ", StringComparison.Ordinal);
                    int cur, tot;
                    if (dense && TryParseRefinerProgress(stage, out cur, out tot) && tot > 0)
                    {
                        int pct = (int)(100.0 * cur / tot);
                        if (cur == 1 || cur == tot || pct % 10 == 0) Log("  " + stage);
                        try
                        {
                            int v = Math.Max(0, Math.Min(100, pct));
                            if (InvokeRequired) BeginInvoke((Action)delegate { bar.Style = ProgressBarStyle.Continuous; bar.Value = v; });
                            else { bar.Style = ProgressBarStyle.Continuous; bar.Value = v; }
                        }
                        catch { }
                    }
                    else Log("  " + stage);
                }
                else Log("  " + (line.Length > 220 ? line.Substring(0, 220) : line));
            };

            int exit = -1;
            try
            {
                using (Process pr = new Process())
                {
                    pr.StartInfo = si;
                    pr.OutputDataReceived += onLine;
                    pr.ErrorDataReceived += onLine;
                    magiProc = pr;
                    pr.Start();
                    pr.BeginOutputReadLine();
                    pr.BeginErrorReadLine();
                    while (!pr.HasExited)
                    {
                        if (cancelRequested) { try { pr.Kill(); } catch { } break; }
                        Thread.Sleep(300);
                    }
                    try { pr.WaitForExit(5000); } catch { }
                    // 补一次无参 WaitForExit：把异步收到的输出冲刷完，报错时才不会漏掉 Python 的最后一行
                    try { if (pr.HasExited) pr.WaitForExit(); } catch { }
                    try { exit = pr.ExitCode; } catch { }
                    magiProc = null;
                }
            }
            catch (Exception ex)
            {
                magiProc = null;
                Magi2DropPartial(partial);
                return "启动精修进程失败：" + ex.Message;
            }

            if (cancelRequested)
            {
                Magi2DropPartial(partial);
                return "已取消精修";
            }
            if (exit != 0)
            {
                Magi2DropPartial(partial);
                string why2 = "";
                lock (tail) if (tail.Count > 0)
                    why2 = Environment.NewLine + Environment.NewLine + "精修最后说：" + Environment.NewLine
                        + string.Join(Environment.NewLine, tail.ToArray());
                return "精修进程退出码 " + exit + "（0 才算正常）" + why2;
            }
            try
            {
                if (!File.Exists(partial) || new FileInfo(partial).Length < 128)
                {
                    Magi2DropPartial(partial);
                    return "精修进程正常退出，但没写出成片。";
                }
                File.Move(partial, target);
            }
            catch (Exception ex)
            {
                Magi2DropPartial(partial);
                return "保存精修成片失败：" + ex.Message;
            }
            refined = target;
            return "";
        }

        /// <summary>解析 worker 的「精修 12 / 30 层」「解码 40 / 125 帧」两行进度。</summary>
        internal static bool TryParseRefinerProgress(string stage, out int cur, out int tot)
        {
            cur = 0; tot = 0;
            try
            {
                int sp = stage.IndexOf(' ');
                int slash = stage.IndexOf('/');
                if (sp < 0 || slash <= sp) return false;
                if (!int.TryParse(stage.Substring(sp + 1, slash - sp - 1).Trim(), out cur)) return false;
                string rest = stage.Substring(slash + 1).Trim();
                int sp2 = rest.IndexOf(' ');
                if (sp2 > 0) rest = rest.Substring(0, sp2);
                return int.TryParse(rest, out tot);
            }
            catch { return false; }
        }

        /// <summary>删掉没写完的精修临时文件。取消或失败时 worker 起的 ffmpeg 可能还攥着它，
        /// 直接删会失败并被 catch 吞掉，所以重试几次；还删不掉就写进日志，别让垃圾悄悄留下。</summary>
        void Magi2DropPartial(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            for (int i = 0; i < 6; i++)
            {
                try { if (!File.Exists(path)) return; File.Delete(path); return; }
                catch { Thread.Sleep(400); }
            }
            try { if (File.Exists(path)) Log("MAGI-2 精修：临时文件删不掉（可能还有进程占着），可以稍后手动删：" + path); }
            catch { }
        }

        /// <summary>从 samples.safetensors 的文件头读出实际采样尺寸（潜变量宽高 × 16）。
        /// worker 是按采样数据自己的尺寸算目标分辨率的；引擎要是把请求尺寸取整过，
        /// Studio 用请求值算出来的目标会被 worker 判「目标分辨率与采样结果不符」。
        /// 读不出来就返回 false，调用方退回请求值。</summary>
        internal static bool Magi2ReadSamplesSize(string samples, out int w, out int h)
        {
            w = 0; h = 0;
            try
            {
                if (string.IsNullOrEmpty(samples) || !File.Exists(samples)) return false;
                using (FileStream fs = new FileStream(samples, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    byte[] head = new byte[8];
                    if (fs.Read(head, 0, 8) != 8) return false;
                    long len = 0;
                    for (int k = 7; k >= 0; k--) len = (len << 8) | (long)head[k];   // safetensors：小端 uint64 = 头部长度
                    if (len <= 0 || len > 4L * 1024 * 1024) return false;
                    byte[] buf = new byte[len];
                    int got = 0;
                    while (got < len)
                    {
                        int n = fs.Read(buf, got, (int)(len - got));
                        if (n <= 0) break;
                        got += n;
                    }
                    if (got != len) return false;
                    string json = Encoding.UTF8.GetString(buf);
                    // 只找 "video" 这个张量的 shape：{"video":{"dtype":"F32","shape":[48,T,H,W],...}}
                    int i = json.IndexOf("\"video\"", StringComparison.Ordinal);
                    if (i < 0) return false;
                    int s = json.IndexOf("\"shape\"", i, StringComparison.Ordinal);
                    if (s < 0) return false;
                    int lb = json.IndexOf('[', s);
                    int rb = lb < 0 ? -1 : json.IndexOf(']', lb);
                    if (lb < 0 || rb < 0) return false;
                    string[] parts = json.Substring(lb + 1, rb - lb - 1).Split(',');
                    if (parts.Length < 4) return false;
                    int latH, latW;
                    if (!int.TryParse(parts[parts.Length - 2].Trim(), out latH)) return false;
                    if (!int.TryParse(parts[parts.Length - 1].Trim(), out latW)) return false;
                    if (latH <= 0 || latW <= 0 || latH > 4096 || latW > 4096) return false;
                    w = latW * 16; h = latH * 16;
                    return true;
                }
            }
            catch { return false; }
        }
    }
}
