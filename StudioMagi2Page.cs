// StudioMagi2Page.cs - MAGI-2 生视频页（独立 tela render 命令行）
// 引擎用分享版的 tela.exe（0.6.3 + MAGI-2 显存优化补丁），不走 H3 的 serve。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace TelaStudio
{
    public partial class MainForm
    {
        TabPage tabMagi;
        TextBox txtMagiRoot, txtMagiExe, txtMagiPrompt;
        ListBox lstMagiImages;                    // 首帧（1 张）或 R2V 参考图（1–4 张）
        readonly List<string> magi2Images = new List<string>();
        Label lblMagiImgCount;
        Button btnMagiImgAdd, btnMagiImgRemove, btnMagiImgClear;
        TextBox txtMagiVideo, txtMagiAudioRef;
        Label lblMagiVideo, lblMagiAudio;
        Button btnMagiVideoPick, btnMagiVideoClear, btnMagiAudioPick, btnMagiAudioClear;
        ComboBox cboMagiMode, cboMagiRes, cboMagiAspect, cboMagiFps, cboMagiLora;
        ComboBox cboMagiModel;                 // 主模型版本（diffusion_models 下的目录名/单文件名）
        ComboBox cboMagiTe;                    // 文本编码器（text_encoder 下的分片/safetensors/gguf）
        NumericUpDown numMagiSec, numMagiSteps, numMagiSeed, numMagiVram, numMagiRam;
        NumericUpDown numMagiW, numMagiH;      // 宽高：可直接改（16 的倍数），预设会回填这里
        CheckBox chkMagiAudio, chkMagiSpark, chkMagiPreview;
        CheckBox chkMagiRefiner, chkMagiRefAuto;      // Refiner 二采开关 / 原片出来后自动精修
        ComboBox cboMagiRefScale;                     // 训练尺寸 | 精确 2 倍
        NumericUpDown numMagiRefNoise;                // 重绘强度 1..600
        TextBox txtMagiRefDir, txtMagiRefLoraDir, txtMagiRefPython;
        Button btnMagiRefineOnly;                    // 只精修上次原片（不重新生成）
        Label lblMagiRefHint;
        Button btnMagiStart, btnMagiQueue;
        Label lblMagiHint;
        Process magiProc;
        bool magiSizeSync;                     // 预设回填宽高时，别被 ValueChanged 当成"用户手改"
        int magi2LastResIndex, magi2LastAspectIndex;   // 选「自定义…」取消时退回上一个预设
        internal const int Magi2PageDesignH = 474;      // 比普通页 347 高：多了参考视频/音频两行

        // 分享版工作台的官方尺寸表：行 = 360p/480p/540p/720p，列 = 16:9 / 9:16 / 1:1。
        // 这些是原表里的 12 个值，原样保留；其它画幅按同一档的像素量换算，宽高取 16 的倍数。
        internal static readonly string[] Magi2ResNames = new string[] { "360p", "480p", "540p", "720p", "1080p" };
        internal static readonly string[] Magi2AspectNames = new string[] {
            "16:9", "9:16", "1:1", "4:3", "3:4", "3:2", "2:3", "4:5", "5:4",
            "21:9", "9:21", "2:1", "1:2", "2.39:1", "1:2.39" };
        static readonly double[] Magi2AspectVals = new double[] {
            16.0 / 9.0, 9.0 / 16.0, 1.0, 4.0 / 3.0, 3.0 / 4.0, 3.0 / 2.0, 2.0 / 3.0,
            4.0 / 5.0, 5.0 / 4.0, 21.0 / 9.0, 9.0 / 21.0, 2.0, 0.5, 2.39, 1.0 / 2.39 };
        static readonly int[] Magi2TierArea = new int[] {
            640 * 352, 848 * 480, 896 * 512, 1280 * 720, 1920 * 1088 };
        static readonly int[,,] Magi2SizeTable = new int[,,] {
            { { 640, 352 }, { 352, 640 }, { 480, 480 } },
            { { 848, 480 }, { 480, 848 }, { 640, 640 } },
            { { 896, 512 }, { 512, 896 }, { 720, 720 } },
            { { 1280, 720 }, { 720, 1280 }, { 960, 960 } },
            { { 1920, 1088 }, { 1088, 1920 }, { 1440, 1440 } }
        };

        /// <summary>tela 0.6.3 的 MAGI-2 参数校验：宽高 ≥ 32、必须是 16 的倍数（源码 options.cpp validate_request）。</summary>
        internal static bool Magi2SizeValid(int w, int h)
        {
            return w >= 32 && h >= 32 && w <= 4096 && h <= 4096 && (w % 16) == 0 && (h % 16) == 0;
        }

        /// <summary>把任意宽高夹到 32–4096 并对齐到最近的 16 倍数。</summary>
        internal static int Magi2Snap16(int v)
        {
            if (v < 32) v = 32;
            if (v > 4096) v = 4096;
            int s = (int)Math.Round(v / 16.0, MidpointRounding.AwayFromZero) * 16;
            if (s < 32) s = 32;
            if (s > 4096) s = 4096;
            return s;
        }

        static int Magi2AreaForTier(int tier)
        {
            if (tier < 0) tier = 0;
            if (tier >= Magi2TierArea.Length) tier = Magi2TierArea.Length - 1;
            return Magi2TierArea[tier];
        }

        /// <summary>按像素量 + 画幅算一组 16 倍数的宽高；尽量贴近指定比例，其次贴近像素量。</summary>
        internal static void Magi2AutoSize(int area, double aspect, out int w, out int h)
        {
            if (area <= 0) area = 640 * 352;
            if (!(aspect > 0.01)) aspect = 16.0 / 9.0;
            w = 640; h = 352;
            double tw = Math.Sqrt(area * aspect), th = Math.Sqrt(area / aspect);
            int wc = Math.Max(32, (int)Math.Round(tw / 16.0) * 16);
            int hc = Math.Max(32, (int)Math.Round(th / 16.0) * 16);
            double best = double.MaxValue;
            for (int i = -4; i <= 4; i++)
            {
                for (int j = -4; j <= 4; j++)
                {
                    int ww = wc + i * 16, hh = hc + j * 16;
                    if (!Magi2SizeValid(ww, hh)) continue;
                    double ratioErr = Math.Abs(Math.Log(((double)ww / hh) / aspect));
                    double areaErr = Math.Abs(Math.Log((double)ww * hh / area));
                    double score = ratioErr * 100.0 + areaErr;   // 比例优先，面积次之
                    if (score < best) { best = score; w = ww; h = hh; }
                }
            }
        }

        /// <summary>分辨率档（0..4）+ 画幅（0..14）→ 宽高。原表的 12 个值保持不动，其余按同档像素量换算。</summary>
        internal static void Magi2SizeFor(int tier, int aspect, out int w, out int h)
        {
            if (tier >= 0 && tier < Magi2SizeTable.GetLength(0) && aspect >= 0 && aspect <= 2)
            {
                w = Magi2SizeTable[tier, aspect, 0];
                h = Magi2SizeTable[tier, aspect, 1];
                return;
            }
            if (aspect < 0 || aspect >= Magi2AspectVals.Length) aspect = 0;
            if (tier < 0 || tier >= Magi2ResNames.Length) tier = 0;
            Magi2AutoSize(Magi2AreaForTier(tier), Magi2AspectVals[aspect], out w, out h);
        }

        /// <summary>给定宽高，找最接近的预设画幅索引（差 3% 以内才算）；找不到返回 -1。</summary>
        internal static int Magi2MatchAspectIndex(int w, int h)
        {
            if (w <= 0 || h <= 0) return -1;
            double r = (double)w / h;
            int best = -1; double bestErr = double.MaxValue;
            for (int i = 0; i < Magi2AspectVals.Length; i++)
            {
                double e = Math.Abs(Math.Log(r / Magi2AspectVals[i]));
                if (e < bestErr) { bestErr = e; best = i; }
            }
            return bestErr <= 0.03 ? best : -1;
        }

        /// <summary>MAGI-2 模型目录里自动找到的必需文件（全部为绝对路径）。</summary>
        internal class Magi2Paths
        {
            public string Checkpoint = "", TextEncoder = "", Tokenizer = "", TurboVae = "";
            public string WanVae = "", WanTmap = "", EarVae = "", EarTmap = "", AudioStats = "", LorasDir = "";
            public string ModelKey = "", ModelLabel = "";   // 选中的主模型（diffusion_models 下的目录名/文件名）
            public string TextEncoderKey = "", TextEncoderLabel = "";
            public string Error = "";
        }

        /// <summary>一个可选的主模型版本：分片目录或单文件。</summary>
        internal class Magi2ModelPick
        {
            public string Key = "";          // 目录名 或 文件名（保存到 settings / 生成记录）
            public string Display = "";      // 下拉框显示文本
            public string Checkpoint = "";   // model.safetensors.index.json 或单 .safetensors
            public override string ToString() { return Display; }
        }

        /// <summary>文本编码器候选：分片索引、单 .safetensors 或 .gguf 单文件。</summary>
        internal class Magi2EncoderPick
        {
            public string Key = "";       // 文件名（index.json / xxx.safetensors / xxx.gguf）
            public string Display = "";
            public string Path = "";
            public override string ToString() { return Display; }
        }

        /// <summary>一次 MAGI-2 生成请求（UI 线程填好，worker 只读）。</summary>
        internal class Magi2Req
        {
            public string Mode = "t2v";              // t2v | i2v | r2v
            public string Prompt = "", PromptFile = "", Image = "", Output = "";
            public List<string> Images = new List<string>();   // R2V 参考图 1..4（i2v 只取第 1 张）
            public string Video = "";                 // R2V 参考视频（1 段）
            public string AudioRef = "";              // R2V 参考音频（已编码成 .safetensors）
            public int Width, Height, Frames, Steps = 16, Seed = -1;
            public double Fps = 12.5;
            public bool Audio, Spark;
            public string Lora = "";
            public double LoraStrength = 1.0;
            public double VramGb, RamGb;              // 0 = 自动（启动前按实际空闲算数值预算）
        }

        /// <summary>MAGI-2 自动预算（移植 TELA-MAGI2-Refiner 工作台 ui/magi.mjs 的 resourcePlan）。</summary>
        internal class Magi2AutoBudget
        {
            public int VramGb, RamGb;               // 算出的 GiB（只对自动项有意义）
            public int VramReserveMiB;              // → TELA_MAGI2_AUTO_RESERVE_MIB
            public int HostPinLimitGb;              // >0 → TELA_HOST_PIN_LIMIT_MB = 值×1024
            public string Error = "";
        }

        /// <summary>自动显存的目标预留 MiB：总显存/16，按 64 MiB 向上取整，限 768–2048。</summary>
        internal static long Magi2AutoVramReserveMiB(long freeMb, long totalMb)
        {
            long total = totalMb > 0 ? totalMb : freeMb;
            long r = (long)Math.Ceiling(total / 16.0 / 64.0) * 64;
            if (r < 768) r = 768;
            if (r > 2048) r = 2048;
            return r;
        }

        /// <summary>
        /// 自动预算（纯算术，不碰显卡）：显存 = floor((空闲 − 预留)/1024) GiB，不足 1 GiB 报错；
        /// 内存 = max(1, floor(min(可用×2/3, max(可用/3, 可用−14)))) GiB；总内存 ≥120 GiB 且可用
        /// 提交额度够时，工作台另有 72/80 GiB + 锁页 40/48 GiB 两档，原样移植。
        /// 开动态预览时按工作台再给显存预留加 512 MiB（预览复用采样间隙的解码工作区）。
        /// </summary>
        internal static Magi2AutoBudget PlanMagi2AutoBudget(bool vramAuto, bool ramAuto,
            long vramFreeMb, long vramTotalMb, double availPhysGb, double totalPhysGb,
            double commitHeadroomGb, bool hasPinEnv, bool previewOn = false)
        {
            Magi2AutoBudget b = new Magi2AutoBudget();
            if (vramAuto)
            {
                if (vramFreeMb <= 0)
                { b.Error = "读不到空闲显存（nvidia-smi），显存 0=自动算不了；请手填显存预算。"; return b; }
                long reserve = Magi2AutoVramReserveMiB(vramFreeMb, vramTotalMb);
                if (previewOn) reserve += 512;
                long gb = (long)Math.Floor((vramFreeMb - reserve) / 1024.0);
                if (gb < 1)
                {
                    b.Error = "显存自动不够：空闲 " + vramFreeMb + " MiB，目标预留 " + reserve
                        + " MiB 后不足 1 GiB。请先释放显存，或手填显存预算。";
                    return b;
                }
                b.VramGb = (int)Math.Min(gb, 100000L);
                b.VramReserveMiB = (int)reserve;
            }
            if (ramAuto)
            {
                if (!(availPhysGb > 0) || double.IsNaN(availPhysGb) || double.IsInfinity(availPhysGb))
                { b.Error = "读不到可用内存，内存 0=自动算不了；请手填内存预算。"; return b; }
                double normal = Math.Min(availPhysGb * 2.0 / 3.0, Math.Max(availPhysGb / 3.0, availPhysGb - 14.0));
                int ram = (int)Math.Floor(normal);
                if (ram < 1) ram = 1;
                if (!hasPinEnv && totalPhysGb >= 120 && !double.IsNaN(commitHeadroomGb) && commitHeadroomGb > 0)
                {
                    double available = Math.Min(availPhysGb, commitHeadroomGb);
                    if (available >= 100) { ram = Math.Max(ram, 80); b.HostPinLimitGb = 48; }
                    else if (available >= 92) { ram = Math.Max(ram, 72); b.HostPinLimitGb = 40; }
                }
                b.RamGb = ram;
            }
            return b;
        }

        /// <summary>动态预览起始步：与工作台一致 min(2, 步数)；0 表示不启用。</summary>
        internal static int Magi2PreviewStartStep(int steps)
        {
            return steps <= 0 ? 0 : Math.Min(2, steps);
        }

        /// <summary>按引擎的 due() 规则列出预览会在哪些步更新（起始步起每 2 步，最后一步必更）。</summary>
        internal static string Magi2PreviewStepList(int start, int steps)
        {
            if (start <= 0 || steps <= 0 || start > steps) return "";
            List<string> a = new List<string>();
            for (int s = start; s <= steps; s++)
                if (s == steps || (s - start) % 2 == 0) a.Add(s.ToString(CultureInfo.InvariantCulture));
            return string.Join("、", a.ToArray());
        }

        /// <summary>引擎的动画预览包：width×height×frames×3 的原始 RGB（逐帧连续，每像素 R,G,B）。</summary>
        internal class Magi2PreviewPacket
        {
            public int Step, Width, Height, Frames;
            public bool Turbo;
            public byte[] Rgb;
        }

        /// <summary>
        /// 逐行收 `[magi2.preview] step=… width=… height=… frames=… mode=… rgb=<base64>`。
        /// 引擎一行就发完；这里也容忍 base64 被换行拆开。Feed 返回 true = 这行属于预览（吞掉，不能当日志）。
        /// </summary>
        internal class Magi2PreviewReader
        {
            int step, w, h, frames; bool turbo; int need;
            StringBuilder b64;

            public bool Feed(string line, out Magi2PreviewPacket done)
            {
                done = null;
                if (line == null) return false;
                line = line.TrimEnd('\r');
                if (b64 == null)
                {
                    if (!line.StartsWith("[magi2.preview]", StringComparison.Ordinal)) return false;
                    int p = line.IndexOf(" rgb=", StringComparison.Ordinal);
                    if (p < 0) return true;               // 残头，吞掉
                    string mode = "";
                    step = w = h = frames = 0;
                    foreach (string tok in line.Substring(0, p).Split(' '))
                    {
                        int eq = tok.IndexOf('=');
                        if (eq <= 0) continue;
                        string k = tok.Substring(0, eq), v = tok.Substring(eq + 1);
                        if (k == "step") int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out step);
                        else if (k == "width") int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out w);
                        else if (k == "height") int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out h);
                        else if (k == "frames") int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out frames);
                        else if (k == "mode") mode = v;
                    }
                    // 跟工作台同口径：缩略图 ≤448×448、最多 12 帧（引擎实际最多 7 帧）。
                    if (step < 1 || w < 1 || h < 1 || frames < 1 || w > 448 || h > 448 || frames > 12
                        || (mode != "turbo" && mode != "latent")) return true;
                    turbo = mode == "turbo";
                    need = w * h * frames * 4;             // base64 字符数（w*h*frames*3 恰能被 3 整除）
                    b64 = new StringBuilder(need + 8);
                    b64.Append(line.Substring(p + 5));
                }
                else b64.Append(line);

                if (b64.Length > need) { b64 = null; return true; }
                if (b64.Length < need) return true;
                try
                {
                    byte[] raw = Convert.FromBase64String(b64.ToString());
                    if (raw.Length == w * h * frames * 3)
                    {
                        Magi2PreviewPacket pk = new Magi2PreviewPacket();
                        pk.Step = step; pk.Width = w; pk.Height = h; pk.Frames = frames;
                        pk.Turbo = turbo; pk.Rgb = raw;
                        done = pk;
                    }
                }
                catch { }
                b64 = null;
                return true;
            }
        }

        static string Magi2Q(string s)
        {
            return "\"" + (s ?? "").Replace("\"", "\\\"") + "\"";
        }

        /// <summary>scan diffusion_models：先分片目录（有 model.safetensors.index.json），再单文件目录，最后顶层单文件。</summary>
        internal static List<Magi2ModelPick> ListMagi2Models(string root)
        {
            List<Magi2ModelPick> list = new List<Magi2ModelPick>();
            try
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return list;
                string dm = Path.Combine(root, "diffusion_models");
                if (!Directory.Exists(dm)) return list;
                string[] dirs = Directory.GetDirectories(dm);
                Array.Sort(dirs);
                foreach (string d in dirs)
                {
                    string idx = Path.Combine(d, "model.safetensors.index.json");
                    if (!File.Exists(idx)) continue;
                    string name = Path.GetFileName(d);
                    Magi2ModelPick m = new Magi2ModelPick();
                    m.Key = name; m.Display = name + "（分片）"; m.Checkpoint = idx;
                    list.Add(m);
                }
                foreach (string d in dirs)
                {
                    string name = Path.GetFileName(d);
                    bool have = false;
                    foreach (Magi2ModelPick m in list)
                        if (string.Equals(m.Key, name, StringComparison.OrdinalIgnoreCase)) { have = true; break; }
                    if (have) continue;
                    string[] sf = Directory.GetFiles(d, "*.safetensors");
                    if (sf.Length != 1) continue;
                    Magi2ModelPick one = new Magi2ModelPick();
                    one.Key = name; one.Display = name + "（单文件）"; one.Checkpoint = sf[0];
                    list.Add(one);
                }
                string[] top = Directory.GetFiles(dm, "*.safetensors");
                Array.Sort(top);
                foreach (string f in top)
                {
                    string name = Path.GetFileName(f);
                    if (name.IndexOf("audio_latent", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    bool have = false;
                    foreach (Magi2ModelPick m in list)
                        if (string.Equals(m.Key, name, StringComparison.OrdinalIgnoreCase)) { have = true; break; }
                    if (have) continue;
                    Magi2ModelPick one = new Magi2ModelPick();
                    one.Key = name; one.Display = name + "（单文件）"; one.Checkpoint = f;
                    list.Add(one);
                }
            }
            catch { }
            return list;
        }

        /// <summary>text_encoder 下的文本编码器候选：有分片索引先算一个，被索引引用的分片不单列；其余单 safetensors 和 gguf 各算一个。</summary>
        internal static List<Magi2EncoderPick> ListMagi2TextEncoders(string root)
        {
            List<Magi2EncoderPick> list = new List<Magi2EncoderPick>();
            try
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return list;
                string te = Path.Combine(root, "text_encoder");
                if (!Directory.Exists(te)) return list;
                string idx = Path.Combine(te, "model.safetensors.index.json");
                string idxText = "";
                bool hasIndex = File.Exists(idx);
                if (hasIndex)
                {
                    try { idxText = File.ReadAllText(idx); } catch { }
                    Magi2EncoderPick e0 = new Magi2EncoderPick();
                    e0.Key = "model.safetensors.index.json"; e0.Display = "Qwen3.5-27B BF16（分片）"; e0.Path = idx;
                    list.Add(e0);
                }
                string[] sf = Directory.GetFiles(te, "*.safetensors");
                Array.Sort(sf);
                foreach (string f in sf)
                {
                    string n = Path.GetFileName(f);
                    if (hasIndex && idxText.Length > 0 && idxText.IndexOf("\"" + n + "\"", StringComparison.Ordinal) >= 0) continue;
                    Magi2EncoderPick e = new Magi2EncoderPick();
                    e.Key = n; e.Display = n + "（单文件）"; e.Path = f;
                    list.Add(e);
                }
                string[] gg = Directory.GetFiles(te, "*.gguf");
                Array.Sort(gg);
                foreach (string f in gg)
                {
                    string n = Path.GetFileName(f);
                    string stem = n.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) ? n.Substring(0, n.Length - 5) : n;
                    Magi2EncoderPick e = new Magi2EncoderPick();
                    e.Key = n; e.Display = stem + "（GGUF）"; e.Path = f;
                    list.Add(e);
                }
            }
            catch { }
            return list;
        }

        /// <summary>从 MAGI-2 模型根目录自动找齐权重/组件。modelKey / textEncoderKey 为空或找不到时用第一套。缺件直接写 Error。</summary>
        internal static Magi2Paths ResolveMagi2Paths(string root, string modelKey = "", string textEncoderKey = "")
        {
            Magi2Paths p = new Magi2Paths();
            try
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
                {
                    p.Error = "MAGI-2 模型目录不存在：" + (root ?? "");
                    return p;
                }
                List<Magi2ModelPick> models = ListMagi2Models(root);
                if (models.Count > 0)
                {
                    Magi2ModelPick pick = null;
                    if (!string.IsNullOrEmpty(modelKey))
                        foreach (Magi2ModelPick m in models)
                            if (string.Equals(m.Key, modelKey, StringComparison.OrdinalIgnoreCase)) { pick = m; break; }
                    if (pick == null) pick = models[0];
                    p.Checkpoint = pick.Checkpoint;
                    p.ModelKey = pick.Key;
                    p.ModelLabel = pick.Display;
                }

                string te = Path.Combine(root, "text_encoder");
                if (Directory.Exists(te))
                {
                    List<Magi2EncoderPick> encs = ListMagi2TextEncoders(root);
                    Magi2EncoderPick ep = null;
                    if (!string.IsNullOrEmpty(textEncoderKey))
                        foreach (Magi2EncoderPick e in encs)
                            if (string.Equals(e.Key, textEncoderKey, StringComparison.OrdinalIgnoreCase)) { ep = e; break; }
                    if (ep == null && encs.Count > 0) ep = encs[0];
                    if (ep != null)
                    {
                        p.TextEncoder = ep.Path;
                        p.TextEncoderKey = ep.Key;
                        p.TextEncoderLabel = ep.Display;
                    }
                    if (File.Exists(Path.Combine(te, "tokenizer.json"))) p.Tokenizer = te;
                    else
                    {
                        string[] sd = Directory.GetDirectories(te);
                        Array.Sort(sd);
                        foreach (string d in sd)
                            if (File.Exists(Path.Combine(d, "tokenizer.json"))) { p.Tokenizer = d; break; }
                    }
                }

                string tv = Path.Combine(root, "turbo_vae", "model.safetensors");
                if (File.Exists(tv)) p.TurboVae = tv;

                string wv = Path.Combine(root, "Wan2.2_VAE.pth");
                if (File.Exists(wv)) p.WanVae = wv;

                string ev = Path.Combine(root, "ear_vae.pyt");
                if (File.Exists(ev)) p.EarVae = ev;

                try
                {
                    string[] stats = Directory.GetFiles(root, "audio_latent_stats.safetensors", SearchOption.AllDirectories);
                    if (stats.Length > 0) p.AudioStats = stats[0];
                }
                catch { }

                string ld = Path.Combine(root, "loras");
                if (Directory.Exists(ld)) p.LorasDir = ld;

                List<string> miss = new List<string>();
                if (p.Checkpoint.Length == 0) miss.Add("diffusion_models 下的 MAGI-2 主模型（model.safetensors.index.json）");
                if (p.TextEncoder.Length == 0) miss.Add("text_encoder 下的文本编码器");
                if (p.Tokenizer.Length == 0) miss.Add("text_encoder 下的 tokenizer.json");
                if (p.TurboVae.Length == 0) miss.Add("turbo_vae\\model.safetensors");
                if (miss.Count > 0) p.Error = "MAGI-2 模型目录缺：" + string.Join("；", miss.ToArray());
            }
            catch (Exception ex) { p.Error = "扫描 MAGI-2 模型目录失败：" + ex.Message; }
            return p;
        }

        /// <summary>拼 tela render 的 MAGI-2 参数（抽出来给自检用）。</summary>
        internal static string BuildMagi2Args(Magi2Req r, Magi2Paths p)
        {
            List<string> a = new List<string>();
            a.Add("render");
            a.Add("--offline");
            a.Add("--preview"); a.Add("off");
            a.Add("--checkpoint"); a.Add(Magi2Q(p.Checkpoint));
            a.Add("--text-encoder"); a.Add(Magi2Q(p.TextEncoder));
            a.Add("--tokenizer"); a.Add(Magi2Q(p.Tokenizer));
            a.Add("--turbo-vae"); a.Add(Magi2Q(p.TurboVae));
            a.Add("--size"); a.Add(r.Width + "x" + r.Height);
            a.Add("--frames"); a.Add(r.Frames.ToString(CultureInfo.InvariantCulture));
            a.Add("--fps"); a.Add(r.Fps.ToString("0.###", CultureInfo.InvariantCulture));
            a.Add("--seed"); a.Add(r.Seed.ToString(CultureInfo.InvariantCulture));
            a.Add("--steps"); a.Add(r.Steps.ToString(CultureInfo.InvariantCulture));
            a.Add("--prompt"); a.Add(Magi2Q("@" + r.PromptFile));
            a.Add("-o"); a.Add(Magi2Q(r.Output));
            if (r.VramGb > 0) { a.Add("--vram-budget"); a.Add(((int)Math.Round(r.VramGb)).ToString() + "gb"); }
            if (r.RamGb > 0) { a.Add("--ram-budget"); a.Add(((int)Math.Round(r.RamGb)).ToString() + "gb"); }

            List<string> imgs = new List<string>();
            if (r.Images != null)
                foreach (string s in r.Images) if (!string.IsNullOrEmpty(s)) imgs.Add(s);
            if (imgs.Count == 0 && !string.IsNullOrEmpty(r.Image)) imgs.Add(r.Image);

            if (r.Mode == "i2v" && imgs.Count > 0)
            {
                a.Add("--video-vae"); a.Add(Magi2Q(p.WanTmap.Length > 0 ? p.WanTmap : p.WanVae));
                a.Add("--ref"); a.Add(Magi2Q(imgs[0]));   // 多量化版 MAGI-2 的图生视频用 --ref，不收 --first-frame
            }
            else if (r.Mode == "r2v" && (imgs.Count > 0 || !string.IsNullOrEmpty(r.Video)))
            {
                a.Add("--video-vae"); a.Add(Magi2Q(p.WanTmap.Length > 0 ? p.WanTmap : p.WanVae));
                int n = Math.Min(4, imgs.Count);     // 分享版工作台限制：参考生成最多 4 张图片
                for (int i = 0; i < n; i++)
                {
                    a.Add("--r2v-image-" + (i + 1).ToString(CultureInfo.InvariantCulture));
                    a.Add(Magi2Q(imgs[i]));
                }
                if (!string.IsNullOrEmpty(r.Video))
                {
                    a.Add("--r2v-video"); a.Add(Magi2Q(r.Video));
                }
                if (!string.IsNullOrEmpty(r.AudioRef))
                {
                    a.Add("--r2v-audio"); a.Add(Magi2Q(r.AudioRef));
                }
            }

            if (r.Audio)
            {
                a.Add("--audio-vae"); a.Add(Magi2Q(p.EarTmap.Length > 0 ? p.EarTmap : p.EarVae));
                a.Add("--audio-latent-stats"); a.Add(Magi2Q(p.AudioStats));
            }
            if (r.Spark)
            {
                a.Add("--spark"); a.Add("on");
                a.Add("--spark-mode"); a.Add("grouped");
                a.Add("--spark-topk"); a.Add("0.25");
            }
            else { a.Add("--spark"); a.Add("off"); }
            if (!string.IsNullOrEmpty(r.Lora))
            {
                a.Add("--lora");
                a.Add(Magi2Q(r.Lora + ":" + r.LoraStrength.ToString("0.##", CultureInfo.InvariantCulture) + ":branch"));
            }
            if (!string.IsNullOrEmpty(r.Lora) || r.Mode == "r2v")
            {
                a.Add("--metadata"); a.Add("none");
            }
            return string.Join(" ", a.ToArray());
        }

        static string FindMagi2ExeDefault()
        {
            try
            {
                string baseDir = AppInfo.AppDir.TrimEnd('\\', '/');
                string parent = Path.GetDirectoryName(baseDir);
                string[] cands = new string[] {
                    Path.Combine(parent, "magi2-Tela", "TELA-MAGI2-Refiner", "bin", "tela.exe"),
                    Path.Combine(parent, "magi2-Tela", "tela", "bin", "tela.exe"),
                    Path.Combine(baseDir, "magi2-Tela", "TELA-MAGI2-Refiner", "bin", "tela.exe")
                };
                foreach (string c in cands) if (File.Exists(c)) return c;
            }
            catch { }
            return "";
        }

        static string FindMagi2RootDefault()
        {
            try
            {
                string baseDir = AppInfo.AppDir.TrimEnd('\\', '/');
                string parent = Path.GetDirectoryName(baseDir);
                string[] cands = new string[] {
                    Path.Combine(parent, "magi2-Tela", "magi2"),
                    Path.Combine(baseDir, "magi2-Tela", "magi2")
                };
                foreach (string c in cands) if (Directory.Exists(c)) return c;
            }
            catch { }
            return "";
        }

        void RefreshMagi2Loras()
        {
            if (cboMagiLora == null) return;
            string cur = cboMagiLora.SelectedIndex > 0 && cboMagiLora.SelectedItem != null ? cboMagiLora.SelectedItem.ToString() : "";
            cboMagiLora.Items.Clear();
            cboMagiLora.Items.Add("（不挂 LoRA）");
            Magi2Paths p = ResolveMagi2Paths((txtMagiRoot.Text ?? "").Trim(), SelectedMagi2ModelKey(), SelectedMagi2TextEncoderKey());
            if (p.LorasDir.Length > 0)
            {
                try
                {
                    string[] fs = Directory.GetFiles(p.LorasDir, "*.safetensors");
                    Array.Sort(fs);
                    foreach (string f in fs) cboMagiLora.Items.Add(Path.GetFileName(f));
                }
                catch { }
            }
            int sel = 0;
            for (int i = 1; i < cboMagiLora.Items.Count; i++)
                if (cur.Length > 0 && cboMagiLora.Items[i].ToString() == cur) { sel = i; break; }
            if (cboMagiLora.Items.Count > 0) cboMagiLora.SelectedIndex = sel;
        }

        string SelectedMagi2ModelKey()
        {
            if (cboMagiModel == null) return "";
            Magi2ModelPick m = cboMagiModel.SelectedItem as Magi2ModelPick;
            return m == null ? "" : m.Key;
        }

        /// <summary>重扫当前模型目录下的版本；preferKey 不传=保留当前选择，传了找不到就选第一套。</summary>
        void RefreshMagi2Models(string preferKey = null)
        {
            if (cboMagiModel == null) return;
            string cur = preferKey == null ? SelectedMagi2ModelKey() : (preferKey ?? "");
            List<Magi2ModelPick> models = ListMagi2Models((txtMagiRoot.Text ?? "").Trim());
            cboMagiModel.BeginUpdate();
            try
            {
                cboMagiModel.Items.Clear();
                foreach (Magi2ModelPick m in models) cboMagiModel.Items.Add(m);
                if (models.Count == 0)
                {
                    cboMagiModel.Items.Add("（未找到 MAGI-2 主模型）");
                    cboMagiModel.SelectedIndex = 0;
                }
                else
                {
                    int sel = 0;
                    for (int i = 0; i < models.Count; i++)
                        if (string.Equals(models[i].Key, cur, StringComparison.OrdinalIgnoreCase)) { sel = i; break; }
                    cboMagiModel.SelectedIndex = sel;
                }
            }
            finally { cboMagiModel.EndUpdate(); }
        }

        string SelectedMagi2TextEncoderKey()
        {
            if (cboMagiTe == null) return "";
            Magi2EncoderPick e = cboMagiTe.SelectedItem as Magi2EncoderPick;
            return e == null ? "" : e.Key;
        }

        /// <summary>重扫 text_encoder 下的编码器；preferKey 不传=保留当前选择，传了找不到就选第一套。</summary>
        void RefreshMagi2TextEncoders(string preferKey = null)
        {
            if (cboMagiTe == null) return;
            string cur = preferKey == null ? SelectedMagi2TextEncoderKey() : (preferKey ?? "");
            List<Magi2EncoderPick> encs = ListMagi2TextEncoders((txtMagiRoot.Text ?? "").Trim());
            cboMagiTe.BeginUpdate();
            try
            {
                cboMagiTe.Items.Clear();
                foreach (Magi2EncoderPick e in encs) cboMagiTe.Items.Add(e);
                if (encs.Count == 0)
                {
                    cboMagiTe.Items.Add("（未找到文本编码器）");
                    cboMagiTe.SelectedIndex = 0;
                }
                else
                {
                    int sel = 0;
                    for (int i = 0; i < encs.Count; i++)
                        if (string.Equals(encs[i].Key, cur, StringComparison.OrdinalIgnoreCase)) { sel = i; break; }
                    cboMagiTe.SelectedIndex = sel;
                }
            }
            finally { cboMagiTe.EndUpdate(); }
        }

        void BuildMagi2Tab()
        {
            tabMagi = new SmokeTabPage("MAGI-2 生视频");
            tabMagi.BackColor = Color.White;
            tabs.TabPages.Add(tabMagi);

            Label t = new Label();
            t.Text = "MAGI-2 生视频（482B MoE，独立 tela render 命令行：文生视频 / 首帧图生视频 / 参考图生成）";
            t.SetBounds(12, 6, 960, 20);
            tabMagi.Controls.Add(t);

            Label lr = new Label(); lr.Text = "模型目录"; lr.SetBounds(12, 34, 66, 20);
            tabMagi.Controls.Add(lr);
            txtMagiRoot = new TextBox();
            txtMagiRoot.SetBounds(82, 31, 400, 24);
            txtMagiRoot.Text = FindMagi2RootDefault();
            tabMagi.Controls.Add(txtMagiRoot);
            Button br1 = new Button(); br1.Text = "选择…"; br1.SetBounds(488, 30, 64, 26);
            br1.Click += delegate
            {
                using (FolderBrowserDialog d = new FolderBrowserDialog())
                {
                    d.Description = "选择 MAGI-2 模型目录（里面能看到 diffusion_models / text_encoder / turbo_vae）";
                    if (Directory.Exists(txtMagiRoot.Text.Trim())) d.SelectedPath = txtMagiRoot.Text.Trim();
                    if (d.ShowDialog(this) == DialogResult.OK)
                    {
                        txtMagiRoot.Text = d.SelectedPath;
                        RefreshMagi2Models();
                        RefreshMagi2TextEncoders();
                        RefreshMagi2Loras();
                        Log("MAGI-2 模型目录：" + d.SelectedPath);
                    }
                }
            };
            tabMagi.Controls.Add(br1);

            // 模型版本：换 diffusion_models 下不同主模型目录/单文件时这里选，后续新版本自动进列表
            Label lmv = new Label(); lmv.Text = "模型版本"; lmv.SetBounds(562, 34, 60, 20);
            tabMagi.Controls.Add(lmv);
            cboMagiModel = new ComboBox();
            cboMagiModel.SetBounds(626, 31, 360, 24);
            cboMagiModel.DropDownStyle = ComboBoxStyle.DropDownList;
            cboMagiModel.DropDown += delegate { RefreshMagi2Models(); };
            tabMagi.Controls.Add(cboMagiModel);
            txtMagiRoot.TextChanged += delegate { RefreshMagi2Models(); RefreshMagi2TextEncoders(); };
            RefreshMagi2Models();

            Label le = new Label(); le.Text = "MAGI-2 引擎"; le.SetBounds(12, 63, 88, 20);
            tabMagi.Controls.Add(le);
            txtMagiExe = new TextBox();
            txtMagiExe.SetBounds(102, 60, 360, 24);
            txtMagiExe.Text = FindMagi2ExeDefault();
            tabMagi.Controls.Add(txtMagiExe);
            Button br2 = new Button(); br2.Text = "选择…"; br2.SetBounds(468, 59, 64, 26);
            br2.Click += delegate
            {
                using (OpenFileDialog d = new OpenFileDialog())
                {
                    d.Filter = "tela.exe|tela.exe|程序|*.exe";
                    if (d.ShowDialog(this) == DialogResult.OK) txtMagiExe.Text = d.FileName;
                }
            };
            tabMagi.Controls.Add(br2);

            // 文本编码器：text_encoder 下的分片、单 .safetensors 或 .gguf 单文件都可选
            Label lte = new Label(); lte.Text = "文本编码器"; lte.SetBounds(540, 63, 70, 20);
            tabMagi.Controls.Add(lte);
            cboMagiTe = new ComboBox();
            cboMagiTe.SetBounds(614, 60, 372, 24);
            cboMagiTe.DropDownStyle = ComboBoxStyle.DropDownList;
            cboMagiTe.DropDown += delegate { RefreshMagi2TextEncoders(); };
            tabMagi.Controls.Add(cboMagiTe);
            RefreshMagi2TextEncoders();

            // Row C: 模式 / 分辨率 / 画幅 / 时长 / 帧率 / 步数 / 种子 / LoRA
            Label lm = new Label(); lm.Text = "模式"; lm.SetBounds(12, 93, 40, 20);
            tabMagi.Controls.Add(lm);
            cboMagiMode = new ComboBox();
            cboMagiMode.SetBounds(54, 90, 130, 24);
            cboMagiMode.DropDownStyle = ComboBoxStyle.DropDownList;
            cboMagiMode.Items.AddRange(new object[] { "文生视频 T2V", "图生视频（首帧）", "参考图生成 R2V" });
            cboMagiMode.SelectedIndex = 0;
            tabMagi.Controls.Add(cboMagiMode);

            Label lres = new Label(); lres.Text = "分辨率"; lres.SetBounds(192, 93, 52, 20);
            tabMagi.Controls.Add(lres);
            cboMagiRes = new ComboBox();
            cboMagiRes.SetBounds(246, 90, 76, 24);
            cboMagiRes.DropDownStyle = ComboBoxStyle.DropDownList;
            cboMagiRes.Items.AddRange(Magi2ResNames);
            cboMagiRes.Items.Add("自定义…");
            cboMagiRes.SelectedIndex = 0;
            tabMagi.Controls.Add(cboMagiRes);

            Label lasp = new Label(); lasp.Text = "画幅"; lasp.SetBounds(332, 93, 36, 20);
            tabMagi.Controls.Add(lasp);
            cboMagiAspect = new ComboBox();
            cboMagiAspect.SetBounds(370, 90, 71, 24);
            cboMagiAspect.DropDownStyle = ComboBoxStyle.DropDownList;
            cboMagiAspect.Items.AddRange(Magi2AspectNames);
            cboMagiAspect.Items.Add("自定义…");
            cboMagiAspect.SelectedIndex = 0;
            tabMagi.Controls.Add(cboMagiAspect);

            Label lsec = new Label(); lsec.Text = "时长(秒)"; lsec.SetBounds(450, 93, 60, 20);
            tabMagi.Controls.Add(lsec);
            numMagiSec = new NumericUpDown();
            numMagiSec.SetBounds(512, 90, 54, 24);
            numMagiSec.Minimum = 1; numMagiSec.Maximum = 30; numMagiSec.Value = 5;
            tabMagi.Controls.Add(numMagiSec);

            Label lfps = new Label(); lfps.Text = "帧率"; lfps.SetBounds(574, 93, 36, 20);
            tabMagi.Controls.Add(lfps);
            cboMagiFps = new ComboBox();
            cboMagiFps.SetBounds(612, 90, 60, 24);
            cboMagiFps.DropDownStyle = ComboBoxStyle.DropDownList;
            cboMagiFps.Items.AddRange(new object[] { "12.5", "25" });
            cboMagiFps.SelectedIndex = 0;
            tabMagi.Controls.Add(cboMagiFps);

            Label lst = new Label(); lst.Text = "步数"; lst.SetBounds(680, 93, 36, 20);
            tabMagi.Controls.Add(lst);
            numMagiSteps = new NumericUpDown();
            numMagiSteps.SetBounds(718, 90, 50, 24);
            numMagiSteps.Minimum = 1; numMagiSteps.Maximum = 64; numMagiSteps.Value = 16;
            tabMagi.Controls.Add(numMagiSteps);

            Label lsd = new Label(); lsd.Text = "种子"; lsd.SetBounds(776, 93, 36, 20);
            tabMagi.Controls.Add(lsd);
            numMagiSeed = new NumericUpDown();
            numMagiSeed.SetBounds(814, 90, 78, 24);
            numMagiSeed.Minimum = -1; numMagiSeed.Maximum = 4294967295m; numMagiSeed.Value = -1;
            tabMagi.Controls.Add(numMagiSeed);

            Label llo = new Label(); llo.Text = "LoRA"; llo.SetBounds(12, 121, 54, 20);
            tabMagi.Controls.Add(llo);
            cboMagiLora = new ComboBox();
            cboMagiLora.SetBounds(68, 118, 288, 24);
            cboMagiLora.DropDownStyle = ComboBoxStyle.DropDownList;
            tabMagi.Controls.Add(cboMagiLora);
            cboMagiLora.Items.Add("（不挂 LoRA）");
            cboMagiLora.SelectedIndex = 0;
            RefreshMagi2Loras();
            Label llh = new Label(); llh.Text = "带 dmd2 加速 LoRA 时，步数建议 6";
            llh.SetBounds(362, 121, 300, 20);
            llh.ForeColor = Color.Gray;
            tabMagi.Controls.Add(llh);

            // 宽高：所有预设都回填这里；也可以直接改（tela 只认 16 的倍数、≥32）
            Label lwh = new Label(); lwh.Text = "宽"; lwh.SetBounds(666, 121, 18, 20);
            tabMagi.Controls.Add(lwh);
            numMagiW = new NumericUpDown();
            numMagiW.SetBounds(686, 118, 54, 24);
            numMagiW.Minimum = 32; numMagiW.Maximum = 4096; numMagiW.Increment = 16; numMagiW.Value = 640;
            tabMagi.Controls.Add(numMagiW);
            Label lx = new Label(); lx.Text = "×"; lx.SetBounds(742, 121, 14, 20);
            tabMagi.Controls.Add(lx);
            numMagiH = new NumericUpDown();
            numMagiH.SetBounds(758, 118, 54, 24);
            numMagiH.Minimum = 32; numMagiH.Maximum = 4096; numMagiH.Increment = 16; numMagiH.Value = 352;
            tabMagi.Controls.Add(numMagiH);
            Label lunit = new Label(); lunit.Text = "像素·16 的倍数";
            lunit.SetBounds(816, 121, 168, 20);
            lunit.ForeColor = Color.Gray;
            lunit.AutoEllipsis = true;
            tabMagi.Controls.Add(lunit);

            cboMagiRes.SelectedIndexChanged += delegate { OnMagi2ResChanged(); };
            cboMagiAspect.SelectedIndexChanged += delegate { OnMagi2AspectChanged(); };
            numMagiW.ValueChanged += delegate { OnMagi2SizeEdited(); };
            numMagiH.ValueChanged += delegate { OnMagi2SizeEdited(); };

            // Prompt
            Label lp = new Label(); lp.Text = "提示词（中文可直写）"; lp.SetBounds(12, 146, 200, 20);
            tabMagi.Controls.Add(lp);
            txtMagiPrompt = new TextBox();
            txtMagiPrompt.SetBounds(12, 166, 986, 48);
            txtMagiPrompt.Multiline = true;
            txtMagiPrompt.ScrollBars = ScrollBars.Vertical;
            txtMagiPrompt.AcceptsReturn = true;
            tabMagi.Controls.Add(txtMagiPrompt);

            // 图片：R2V 参考图 1–4 张；I2V 只用第 1 张作首帧。列表 + 计数，别再靠一条窄输入框。
            Label li = new Label(); li.Text = "首帧 / 参考图"; li.SetBounds(12, 217, 90, 20);
            tabMagi.Controls.Add(li);
            lblMagiImgCount = new Label();
            lblMagiImgCount.Text = "已选 0 张";
            lblMagiImgCount.SetBounds(104, 217, 246, 20);
            lblMagiImgCount.ForeColor = Color.FromArgb(150, 205, 120);
            tabMagi.Controls.Add(lblMagiImgCount);
            Label lih = new Label(); lih.Text = "R2V：参考图 1–4 张 + 1 视频 + 1 音频；首帧模式只用第 1 张图";
            lih.SetBounds(356, 217, 388, 20);
            lih.ForeColor = Color.Gray;
            tabMagi.Controls.Add(lih);

            btnMagiImgAdd = new Button(); btnMagiImgAdd.Text = "添加图片…";
            btnMagiImgAdd.SetBounds(752, 214, 108, 24);
            btnMagiImgAdd.Click += delegate { PickMagi2Images(); };
            tabMagi.Controls.Add(btnMagiImgAdd);
            btnMagiImgRemove = new Button(); btnMagiImgRemove.Text = "移除";
            btnMagiImgRemove.SetBounds(866, 214, 58, 24);
            btnMagiImgRemove.Click += delegate { RemoveSelectedMagi2Images(); };
            tabMagi.Controls.Add(btnMagiImgRemove);
            btnMagiImgClear = new Button(); btnMagiImgClear.Text = "清空";
            btnMagiImgClear.SetBounds(930, 214, 56, 24);
            btnMagiImgClear.Click += delegate { magi2Images.Clear(); RefreshMagi2ImageList(); };
            tabMagi.Controls.Add(btnMagiImgClear);

            lstMagiImages = new ListBox();
            lstMagiImages.SetBounds(12, 241, 974, 44);
            lstMagiImages.SelectionMode = SelectionMode.MultiExtended;
            lstMagiImages.IntegralHeight = false;
            lstMagiImages.AllowDrop = true;
            lstMagiImages.DragEnter += delegate(object s, DragEventArgs e)
            { e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; };
            lstMagiImages.DragDrop += delegate(object s, DragEventArgs e)
            {
                string[] fs = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (fs != null && fs.Length > 0) AddMagi2Images(fs, true);
            };
            tabMagi.Controls.Add(lstMagiImages);

            // 参考视频 / 参考音频：tela 多量化版只开了 --r2v-video（1 段）和 --r2v-audio（1 段）槽位。
            lblMagiVideo = new Label();
            lblMagiVideo.Text = "参考视频 0/1";
            lblMagiVideo.SetBounds(12, 292, 118, 20);
            tabMagi.Controls.Add(lblMagiVideo);
            txtMagiVideo = new TextBox();
            txtMagiVideo.SetBounds(132, 290, 688, 24);
            txtMagiVideo.AllowDrop = true;
            txtMagiVideo.TextChanged += delegate { UpdateMagi2AuxLabels(); };
            txtMagiVideo.DragEnter += delegate(object s, DragEventArgs e)
            { e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; };
            txtMagiVideo.DragDrop += delegate(object s, DragEventArgs e)
            {
                string[] fs = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (fs != null && fs.Length > 0) SetMagi2VideoPath(fs[0]);
            };
            tabMagi.Controls.Add(txtMagiVideo);
            btnMagiVideoPick = new Button(); btnMagiVideoPick.Text = "选择视频…";
            btnMagiVideoPick.SetBounds(826, 288, 96, 26);
            btnMagiVideoPick.Click += delegate { PickMagi2Video(); };
            tabMagi.Controls.Add(btnMagiVideoPick);
            btnMagiVideoClear = new Button(); btnMagiVideoClear.Text = "清除";
            btnMagiVideoClear.SetBounds(928, 288, 58, 26);
            btnMagiVideoClear.Click += delegate { txtMagiVideo.Text = ""; };
            tabMagi.Controls.Add(btnMagiVideoClear);

            lblMagiAudio = new Label();
            lblMagiAudio.Text = "参考音频 0/1";
            lblMagiAudio.SetBounds(12, 320, 118, 20);
            tabMagi.Controls.Add(lblMagiAudio);
            txtMagiAudioRef = new TextBox();
            txtMagiAudioRef.SetBounds(132, 318, 688, 24);
            txtMagiAudioRef.AllowDrop = true;
            txtMagiAudioRef.TextChanged += delegate { UpdateMagi2AuxLabels(); };
            txtMagiAudioRef.DragEnter += delegate(object s, DragEventArgs e)
            { e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; };
            txtMagiAudioRef.DragDrop += delegate(object s, DragEventArgs e)
            {
                string[] fs = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (fs != null && fs.Length > 0) SetMagi2AudioRefPath(fs[0]);
            };
            tabMagi.Controls.Add(txtMagiAudioRef);
            btnMagiAudioPick = new Button(); btnMagiAudioPick.Text = "选择音频…";
            btnMagiAudioPick.SetBounds(826, 316, 96, 26);
            btnMagiAudioPick.Click += delegate { PickMagi2AudioRef(); };
            tabMagi.Controls.Add(btnMagiAudioPick);
            btnMagiAudioClear = new Button(); btnMagiAudioClear.Text = "清除";
            btnMagiAudioClear.SetBounds(928, 316, 58, 26);
            btnMagiAudioClear.Click += delegate { txtMagiAudioRef.Text = ""; };
            tabMagi.Controls.Add(btnMagiAudioClear);

            cboMagiMode.SelectedIndexChanged += delegate { OnMagi2ModeChanged(); };

            chkMagiAudio = new CheckBox();
            chkMagiAudio.Text = "生成音频";
            chkMagiAudio.SetBounds(12, 346, 86, 24);
            chkMagiAudio.Checked = false;
            tabMagi.Controls.Add(chkMagiAudio);

            chkMagiSpark = new CheckBox();
            chkMagiSpark.Text = "Spark 加速";
            chkMagiSpark.SetBounds(104, 346, 100, 24);
            chkMagiSpark.Checked = false;
            tabMagi.Controls.Add(chkMagiSpark);

            chkMagiPreview = new CheckBox();
            chkMagiPreview.Text = "动态预览";
            chkMagiPreview.SetBounds(896, 90, 90, 24);
            chkMagiPreview.Checked = true;
            tabMagi.Controls.Add(chkMagiPreview);

            Label lv = new Label(); lv.Text = "显存预算"; lv.SetBounds(214, 349, 86, 20);
            tabMagi.Controls.Add(lv);
            numMagiVram = new NumericUpDown();
            numMagiVram.SetBounds(304, 346, 46, 24);
            numMagiVram.Minimum = 0; numMagiVram.Maximum = 96; numMagiVram.Value = 0;
            tabMagi.Controls.Add(numMagiVram);

            Label lrm = new Label(); lrm.Text = "内存预算"; lrm.SetBounds(360, 349, 86, 20);
            tabMagi.Controls.Add(lrm);
            numMagiRam = new NumericUpDown();
            numMagiRam.SetBounds(450, 346, 46, 24);
            numMagiRam.Minimum = 0; numMagiRam.Maximum = 256; numMagiRam.Value = 0;
            tabMagi.Controls.Add(numMagiRam);

            Label lbh = new Label(); lbh.Text = "预算单位 GB，0 = 自动；第一次先用 360p / 1 秒 / 12.5fps 试跑";
            lbh.SetBounds(508, 349, 480, 20);
            lbh.ForeColor = Color.Gray;
            tabMagi.Controls.Add(lbh);

            btnMagiStart = new Button();
            btnMagiStart.Text = "开始生成 MAGI-2";
            btnMagiStart.SetBounds(12, 375, 150, 30);
            btnMagiStart.BackColor = Color.FromArgb(22, 130, 110);
            btnMagiStart.ForeColor = Color.White;
            btnMagiStart.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
            btnMagiStart.Click += delegate { StartMagi2(); };
            tabMagi.Controls.Add(btnMagiStart);

            btnMagiQueue = new Button();
            btnMagiQueue.Text = "加入队列";
            btnMagiQueue.SetBounds(170, 375, 96, 30);
            btnMagiQueue.Click += delegate { EnqueueMagi2FromUi(); };
            tabMagi.Controls.Add(btnMagiQueue);

            lblMagiHint = new Label();
            lblMagiHint.Text = "MAGI-2 独立命令行；开始前停 H3 serve。成片写到 output\\magi2_日期_时间.mp4，自动进素材库和生成记录；「加入队列」按队列页的条数/种子+1。";
            // 高度给 30：布局里「设计上占两行以上」的 Label 才会启用「放不下就缩字号」，1120×720 下不会被裁掉半行
            lblMagiHint.SetBounds(274, 377, 718, 30);
            lblMagiHint.ForeColor = Color.Gray;
            tabMagi.Controls.Add(lblMagiHint);

            // ---------------- Refiner 二采（第二步精修）----------------
            // 只有勾上它，第一步才会让引擎顺带导出采样数据；不勾就是原来的纯生成流程。
            chkMagiRefiner = new CheckBox();
            chkMagiRefiner.Text = "启用 Refiner 二采";
            chkMagiRefiner.SetBounds(12, 410, 132, 24);
            chkMagiRefiner.Checked = false;
            chkMagiRefiner.CheckedChanged += delegate { OnMagi2RefinerChanged(); };
            tabMagi.Controls.Add(chkMagiRefiner);

            // 标签宽度按最小窗口（1120×720：框缩到约 0.85、字号却卡在 0.88 下限）留足，否则「倍率」只剩「倍」
            Label lrs = new Label(); lrs.Text = "倍率"; lrs.SetBounds(150, 412, 52, 20);
            tabMagi.Controls.Add(lrs);
            cboMagiRefScale = new ComboBox();
            cboMagiRefScale.SetBounds(204, 409, 104, 24);
            cboMagiRefScale.DropDownStyle = ComboBoxStyle.DropDownList;
            cboMagiRefScale.Items.AddRange(new object[] { "训练尺寸", "精确 2 倍" });
            cboMagiRefScale.SelectedIndex = 0;
            tabMagi.Controls.Add(cboMagiRefScale);

            Label lrn = new Label(); lrn.Text = "重绘强度"; lrn.SetBounds(314, 412, 72, 20);
            tabMagi.Controls.Add(lrn);
            numMagiRefNoise = new NumericUpDown();
            numMagiRefNoise.SetBounds(388, 409, 56, 24);
            numMagiRefNoise.Minimum = 1; numMagiRefNoise.Maximum = 600; numMagiRefNoise.Value = 220;
            tabMagi.Controls.Add(numMagiRefNoise);

            chkMagiRefAuto = new CheckBox();
            chkMagiRefAuto.Text = "原片出来后自动精修";
            chkMagiRefAuto.SetBounds(452, 410, 148, 24);
            chkMagiRefAuto.Checked = true;
            tabMagi.Controls.Add(chkMagiRefAuto);

            btnMagiRefineOnly = new Button();
            btnMagiRefineOnly.Text = "只精修上次原片";
            btnMagiRefineOnly.SetBounds(608, 407, 128, 26);
            btnMagiRefineOnly.Click += delegate { StartMagi2RefineOnly(); };
            tabMagi.Controls.Add(btnMagiRefineOnly);

            lblMagiRefHint = new Label();
            lblMagiRefHint.Text = "原片需 12.5 fps → 精修 25 fps";
            lblMagiRefHint.SetBounds(744, 412, 262, 20);
            lblMagiRefHint.ForeColor = Color.Gray;
            lblMagiRefHint.AutoEllipsis = true;
            tabMagi.Controls.Add(lblMagiRefHint);

            // 标签宽度按最小窗口（1120×720，框缩 0.8、字号只缩到 0.88）留足，否则「一步 LoRA」「精修 Python」会被裁成半截
            Label lrd = new Label(); lrd.Text = "精修模型"; lrd.SetBounds(12, 442, 64, 20);
            tabMagi.Controls.Add(lrd);
            txtMagiRefDir = new TextBox();
            txtMagiRefDir.SetBounds(78, 439, 290, 24);
            txtMagiRefDir.Text = FindMagi2RefinerDirDefault();
            tabMagi.Controls.Add(txtMagiRefDir);
            Button brd = new Button(); brd.Text = "选择…"; brd.SetBounds(372, 438, 58, 26);
            brd.Click += delegate
            {
                using (FolderBrowserDialog d = new FolderBrowserDialog())
                {
                    d.Description = "选择放精修模型（INT8 或 BF16）的文件夹";
                    if (Directory.Exists((txtMagiRefDir.Text ?? "").Trim())) d.SelectedPath = txtMagiRefDir.Text.Trim();
                    if (d.ShowDialog(this) == DialogResult.OK) txtMagiRefDir.Text = d.SelectedPath;
                }
            };
            tabMagi.Controls.Add(brd);

            Label lrl = new Label(); lrl.Text = "一步 LoRA"; lrl.SetBounds(438, 442, 80, 20);
            tabMagi.Controls.Add(lrl);
            txtMagiRefLoraDir = new TextBox();
            txtMagiRefLoraDir.SetBounds(520, 439, 164, 24);
            tabMagi.Controls.Add(txtMagiRefLoraDir);
            Button brl = new Button(); brl.Text = "选择…"; brl.SetBounds(688, 438, 58, 26);
            brl.Click += delegate
            {
                using (FolderBrowserDialog d = new FolderBrowserDialog())
                {
                    d.Description = "选择放 Refiner 专用一步 LoRA 的文件夹（和模型放一起就留空）";
                    if (Directory.Exists((txtMagiRefLoraDir.Text ?? "").Trim())) d.SelectedPath = txtMagiRefLoraDir.Text.Trim();
                    if (d.ShowDialog(this) == DialogResult.OK) txtMagiRefLoraDir.Text = d.SelectedPath;
                }
            };
            tabMagi.Controls.Add(brl);

            Label lrp = new Label(); lrp.Text = "精修 Python"; lrp.SetBounds(754, 442, 90, 20);
            tabMagi.Controls.Add(lrp);
            txtMagiRefPython = new TextBox();
            txtMagiRefPython.SetBounds(846, 439, 100, 24);
            tabMagi.Controls.Add(txtMagiRefPython);
            Button brp = new Button(); brp.Text = "选择…"; brp.SetBounds(950, 438, 56, 26);
            brp.Click += delegate
            {
                using (OpenFileDialog d = new OpenFileDialog())
                {
                    d.Filter = "python.exe|python.exe|程序|*.exe";
                    if (d.ShowDialog(this) == DialogResult.OK) txtMagiRefPython.Text = d.FileName;
                }
            };
            tabMagi.Controls.Add(brp);

            OnMagi2RefinerChanged();
            RefreshMagi2ImageList();
            UpdateMagi2AuxLabels();
        }

        static bool Magi2ImageExt(string path)
        {
            string e = "";
            try { e = (Path.GetExtension(path) ?? "").ToLowerInvariant(); } catch { }
            return e == ".png" || e == ".jpg" || e == ".jpeg" || e == ".webp";
        }

        static bool Magi2VideoExt(string path)
        {
            string e = "";
            try { e = (Path.GetExtension(path) ?? "").ToLowerInvariant(); } catch { }
            return e == ".mp4" || e == ".mov" || e == ".mkv" || e == ".webm" || e == ".m4v" || e == ".avi";
        }

        static string Magi2ImageName(string path)
        {
            try { return Path.GetFileName(path); } catch { return path ?? ""; }
        }

        void UpdateMagi2AuxLabels()
        {
            if (lblMagiVideo != null)
            {
                string v = txtMagiVideo == null ? "" : (txtMagiVideo.Text ?? "").Trim();
                lblMagiVideo.Text = "参考视频 " + (v.Length > 0 ? "1/1" : "0/1");
            }
            if (lblMagiAudio != null)
            {
                string a = txtMagiAudioRef == null ? "" : (txtMagiAudioRef.Text ?? "").Trim();
                lblMagiAudio.Text = "参考音频 " + (a.Length > 0 ? "1/1" : "0/1");
            }
        }

        public void SetMagi2VideoPath(string path)
        {
            string p = (path ?? "").Trim();
            if (p.Length == 0) return;
            if (cboMagiMode.SelectedIndex != 2)
            {
                cboMagiMode.SelectedIndex = 2;      // 参考视频只支持 R2V
                Log("MAGI-2 参考视频只支持「参考图生成 R2V」：已自动切到 R2V");
            }
            txtMagiVideo.Text = p;
            UpdateMagi2AuxLabels();
        }

        public void SetMagi2AudioRefPath(string path)
        {
            string p = (path ?? "").Trim();
            if (p.Length == 0) return;
            if (cboMagiMode.SelectedIndex != 2)
            {
                cboMagiMode.SelectedIndex = 2;
                Log("MAGI-2 参考音频只支持「参考图生成 R2V」：已自动切到 R2V");
            }
            if (chkMagiAudio != null && !chkMagiAudio.Checked)
            {
                chkMagiAudio.Checked = true;
                Log("使用参考音频：已自动勾选「生成音频」");
            }
            txtMagiAudioRef.Text = p;
            UpdateMagi2AuxLabels();
        }

        void PickMagi2Video()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Filter = "视频|*.mp4;*.mov;*.mkv;*.webm;*.m4v;*.avi|所有文件|*.*";
                if (d.ShowDialog(this) == DialogResult.OK) SetMagi2VideoPath(d.FileName);
            }
        }

        void PickMagi2AudioRef()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Filter = "音频|*.wav;*.mp3;*.flac;*.ogg;*.m4a;*.aac;*.opus;*.wma|所有文件|*.*";
                if (d.ShowDialog(this) == DialogResult.OK) SetMagi2AudioRefPath(d.FileName);
            }
        }

        static string FindMagi2AudioPython()
        {
            try
            {
                string env = Environment.GetEnvironmentVariable("TELA_STUDIO_PYTHON");
                if (!string.IsNullOrEmpty(env) && File.Exists(env.Trim().Trim('"'))) return env.Trim().Trim('"');
                string path = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (string d0 in path.Split(';'))
                {
                    string d = d0.Trim().Trim('"');
                    if (d.Length == 0) continue;
                    string c = Path.Combine(d, "python.exe");
                    if (File.Exists(c)) return c;
                }
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string pd = Path.Combine(local, "Programs", "Python");
                if (Directory.Exists(pd))
                {
                    string[] dirs = Directory.GetDirectories(pd, "Python3*");
                    Array.Sort(dirs);
                    for (int i = dirs.Length - 1; i >= 0; i--)
                    {
                        string c = Path.Combine(dirs[i], "python.exe");
                        if (File.Exists(c)) return c;
                    }
                }
            }
            catch { }
            return "";
        }

        /// <summary>用多量化版自带的 tools/audio_ref.py 把参考音频编码成 --r2v-audio 要的 .safetensors。</summary>
        string EncodeMagi2AudioRef(string input, string output, Magi2Paths p, string exe)
        {
            try
            {
                if (!File.Exists(input)) return "输入文件不存在：" + input;
                string ff = EnvFixer.FindFfmpeg();
                if (string.IsNullOrEmpty(ff)) return "找不到 ffmpeg";
                if (string.IsNullOrEmpty(p.EarVae) || string.IsNullOrEmpty(p.AudioStats))
                    return "缺 ear_vae.pyt 或 audio_latent_stats.safetensors";
                string root2 = Path.GetDirectoryName(Path.GetDirectoryName(exe));
                string script = Path.Combine(root2 ?? "", "tools", "audio_ref.py");
                if (!File.Exists(script)) return "找不到参考音频编码脚本：" + script;
                string py = FindMagi2AudioPython();
                if (py.Length == 0) return "找不到 Python 3（需要 torch、numpy、safetensors；可设环境变量 TELA_STUDIO_PYTHON）";

                string args = "-I -B " + Magi2Q(script)
                    + " --input " + Magi2Q(input)
                    + " --ear " + Magi2Q(p.EarVae)
                    + " --stats " + Magi2Q(p.AudioStats)
                    + " --ffmpeg " + Magi2Q(ff)
                    + " --output " + Magi2Q(output);
                ProcessStartInfo si = new ProcessStartInfo(py, args);
                si.UseShellExecute = false;
                si.CreateNoWindow = true;
                si.RedirectStandardOutput = true;
                si.RedirectStandardError = true;
                si.StandardOutputEncoding = Encoding.UTF8;
                si.StandardErrorEncoding = Encoding.UTF8;
                si.WorkingDirectory = Path.GetDirectoryName(py);
                List<string> log = new List<string>();
                using (Process p2 = new Process())
                {
                    p2.StartInfo = si;
                    DataReceivedEventHandler onLine = delegate(object s, DataReceivedEventArgs e)
                    {
                        if (e.Data != null && e.Data.Trim().Length > 0)
                        {
                            lock (log) { if (log.Count < 8) log.Add(e.Data.Trim()); }
                        }
                    };
                    p2.OutputDataReceived += onLine;
                    p2.ErrorDataReceived += onLine;
                    magiProc = p2;
                    p2.Start();
                    p2.BeginOutputReadLine();
                    p2.BeginErrorReadLine();
                    while (!p2.HasExited)
                    {
                        if (cancelRequested) { try { p2.Kill(); } catch { } break; }
                        Thread.Sleep(200);
                    }
                    try { p2.WaitForExit(3000); } catch { }
                    magiProc = null;
                    int code = 0;
                    try { code = p2.ExitCode; } catch { }
                    if (cancelRequested) return "";
                    if (code != 0 || !File.Exists(output))
                    {
                        string why = "";
                        lock (log) if (log.Count > 0) why = "：" + string.Join(" | ", log.ToArray());
                        return code != 0 ? ("audio_ref.py 退出码 " + code + why) : "没有生成参考音频文件" + why;
                    }
                }
                return "";
            }
            catch (Exception ex) { return ex.Message; }
        }

        /// <summary>tela.exe 所在目录的上一级（TELA-MAGI2-Refiner）下 cache\wan.tmap 的绝对路径。</summary>
        internal static string Magi2WanTmapPath(string exe)
        {
            try
            {
                if (string.IsNullOrEmpty(exe)) return "";
                string dir = Path.GetDirectoryName(exe);
                if (string.IsNullOrEmpty(dir)) return "";
                return Path.GetFullPath(Path.Combine(dir, "..", "cache", "wan.tmap"));
            }
            catch { return ""; }
        }

        /// <summary>tela.exe 所在目录的上一级（TELA-MAGI2-Refiner）下 cache\ear.tmap 的绝对路径。</summary>
        internal static string Magi2EarTmapPath(string exe)
        {
            try
            {
                if (string.IsNullOrEmpty(exe)) return "";
                string dir = Path.GetDirectoryName(exe);
                if (string.IsNullOrEmpty(dir)) return "";
                return Path.GetFullPath(Path.Combine(dir, "..", "cache", "ear.tmap"));
            }
            catch { return ""; }
        }

        /// <summary>跑工作台的 tools/map_vae.py（只用标准库）生成 {kind}.tmap 位置表。
        /// 多量化版 tela 的 --video-vae / --audio-vae 要传这张表，原 .pth/.pyt 走 TELA_STUDIO_WAN / TELA_STUDIO_EAR。</summary>
        string RunMagi2MapVae(string exe, string kind, string source, out string tmap)
        {
            tmap = "";
            try
            {
                if (source.Length == 0) return "缺 " + (kind == "ear" ? "ear_vae.pyt" : "Wan2.2_VAE.pth");
                string root2 = Path.GetDirectoryName(Path.GetDirectoryName(exe));
                string script = Path.Combine(root2 ?? "", "tools", "map_vae.py");
                if (!File.Exists(script)) return "找不到脚本：" + script;
                string py = FindMagi2AudioPython();
                if (py.Length == 0) return "找不到 Python 3（运行 tools\\map_vae.py 只用标准库；可设 TELA_STUDIO_PYTHON）";
                string args = "-I -B " + Magi2Q(script) + " " + kind + " --" + kind + "-file " + Magi2Q(source);
                ProcessStartInfo si = new ProcessStartInfo(py, args);
                si.UseShellExecute = false;
                si.CreateNoWindow = true;
                si.RedirectStandardOutput = true;
                si.RedirectStandardError = true;
                si.StandardOutputEncoding = Encoding.UTF8;
                si.StandardErrorEncoding = Encoding.UTF8;
                si.WorkingDirectory = root2 ?? Path.GetDirectoryName(py);
                string so = "", se = "";
                using (Process p2 = Process.Start(si))
                {
                    so = p2.StandardOutput.ReadToEnd();
                    se = p2.StandardError.ReadToEnd();
                    p2.WaitForExit();
                    if (p2.ExitCode != 0) return "map_vae.py 退出码 " + p2.ExitCode + "：" + (se + " " + so).Trim();
                }
                string got = kind == "ear" ? Magi2EarTmapPath(exe) : Magi2WanTmapPath(exe);
                if (got.Length == 0 || !File.Exists(got)) return "没生成 " + kind + ".tmap：" + got;
                tmap = got;
                return "";
            }
            catch (Exception ex) { return ex.Message; }
        }

        /// <summary>Wan 的 .pth 要先变成 wan.tmap；--video-vae 传 tmap。</summary>
        string EnsureMagi2WanTmap(Magi2Paths p, string exe)
        {
            string tmap;
            string err = RunMagi2MapVae(exe, "wan", p.WanVae ?? "", out tmap);
            if (err.Length == 0) p.WanTmap = tmap;
            return err;
        }

        /// <summary>EAR 的 .pyt 也要先变成 ear.tmap；--audio-vae 传 tmap，原 .pyt 走 TELA_STUDIO_EAR。</summary>
        string EnsureMagi2EarTmap(Magi2Paths p, string exe)
        {
            string tmap;
            string err = RunMagi2MapVae(exe, "ear", p.EarVae ?? "", out tmap);
            if (err.Length == 0) p.EarTmap = tmap;
            return err;
        }

        void OnMagi2ModeChanged()
        {
            if (cboMagiMode == null) return;
            // 图生视频（首帧）只接受 1 张；从 R2V 多图切过来时只保留第一张
            if (cboMagiMode.SelectedIndex == 1 && magi2Images.Count > 1)
            {
                int drop = magi2Images.Count - 1;
                magi2Images.RemoveRange(1, drop);
                Log("MAGI-2 图生视频（首帧）只接受 1 张：已移除后面的 " + drop + " 张参考图（要参考多张请用 R2V）");
            }
            if (cboMagiMode.SelectedIndex == 1)
            {
                bool cleared = false;
                if (txtMagiVideo != null && !string.IsNullOrEmpty(txtMagiVideo.Text)) { txtMagiVideo.Text = ""; cleared = true; }
                if (txtMagiAudioRef != null && !string.IsNullOrEmpty(txtMagiAudioRef.Text)) { txtMagiAudioRef.Text = ""; cleared = true; }
                if (cleared) Log("MAGI-2 图生视频（首帧）不用参考视频/音频：已清除");
            }
            RefreshMagi2ImageList();
            UpdateMagi2AuxLabels();
        }

        void RefreshMagi2ImageList()
        {
            if (lstMagiImages == null) return;
            lstMagiImages.BeginUpdate();
            try
            {
                lstMagiImages.Items.Clear();
                for (int i = 0; i < magi2Images.Count; i++)
                    lstMagiImages.Items.Add((i + 1) + ". " + Magi2ImageName(magi2Images[i]));
            }
            finally { lstMagiImages.EndUpdate(); }
            int mode = cboMagiMode == null ? 0 : cboMagiMode.SelectedIndex;
            if (lblMagiImgCount != null)
            {
                if (magi2Images.Count == 0) lblMagiImgCount.Text = "已选 0 张";
                else if (mode == 0) lblMagiImgCount.Text = "已选 " + magi2Images.Count + " 张（文生视频不用）";
                else if (mode == 1) lblMagiImgCount.Text = "已选 1 / 1 张（首帧）";
                else lblMagiImgCount.Text = "已选 " + magi2Images.Count + " / 4 张";
            }
            if (btnMagiImgAdd != null) btnMagiImgAdd.Text = mode == 1 ? "选择首帧…" : "添加图片…";
            if (btnMagiImgRemove != null) btnMagiImgRemove.Enabled = magi2Images.Count > 0;
            if (btnMagiImgClear != null) btnMagiImgClear.Enabled = magi2Images.Count > 0;
        }

        void PickMagi2Images()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Filter = "图片|*.png;*.jpg;*.jpeg;*.webp|所有文件|*.*";
                d.Multiselect = cboMagiMode.SelectedIndex != 1;
                if (d.ShowDialog(this) != DialogResult.OK) return;
                AddMagi2Images(d.FileNames, false);
            }
        }

        void RemoveSelectedMagi2Images()
        {
            if (lstMagiImages.SelectedIndices.Count == 0) { Log("MAGI-2：先在列表里选要移除的图片"); return; }
            List<int> idx = new List<int>();
            foreach (int i in lstMagiImages.SelectedIndices) idx.Add(i);
            idx.Sort();
            for (int i = idx.Count - 1; i >= 0; i--)
                if (idx[i] >= 0 && idx[i] < magi2Images.Count) magi2Images.RemoveAt(idx[i]);
            RefreshMagi2ImageList();
        }

        void AddMagi2Images(string[] files, bool fromDrop)
        {
            if (files == null || files.Length == 0) return;
            List<string> ok = new List<string>();
            int skipped = 0;
            foreach (string f0 in files)
            {
                string f = (f0 ?? "").Trim();
                if (f.Length == 0) continue;
                try { f = Path.GetFullPath(f); } catch { }
                if (!File.Exists(f) || !Magi2ImageExt(f)) { skipped++; continue; }
                if (!ok.Contains(f)) ok.Add(f);
            }
            if (ok.Count == 0)
            {
                if (skipped > 0) MessageBox.Show(this, "只收 PNG / JPG / JPEG / WEBP 图片。", "没有可加的图片");
                return;
            }
            int mode = cboMagiMode.SelectedIndex;
            if (mode == 0)            // 文生视频里加图 → 自动切 R2V（和分享版工作台一样）
            {
                cboMagiMode.SelectedIndex = 2;
                mode = 2;
                Log("文生视频添加了参考图：已自动切到「参考图生成 R2V」");
            }
            if (mode == 1)
            {
                magi2Images.Clear();
                magi2Images.Add(ok[0]);
                if (ok.Count > 1)
                    Log("MAGI-2 图生视频（首帧）只取第 1 张；其余 " + (ok.Count - 1) + " 张没加（要参考多张请切「参考图生成 R2V」）");
            }
            else
            {
                int dup = 0, over = 0;
                for (int i = 0; i < ok.Count; i++)
                {
                    if (magi2Images.Contains(ok[i])) { dup++; continue; }
                    if (magi2Images.Count >= 4) { over++; continue; }
                    magi2Images.Add(ok[i]);
                }
                if (over > 0)
                    MessageBox.Show(this, "参考生成 R2V 最多 4 张参考图，多出来的 " + over + " 张没有加入。", "最多 4 张");
            }
            if (skipped > 0) Log("MAGI-2 图片：" + skipped + " 个不是 PNG/JPG/JPEG/WEBP，已忽略");
            RefreshMagi2ImageList();
        }

        // ---------------- 分辨率 / 画幅 预设的联动 ----------------

        void SetMagi2SizeFields(int w, int h)
        {
            magiSizeSync = true;
            try
            {
                int minW = (int)numMagiW.Minimum, maxW = (int)numMagiW.Maximum;
                int minH = (int)numMagiH.Minimum, maxH = (int)numMagiH.Maximum;
                if (w < minW) w = minW; if (w > maxW) w = maxW;
                if (h < minH) h = minH; if (h > maxH) h = maxH;
                numMagiW.Value = w;
                numMagiH.Value = h;
            }
            finally { magiSizeSync = false; }
        }

        void OnMagi2ResChanged()
        {
            if (magiSizeSync || cboMagiRes == null || cboMagiAspect == null) return;
            int ti = cboMagiRes.SelectedIndex;
            if (ti < 0) return;
            if (ti >= Magi2ResNames.Length)              // 选了「自定义…」→ 弹宽高输入
            {
                int ow = (int)numMagiW.Value, oh = (int)numMagiH.Value;
                using (Magi2SizeDialog d = new Magi2SizeDialog(ow, oh, false))
                {
                    if (d.ShowDialog(this) != DialogResult.OK)
                    {
                        magiSizeSync = true;
                        try { cboMagiRes.SelectedIndex = magi2LastResIndex; } finally { magiSizeSync = false; }
                        return;
                    }
                    int aw = Magi2MatchAspectIndex(d.ResultW, d.ResultH);
                    magiSizeSync = true;
                    try
                    {
                        cboMagiRes.SelectedIndex = Magi2ResNames.Length;
                        cboMagiAspect.SelectedIndex = aw >= 0 ? aw : Magi2AspectVals.Length;
                    }
                    finally { magiSizeSync = false; }
                    SetMagi2SizeFields(d.ResultW, d.ResultH);
                    if (aw >= 0) magi2LastAspectIndex = aw;
                    Log("MAGI-2 自定义分辨率：" + d.ResultW + "×" + d.ResultH
                        + (aw >= 0 ? "（画幅 " + Magi2AspectNames[aw] + "）" : ""));
                }
                return;
            }
            int ai = cboMagiAspect.SelectedIndex;
            int w, h;
            if (ai >= 0 && ai < Magi2AspectVals.Length)
            {
                // 走官方表：360p/480p/540p/720p 的 16:9、9:16、1:1 必须还是原值（640×352 等）
                Magi2SizeFor(ti, ai, out w, out h);
            }
            else
            {
                double ratio = numMagiH.Value > 0 ? (double)numMagiW.Value / (double)numMagiH.Value : 16.0 / 9.0;
                Magi2AutoSize(Magi2AreaForTier(ti), ratio, out w, out h);
            }
            magi2LastResIndex = ti;
            SetMagi2SizeFields(w, h);
        }

        void OnMagi2AspectChanged()
        {
            if (magiSizeSync || cboMagiRes == null || cboMagiAspect == null) return;
            int ai = cboMagiAspect.SelectedIndex;
            if (ai < 0) return;
            if (ai >= Magi2AspectVals.Length)            // 选了「自定义…」→ 弹比例输入
            {
                int cti = cboMagiRes.SelectedIndex;
                int carea = (cti >= 0 && cti < Magi2ResNames.Length)
                    ? Magi2AreaForTier(cti)
                    : Math.Max(32 * 32, (int)numMagiW.Value * (int)numMagiH.Value);
                using (Magi2SizeDialog d = new Magi2SizeDialog((int)numMagiW.Value, (int)numMagiH.Value, true))
                {
                    if (d.ShowDialog(this) != DialogResult.OK)
                    {
                        magiSizeSync = true;
                        try { cboMagiAspect.SelectedIndex = magi2LastAspectIndex; } finally { magiSizeSync = false; }
                        return;
                    }
                    double arw = d.AspectW, arh = d.AspectH;
                    int cw, ch;
                    Magi2AutoSize(carea, arw / arh, out cw, out ch);
                    magiSizeSync = true;
                    try { cboMagiAspect.SelectedIndex = Magi2AspectVals.Length; } finally { magiSizeSync = false; }
                    SetMagi2SizeFields(cw, ch);
                    Log("MAGI-2 自定义画幅 " + arw.ToString("0.##") + ":" + arh.ToString("0.##")
                        + " → " + cw + "×" + ch);
                }
                return;
            }
            int ti = cboMagiRes.SelectedIndex;
            int w, h;
            if (ti >= 0 && ti < Magi2ResNames.Length)
            {
                Magi2SizeFor(ti, ai, out w, out h);
            }
            else
            {
                int area = Math.Max(32 * 32, (int)numMagiW.Value * (int)numMagiH.Value);
                Magi2AutoSize(area, Magi2AspectVals[ai], out w, out h);
            }
            magi2LastAspectIndex = ai;
            SetMagi2SizeFields(w, h);
        }

        void OnMagi2SizeEdited()
        {
            if (magiSizeSync) return;
            magiSizeSync = true;
            try
            {
                if (cboMagiRes != null && cboMagiRes.SelectedIndex != Magi2ResNames.Length)
                    cboMagiRes.SelectedIndex = Magi2ResNames.Length;
                if (cboMagiAspect != null && cboMagiAspect.SelectedIndex != Magi2AspectVals.Length)
                    cboMagiAspect.SelectedIndex = Magi2AspectVals.Length;
            }
            finally { magiSizeSync = false; }
        }

        public void SetMagi2PresetForTest(int tier, int aspect)
        {
            tier = Math.Max(0, Math.Min(Magi2ResNames.Length - 1, tier));
            aspect = Math.Max(0, Math.Min(Magi2AspectVals.Length - 1, aspect));
            magi2LastResIndex = tier;
            magi2LastAspectIndex = aspect;
            magiSizeSync = true;
            try { cboMagiRes.SelectedIndex = tier; cboMagiAspect.SelectedIndex = aspect; }
            finally { magiSizeSync = false; }
            int w, h;
            Magi2SizeFor(tier, aspect, out w, out h);
            SetMagi2SizeFields(w, h);
        }

        public void SetMagi2CustomSizeForTest(int w, int h)
        {
            magiSizeSync = true;
            try
            {
                cboMagiRes.SelectedIndex = Magi2ResNames.Length;
                cboMagiAspect.SelectedIndex = Magi2AspectVals.Length;
            }
            finally { magiSizeSync = false; }
            SetMagi2SizeFields(w, h);
        }

        public int GetMagi2WForTest() { return (int)numMagiW.Value; }
        public int GetMagi2HForTest() { return (int)numMagiH.Value; }

        public void SetMagi2ImagesForTest(string[] files)
        {
            magi2Images.Clear();
            if (files != null)
                foreach (string f in files)
                    if (!string.IsNullOrEmpty(f) && File.Exists(f) && Magi2ImageExt(f)) magi2Images.Add(f);
            if (magi2Images.Count > 0 && cboMagiMode.SelectedIndex == 0) cboMagiMode.SelectedIndex = 2;
            RefreshMagi2ImageList();
        }

        /// <summary>开发自检：用真实的 SelectedIndex / Value 改动走一遍画幅联动，返回每一步的宽高。</summary>
        public string DiagMagi2UiSizes()
        {
            ShowTab("magi2");
            cboMagiRes.SelectedIndex = 0; cboMagiAspect.SelectedIndex = 0;
            string a = numMagiW.Value + "x" + numMagiH.Value;
            cboMagiAspect.SelectedIndex = 3;                 // 360p 4:3
            string b = numMagiW.Value + "x" + numMagiH.Value;
            cboMagiRes.SelectedIndex = 3;                    // 720p 4:3
            string c = numMagiW.Value + "x" + numMagiH.Value;
            cboMagiRes.SelectedIndex = 4; cboMagiAspect.SelectedIndex = 0;  // 1080p 16:9
            string d = numMagiW.Value + "x" + numMagiH.Value;
            cboMagiAspect.SelectedIndex = 9;                 // 1080p 21:9
            string e = numMagiW.Value + "x" + numMagiH.Value;
            numMagiW.Value = 704; numMagiH.Value = 400;      // 手改宽高 → 两个下拉都应变"自定义"
            string f = numMagiW.Value + "x" + numMagiH.Value + "|res=" + cboMagiRes.SelectedIndex + "|asp=" + cboMagiAspect.SelectedIndex;
            cboMagiAspect.SelectedIndex = 2;                 // 自定义宽高 + 1:1
            string g = numMagiW.Value + "x" + numMagiH.Value;
            return "360@16:9=" + a + "|360@4:3=" + b + "|720@4:3=" + c + "|1080@16:9=" + d
                + "|1080@21:9=" + e + "|edited=" + f + "|edited@1:1=" + g;
        }

        /// <summary>把界面上的 MAGI-2 参数拍成一份快照（直接开跑、加入队列、写生成记录共用）。</summary>
        RenderJob BuildMagi2JobFromUi()
        {
            string exe = (txtMagiExe.Text ?? "").Trim();
            if (exe.Length == 0 || !File.Exists(exe)) { MessageBox.Show(this, "先选择 MAGI-2 引擎 tela.exe（分享版 bin\\tela.exe）", "提示"); return null; }
            string root = (txtMagiRoot.Text ?? "").Trim();
            Magi2Paths p = ResolveMagi2Paths(root, SelectedMagi2ModelKey(), SelectedMagi2TextEncoderKey());
            if (p.Error.Length > 0) { Log("MAGI-2：" + p.Error); MessageBox.Show(this, p.Error, "MAGI-2 模型不完整"); return null; }

            string prompt = (txtMagiPrompt.Text ?? "").Trim();
            if (prompt.Length == 0) { MessageBox.Show(this, "先写 MAGI-2 的提示词", "提示"); return null; }
            string mode = cboMagiMode.SelectedIndex == 1 ? "i2v" : (cboMagiMode.SelectedIndex == 2 ? "r2v" : "t2v");
            List<string> imgs = new List<string>();
            for (int i = 0; i < magi2Images.Count; i++)
                if (!string.IsNullOrEmpty(magi2Images[i])) imgs.Add(magi2Images[i]);
            string video = (txtMagiVideo.Text ?? "").Trim();
            string audioRef = (txtMagiAudioRef.Text ?? "").Trim();
            if (mode == "i2v" && imgs.Count > 1) imgs.RemoveRange(1, imgs.Count - 1);
            if (mode == "i2v") { video = ""; audioRef = ""; }   // 首帧模式只接受 1 张首帧
            if (mode != "t2v")
            {
                if (mode == "i2v" && imgs.Count == 0)
                {
                    MessageBox.Show(this, "图生视频要先选一张首帧图", "提示");
                    return null;
                }
                if (mode == "r2v" && imgs.Count == 0 && video.Length == 0)
                {
                    MessageBox.Show(this, "参考图生成 R2V 至少要有 1 张参考图或 1 段参考视频。", "提示");
                    return null;
                }
                if (mode == "r2v" && imgs.Count > 4)
                {
                    MessageBox.Show(this, "参考图生成 R2V 最多 4 张参考图（现在 " + imgs.Count + " 张）。", "参考图太多");
                    return null;
                }
                for (int i = 0; i < imgs.Count; i++)
                    if (!File.Exists(imgs[i]))
                    {
                        MessageBox.Show(this, "这张图片找不到了：" + imgs[i] + "\r\n\r\n在列表里移除它，或重新添加。", "图片不存在");
                        return null;
                    }
                if (mode == "r2v" && video.Length > 0)
                {
                    if (!File.Exists(video))
                    { MessageBox.Show(this, "参考视频找不到了：" + video, "视频不存在"); return null; }
                    if (!Magi2VideoExt(video))
                    { MessageBox.Show(this, "参考视频只收 MP4 / MOV / MKV / WebM / M4V / AVI。", "视频格式"); return null; }
                }
                if (mode == "r2v" && audioRef.Length > 0)
                {
                    if (!chkMagiAudio.Checked)
                    {
                        MessageBox.Show(this, "使用参考音频要先生成音频：请勾选「生成音频」（选音频时会自动帮你勾）。", "提示");
                        return null;
                    }
                    if (!File.Exists(audioRef))
                    { MessageBox.Show(this, "参考音频找不到了：" + audioRef, "音频不存在"); return null; }
                }
                if (p.WanVae.Length == 0)
                {
                    MessageBox.Show(this, "图生视频 / 参考图生成需要 Wan2.2_VAE.pth（在 MAGI-2 模型目录根下）", "缺文件");
                    return null;
                }
            }
            else { imgs.Clear(); video = ""; audioRef = ""; }   // 文生视频不用参考素材
            if (chkMagiAudio.Checked && (p.EarVae.Length == 0 || p.AudioStats.Length == 0))
            {
                MessageBox.Show(this, "生成音频需要 ear_vae.pyt 和 audio_latent_stats.safetensors；缺就直接取消勾选", "缺音频组件");
                return null;
            }

            int w0 = (int)numMagiW.Value, h0 = (int)numMagiH.Value;
            int w = Magi2Snap16(w0), h = Magi2Snap16(h0);
            if (w != w0 || h != h0)
            {
                // 用户直接改主界面的宽高时也不用自己算 16 的倍数：开跑前自动对齐
                SetMagi2SizeFields(w, h);
                Log("MAGI-2 宽高自动对齐 16 的倍数：" + w0 + "×" + h0 + " → " + w + "×" + h);
            }
            double fps = cboMagiFps.SelectedIndex == 1 ? 25.0 : 12.5;
            int sec = (int)numMagiSec.Value;
            int frames = (int)Math.Round(fps * sec, MidpointRounding.AwayFromZero);
            if (frames < 1) frames = 1;

            RenderJob j = new RenderJob();
            j.Mode = "magi2";
            j.Prompt = prompt;
            j.Width = w; j.Height = h; j.Frames = frames;
            j.Steps = (int)numMagiSteps.Value; j.Seed = (int)numMagiSeed.Value;
            j.SecondsChosen = sec;
            j.Magi2Root = root; j.Magi2Exe = exe; j.Magi2Mode = mode;
            j.Magi2Model = p.ModelKey;
            j.Magi2TextEncoder = p.TextEncoderKey;
            j.Magi2Image = imgs.Count > 0 ? imgs[0] : "";
            j.Magi2Images = new List<string>(imgs);
            j.Magi2Video = video; j.Magi2AudioRef = audioRef;
            j.Magi2Fps = fps; j.Magi2Audio = chkMagiAudio.Checked; j.Magi2Spark = chkMagiSpark.Checked;
            j.Magi2Preview = chkMagiPreview.Checked;
            j.Magi2Refiner = chkMagiRefiner != null && chkMagiRefiner.Checked;
            j.Magi2RefinerScale = (cboMagiRefScale != null && cboMagiRefScale.SelectedIndex == 1) ? "2x" : "trained";
            j.Magi2RefinerNoise = numMagiRefNoise != null ? (int)numMagiRefNoise.Value : 220;
            j.Magi2RefinerDir = txtMagiRefDir == null ? "" : (txtMagiRefDir.Text ?? "").Trim();
            j.Magi2RefinerLoraDir = txtMagiRefLoraDir == null ? "" : (txtMagiRefLoraDir.Text ?? "").Trim();
            j.Magi2RefinerPython = txtMagiRefPython == null ? "" : (txtMagiRefPython.Text ?? "").Trim();
            j.Magi2RefinerAuto = chkMagiRefAuto == null || chkMagiRefAuto.Checked;
            if (j.Magi2Refiner && Math.Abs(fps - 12.5) > 0.001)
            {
                MessageBox.Show(this, "精修需要 12.5 fps 的原片（精修输出固定 25 fps）。\r\n\r\n把帧率改成 12.5 再生成。", "帧率不对");
                return null;
            }
            if (j.Magi2Refiner && j.Magi2RefinerAuto)
            {
                // 精修权重在开跑前就核对：缺文件/大小不对现在就说，别等原片跑了二十多分钟到第二步才报
                string rfModel, rfLora, rfPrec;
                string rfIssue = Magi2ResolveRefinerFiles(j.Magi2RefinerDir, j.Magi2RefinerLoraDir,
                    out rfModel, out rfLora, out rfPrec);
                if (rfIssue.Length > 0)
                {
                    MessageBox.Show(this, "精修模型不完整：" + rfIssue
                        + "\r\n\r\n改好路径再生成，或取消「原片出来后自动精修」先只出原片。", "Refiner 权重不完整");
                    return null;
                }
                if (j.Magi2RefinerPython.Length > 0 && !File.Exists(j.Magi2RefinerPython))
                {
                    MessageBox.Show(this, "「精修 Python」填的文件不存在：" + j.Magi2RefinerPython
                        + "\r\n\r\n改好路径或留空让它自动找。", "精修 Python 不存在");
                    return null;
                }
            }
            j.Magi2VramGb = (double)numMagiVram.Value; j.Magi2RamGb = (double)numMagiRam.Value;
            if (cboMagiLora.SelectedIndex > 0 && cboMagiLora.SelectedItem != null && p.LorasDir.Length > 0)
                j.Magi2Lora = Path.Combine(p.LorasDir, cboMagiLora.SelectedItem.ToString());
            j.Magi2LoraStrength = 1.0;
            j.OutputPath = Core.UniquePath(Path.Combine(AppInfo.AppDir, "output",
                "magi2_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".mp4"));
            j.RunId = Guid.NewGuid().ToString("N");
            return j;
        }

        void EnqueueMagi2FromUi()
        {
            if (worker != null && worker.IsAlive) { Log("已有任务在跑，等它跑完再排队列"); return; }
            RenderJob baseJob = BuildMagi2JobFromUi();
            if (baseJob == null) return;
            EnqueueJobCopies(baseJob);
        }

        /// <summary>RenderJob 快照 → tela render 请求（队列、记录重跑都走这里）。</summary>
        internal static Magi2Req Magi2ReqFromJob(RenderJob job, string promptFile)
        {
            Magi2Req r = new Magi2Req();
            if (job == null) return r;
            r.Mode = string.IsNullOrEmpty(job.Magi2Mode) ? "t2v" : job.Magi2Mode;
            r.Prompt = job.Prompt ?? "";
            r.PromptFile = promptFile ?? "";
            r.Image = job.Magi2Image ?? "";
            r.Images = new List<string>();
            if (job.Magi2Images != null)
                foreach (string s in job.Magi2Images) if (!string.IsNullOrEmpty(s)) r.Images.Add(s);
            if (r.Images.Count == 0 && !string.IsNullOrEmpty(r.Image)) r.Images.Add(r.Image);
            r.Video = job.Magi2Video ?? "";
            r.AudioRef = "";      // 原音频要先由 RunMagi2Job 用 audio_ref.py 编码成 .safetensors 再填
            r.Output = job.OutputPath ?? "";
            r.Width = job.Width; r.Height = job.Height; r.Frames = job.Frames;
            r.Steps = job.Steps; r.Seed = job.Seed;
            r.Fps = job.Magi2Fps > 0 ? job.Magi2Fps : 12.5;
            r.Audio = job.Magi2Audio; r.Spark = job.Magi2Spark;
            r.Lora = job.Magi2Lora ?? "";
            r.LoraStrength = job.Magi2LoraStrength > 0 ? job.Magi2LoraStrength : 1.0;
            r.VramGb = job.Magi2VramGb; r.RamGb = job.Magi2RamGb;
            return r;
        }

        void StartMagi2()
        {
            if (worker != null && worker.IsAlive) { Log("已有任务在跑"); return; }
            RenderJob job = BuildMagi2JobFromUi();
            if (job == null) return;
            StartMagi2Job(job);
        }

        /// <summary>直接跑一条已拍好的 MAGI-2 快照（界面开始 / 历史重跑用；队列在 RunQueue 里直接调 RunMagi2Job）。</summary>
        void StartMagi2Job(RenderJob job)
        {
            if (job == null) return;
            if (worker != null && worker.IsAlive) { Log("已有任务在跑"); return; }
            if (serve != null && serve.IsRunning)
            {
                Log("MAGI-2 是独立命令行，先停掉常驻 tela serve（它占着显存）；下次 H3 出片会自动重启。");
                try { serve.Stop(); } catch { }
                Thread.Sleep(400);
            }
            cancelRequested = false;
            runStart = DateTime.Now;
            warnedLowMem = false;
            lastJobOk = false;
            suppressFinish = false;
            BeginRunLog();
            btnStart.Enabled = false;
            btnMagiStart.Enabled = false;
            btnCancel.Enabled = true;
            bar.Style = ProgressBarStyle.Marquee;
            bar.Value = 0;
            bar.MarqueeAnimationSpeed = 30;
            lblStatus.Text = "MAGI-2 生成中…";
            worker = new Thread(delegate () { RunMagi2Job(job); });
            worker.IsBackground = true;
            worker.Start();
        }

        /// <summary>同步执行一条 MAGI-2（在已开好的 worker 线程里跑）：队列和直接开跑共用。</summary>
        void RunMagi2Job(RenderJob job)
        {
            if (job == null) return;
            // 「只精修上次原片」的记录被重跑（历史「再来一次」/队列）时要回到第二步，
            // 不能当普通生成按快照里的尺寸再跑一遍整段生成
            if (job.Magi2RefineOnly) { RunMagi2RefineOnlyFromJob(job); return; }
            activeJob = job;
            activeJobStart = DateTime.Now;
            if (string.IsNullOrEmpty(job.RunId)) job.RunId = Guid.NewGuid().ToString("N");
            string promptFile = Path.Combine(Path.GetTempPath(), "tela-studio-magi2-" + Guid.NewGuid().ToString("N") + ".txt");
            string audioRefEncoded = "";
            string refineId = "", refineDir = "";      // 精修：本次导出的采样数据编号/目录
            List<string> tail = new List<string>();
            bool previewOn = job.Magi2Preview;
            int previewStart = previewOn ? Magi2PreviewStartStep(job.Steps) : 0;
            try
            {
                ResetPreview(previewStart > 0
                    ? ("MAGI-2 动态预览：等待第 " + previewStart + " 步画面（第 "
                       + Magi2PreviewStepList(previewStart, job.Steps) + " 步更新）")
                    : "动态预览未开启（勾选「动态预览」后重跑）");
                try { File.WriteAllText(promptFile, job.Prompt ?? "", new UTF8Encoding(false)); }
                catch (Exception ex) { Finish(false, "MAGI-2：写提示词临时文件失败：" + ex.Message); return; }

                string exe = (job.Magi2Exe ?? "").Trim();
                string root = (job.Magi2Root ?? "").Trim();
                if (exe.Length == 0 || !File.Exists(exe)) { Finish(false, "MAGI-2：找不到引擎 tela.exe：" + exe); return; }
                Magi2Paths p = ResolveMagi2Paths(root, job.Magi2Model, job.Magi2TextEncoder);
                if (p.Error.Length > 0) { Finish(false, "MAGI-2：" + p.Error); return; }

                string mode = string.IsNullOrEmpty(job.Magi2Mode) ? "t2v" : job.Magi2Mode;
                List<string> jobImgs = new List<string>();
                if (job.Magi2Images != null)
                    foreach (string s in job.Magi2Images) if (!string.IsNullOrEmpty(s)) jobImgs.Add(s);
                if (jobImgs.Count == 0 && !string.IsNullOrEmpty(job.Magi2Image)) jobImgs.Add(job.Magi2Image);
                string jobVideo = (job.Magi2Video ?? "").Trim();
                string jobAudioRef = (job.Magi2AudioRef ?? "").Trim();
                if (mode == "i2v") { jobVideo = ""; jobAudioRef = ""; }
                if (mode != "t2v")
                {
                    if (mode == "i2v" && jobImgs.Count == 0)
                    { Finish(false, "MAGI-2：图生视频需要一张首帧图"); return; }
                    if (mode == "r2v" && jobImgs.Count == 0 && jobVideo.Length == 0)
                    { Finish(false, "MAGI-2：参考图生成至少要有 1 张参考图或 1 段参考视频"); return; }
                    if (mode == "r2v" && jobImgs.Count > 4)
                    { Finish(false, "MAGI-2：参考图最多 4 张（现在 " + jobImgs.Count + " 张）"); return; }
                    for (int i = 0; i < jobImgs.Count; i++)
                        if (!File.Exists(jobImgs[i]))
                        { Finish(false, "MAGI-2：首帧/参考图不存在：" + jobImgs[i]); return; }
                    if (mode == "r2v" && jobVideo.Length > 0 && !File.Exists(jobVideo))
                    { Finish(false, "MAGI-2：参考视频不存在：" + jobVideo); return; }
                    if (mode == "r2v" && jobAudioRef.Length > 0)
                    {
                        if (!job.Magi2Audio) { Finish(false, "MAGI-2：使用参考音频需要勾选「生成音频」"); return; }
                        if (!File.Exists(jobAudioRef)) { Finish(false, "MAGI-2：参考音频不存在：" + jobAudioRef); return; }
                    }
                    if (p.WanVae.Length == 0) { Finish(false, "MAGI-2：图生视频 / 参考图生成需要 Wan2.2_VAE.pth"); return; }
                }
                if (job.Magi2Audio && (p.EarVae.Length == 0 || p.AudioStats.Length == 0))
                { Finish(false, "MAGI-2：生成音频需要 ear_vae.pyt 和 audio_latent_stats.safetensors"); return; }
                if (!Magi2SizeValid(job.Width, job.Height))
                { Finish(false, "MAGI-2：宽高必须是 16 的倍数（32–4096），现在是 " + job.Width + "×" + job.Height); return; }

                if (mode == "r2v" && jobAudioRef.Length > 0)
                {
                    Log("MAGI-2：编码参考音频（CPU，约几秒）…");
                    audioRefEncoded = Path.Combine(Path.GetTempPath(),
                        "tela-studio-magi2-audio-" + Guid.NewGuid().ToString("N") + ".safetensors");
                    string ae = EncodeMagi2AudioRef(jobAudioRef, audioRefEncoded, p, exe);
                    if (ae.Length > 0) { Finish(false, "MAGI-2 参考音频编码失败：" + ae); return; }
                    Log("MAGI-2：参考音频已编码成 EAR latent");
                    if (cancelRequested) { Finish(false, "已取消 MAGI-2 生成"); return; }
                }

                if ((mode == "i2v" || mode == "r2v") && p.WanVae.Length > 0)
                {
                    Log("MAGI-2：准备 Wan VAE 位置表（wan.tmap）…");
                    string we = EnsureMagi2WanTmap(p, exe);
                    if (we.Length > 0) { Finish(false, "MAGI-2 图生视频/参考生成需要 wan.tmap：" + we); return; }
                    Log("MAGI-2：wan.tmap 就绪 " + p.WanTmap);
                    if (cancelRequested) { Finish(false, "已取消 MAGI-2 生成"); return; }
                }
                if (job.Magi2Audio && p.EarVae.Length > 0)
                {
                    Log("MAGI-2：准备音频 VAE 位置表（ear.tmap）…");
                    string ee = EnsureMagi2EarTmap(p, exe);
                    if (ee.Length > 0) { Finish(false, "MAGI-2 生成音频需要 ear.tmap：" + ee); return; }
                    Log("MAGI-2：ear.tmap 就绪 " + p.EarTmap);
                    if (cancelRequested) { Finish(false, "已取消 MAGI-2 生成"); return; }
                }

                Magi2Req r = Magi2ReqFromJob(job, promptFile);
                r.AudioRef = audioRefEncoded;

                if (serve != null && serve.IsRunning)
                {
                    Log("MAGI-2 是独立命令行，先停掉常驻 tela serve（它占着显存）；下次 H3 出片会自动重启。");
                    try { serve.Stop(); } catch { }
                    Thread.Sleep(400);
                }

                // 预算 0=自动：移植工作台 resourcePlan —— 先按当前空闲显存算数值预算和预留，
                // 数值预算 + TELA_MAGI2_AUTO_RESERVE_MIB 才能让引擎在编码后重读显存、重排权重。
                bool vramAuto = r.VramGb <= 0, ramAuto = r.RamGb <= 0;
                int autoReserveMiB = 0, hostPinGb = 0;
                if (vramAuto || ramAuto)
                {
                    long vfree = 0, vtotal = 0;
                    if (vramAuto) Core.GpuMemory(out vfree, out vtotal);
                    long availMb = Core.AvailPhysMB(), totalMb = Core.TotalPhysMB(), commitMb = Core.AvailCommitHeadroomMB();
                    bool hasPinEnv = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TELA_HOST_PIN_LIMIT_MB"))
                        || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("H3_HOST_PIN_LIMIT_MB"));
                    Magi2AutoBudget ab = PlanMagi2AutoBudget(vramAuto, ramAuto, vfree, vtotal,
                        availMb / 1024.0, totalMb / 1024.0, commitMb / 1024.0, hasPinEnv, previewOn);
                    if (ab.Error.Length > 0) { Finish(false, "MAGI-2：" + ab.Error); return; }
                    if (vramAuto)
                    {
                        r.VramGb = ab.VramGb; autoReserveMiB = ab.VramReserveMiB;
                        Log("MAGI-2：显存自动 → " + ab.VramGb + " GiB（空闲 " + vfree + " MiB / 总 " + vtotal
                            + " MiB，目标预留 " + autoReserveMiB + " MiB"
                            + (previewOn ? "，其中动态预览 512 MiB" : "") + "）");
                    }
                    if (ramAuto)
                    {
                        r.RamGb = ab.RamGb; hostPinGb = ab.HostPinLimitGb;
                        Log("MAGI-2：内存自动 → " + ab.RamGb + " GiB（可用 " + availMb + " MiB"
                            + (hostPinGb > 0 ? "，高内存档：锁页上限 " + hostPinGb + " GiB" : "") + "）");
                    }
                }

                if (previewStart > 0)
                    Log("MAGI-2：动态预览开 · 第 " + Magi2PreviewStepList(previewStart, job.Steps)
                        + " 步更新（起始步 " + previewStart + "，5fps 循环，只留在内存）");
                else
                    Log("MAGI-2：动态预览关");

                if (job.Magi2Refiner)
                {
                    if (Math.Abs(r.Fps - 12.5) > 0.001)
                    {
                        Finish(false, "MAGI-2 精修需要 12.5 fps 的原片（精修输出固定 25 fps）；把帧率改成 12.5 再跑。");
                        return;
                    }
                    // 第二步要沿用原片的种子；界面填 -1（随机）时先在这里定一个具体值，两步共用
                    if (r.Seed < 0)
                    {
                        r.Seed = new Random(Guid.NewGuid().GetHashCode()).Next(0, int.MaxValue);
                        job.Seed = r.Seed;
                        Log("MAGI-2 精修需要一个具体种子：随机种子已定为 " + r.Seed + "（第一步和第二步共用）");
                    }
                    refineId = Guid.NewGuid().ToString("N");
                    refineDir = Magi2RefinerFolder(exe, refineId);
                    if (refineDir.Length == 0) { Finish(false, "MAGI-2 精修：算不出采样数据缓存目录。"); return; }
                    try
                    {
                        Directory.CreateDirectory(refineDir);
                        if (File.Exists(Path.Combine(refineDir, "samples.safetensors")))
                        {
                            Finish(false, "MAGI-2 精修：缓存目录里已经有采样数据（" + refineDir + "），请重试。");
                            return;
                        }
                    }
                    catch (Exception ex) { Finish(false, "MAGI-2 精修：建缓存目录失败：" + ex.Message); return; }
                    Log("MAGI-2 精修：第一步会顺带导出采样数据 → " + refineDir);
                }

                string args = BuildMagi2Args(r, p);
                Log("MAGI-2：" + mode + " " + job.Width + "×" + job.Height + "　" + job.Frames + " 帧 / " + job.Steps + " 步 · " + r.Fps + "fps"
                    + (r.Audio ? " · 生成音频" : "") + (string.IsNullOrEmpty(r.Lora) ? "" : " · LoRA " + Path.GetFileName(r.Lora))
                    + (p.ModelLabel.Length > 0 ? " · 模型 " + p.ModelLabel : "")
                    + (p.TextEncoderLabel.Length > 0 ? " · 文本编码器 " + p.TextEncoderLabel : ""));
                Log("命令：" + exe + " " + args);

                ProcessStartInfo si = new ProcessStartInfo(exe, args);
                si.UseShellExecute = false;
                si.CreateNoWindow = true;
                si.RedirectStandardOutput = true;
                si.RedirectStandardError = true;
                si.WorkingDirectory = Path.GetDirectoryName(exe);
                if (job.Magi2Refiner)
                {
                    try
                    {
                        // 引擎只在 studio 模式（TELA_STUDIO_PROGRESS=1）下导出采样数据，缺一个都不会写
                        si.EnvironmentVariables["TELA_STUDIO_PROGRESS"] = "1";
                        si.EnvironmentVariables[Magi2RefinerJobEnv] = refineId;
                    }
                    catch { }
                }
                if (p.WanTmap.Length > 0 || p.EarTmap.Length > 0)
                {
                    try
                    {
                        if (p.WanTmap.Length > 0) si.EnvironmentVariables["TELA_STUDIO_WAN"] = p.WanVae;
                        if (p.EarTmap.Length > 0) si.EnvironmentVariables["TELA_STUDIO_EAR"] = p.EarVae;
                        si.EnvironmentVariables["TELA_CACHE"] = Path.GetDirectoryName(p.WanTmap.Length > 0 ? p.WanTmap : p.EarTmap);
                    }
                    catch { }
                }
                if (autoReserveMiB > 0 || previewStart > 0)
                {
                    try
                    {
                        si.EnvironmentVariables["TELA_STUDIO_PROGRESS"] = "1";
                    }
                    catch { }
                }
                if (autoReserveMiB > 0)
                {
                    try
                    {
                        si.EnvironmentVariables["TELA_MAGI2_AUTO_RESERVE_MIB"] =
                            autoReserveMiB.ToString(CultureInfo.InvariantCulture);
                    }
                    catch { }
                }
                if (previewStart > 0)
                {
                    try
                    {
                        si.EnvironmentVariables["TELA_MAGI2_PREVIEW_STEP"] =
                            previewStart.ToString(CultureInfo.InvariantCulture);
                    }
                    catch { }
                }
                if (hostPinGb > 0)
                {
                    try
                    {
                        si.EnvironmentVariables["TELA_HOST_PIN_LIMIT_MB"] =
                            (hostPinGb * 1024).ToString(CultureInfo.InvariantCulture);
                    }
                    catch { }
                }
                string ffDir = EnvFixer.FfmpegDirForPath();
                if (ffDir != null)
                {
                    string oldPath = si.EnvironmentVariables["PATH"];
                    si.EnvironmentVariables["PATH"] = ffDir + ";" + (oldPath == null ? "" : oldPath);
                }

                DataReceivedEventHandler onLine = delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    string line = e.Data.Trim();
                    if (line.Length == 0) return;
                    lock (tail)
                    {
                        tail.Add(line.Length > 300 ? line.Substring(0, 300) : line);
                        // 留 20 行：引擎报错常常在最后几行才点明原因（例如权重格式被拒），8 行容易被进度行挤掉
                        if (tail.Count > 20) tail.RemoveAt(0);
                    }
                    bool show = line.IndexOf("magi2", StringComparison.OrdinalIgnoreCase) >= 0
                        || line.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0
                        || line.IndexOf("fail", StringComparison.OrdinalIgnoreCase) >= 0
                        || line.IndexOf("step", StringComparison.OrdinalIgnoreCase) >= 0
                        || line.IndexOf("spark", StringComparison.OrdinalIgnoreCase) >= 0
                        || line.IndexOf("saved", StringComparison.OrdinalIgnoreCase) >= 0
                        || line.IndexOf("loading", StringComparison.OrdinalIgnoreCase) >= 0
                        || line.IndexOf('%') >= 0;
                    if (show) Log("  " + (line.Length > 220 ? line.Substring(0, 220) : line));
                };

                Magi2PreviewReader previewReader = new Magi2PreviewReader();
                int lastPreviewStep = 0;
                DataReceivedEventHandler onErrLine = delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    if (previewStart > 0)
                    {
                        Magi2PreviewPacket pk;
                        try
                        {
                            if (previewReader.Feed(e.Data, out pk))
                            {
                                if (pk != null && pk.Step >= previewStart && pk.Step <= job.Steps
                                    && pk.Step > lastPreviewStep)
                                {
                                    lastPreviewStep = pk.Step;
                                    Magi2PreviewPacket got = pk;
                                    string info = "第 " + got.Step + " / " + job.Steps + " 步 · "
                                        + (got.Turbo ? "仅供预览" : "粗略预览") + " · " + got.Frames + " 帧循环";
                                    PreviewUi(delegate
                                    {
                                        if (previewPane != null && !previewPane.IsDisposed)
                                            previewPane.SetRgbFrames(got.Rgb, got.Width, got.Height, got.Frames, info);
                                    });
                                }
                                return;      // 这行是预览（含 Base64），绝不进普通日志
                            }
                        }
                        catch { return; }  // 预览解析失败只丢这一行，不能影响生成
                    }
                    onLine(s, e);
                };

                // 判定成功不能只看「文件在不在」：上一轮留下的旧文件、引擎中途崩掉留下的半截文件，
                // 都会让 File.Exists 成立。所以开跑前先记下输出文件的旧状态，结束后要求
                // 「退出码为 0 + 文件非空 + 确实是这次重写的」。
                int magi2Exit = -1;
                bool outExistedBefore = false;
                long outLenBefore = 0;
                DateTime outWriteBefore = DateTime.MinValue;
                try
                {
                    if (File.Exists(job.OutputPath))
                    {
                        FileInfo fi0 = new FileInfo(job.OutputPath);
                        outExistedBefore = true;
                        outLenBefore = fi0.Length;
                        outWriteBefore = fi0.LastWriteTimeUtc;
                    }
                }
                catch { }

                using (Process p2 = new Process())
                {
                    p2.StartInfo = si;
                    p2.OutputDataReceived += onLine;
                    p2.ErrorDataReceived += onErrLine;
                    magiProc = p2;
                    p2.Start();
                    p2.BeginOutputReadLine();
                    p2.BeginErrorReadLine();
                    while (!p2.HasExited)
                    {
                        if (cancelRequested) { try { p2.Kill(); } catch { } break; }
                        Thread.Sleep(300);
                    }
                    try { p2.WaitForExit(3000); } catch { }
                    // 补一次无参 WaitForExit：把异步收到的输出冲刷完，报错时才不会漏掉引擎的最后一行
                    try { if (p2.HasExited) p2.WaitForExit(); } catch { }
                    try { magi2Exit = p2.ExitCode; } catch { }   // 退出码要留到 using 块外判断，块里 p2 已释放
                    magiProc = null;
                }

                if (cancelRequested)
                {
                    if (previewStart > 0) ClosePreviewWindow("已取消，预览停在最后一帧");
                    Finish(false, "已取消 MAGI-2 生成"); return;
                }
                bool outOk = false;
                string outWhy = "";
                string outNote = "";
                try
                {
                    if (magi2Exit != 0)
                    {
                        outWhy = "引擎退出码 " + magi2Exit + "（0 才算正常退出）";
                        if (File.Exists(job.OutputPath))
                            outNote = "\r\n\r\n输出路径上有文件，但引擎是异常退出的，可能是半截成片，自己先打开看一眼：\r\n" + job.OutputPath;
                    }
                    else if (!File.Exists(job.OutputPath)) outWhy = "引擎正常退出，但没写出文件";
                    else
                    {
                        FileInfo fi = new FileInfo(job.OutputPath);
                        if (fi.Length <= 0) outWhy = "输出文件是 0 字节";
                        else if (outExistedBefore && fi.LastWriteTimeUtc <= outWriteBefore && fi.Length == outLenBefore)
                            outWhy = "输出路径上还是开跑前那个旧文件（引擎没重写）";
                        else outOk = true;
                    }
                }
                catch (Exception ex) { outWhy = "检查输出文件失败：" + ex.Message; }

                if (!outOk)
                {
                    string why = "";
                    lock (tail) if (tail.Count > 0) why = "\r\n\r\n引擎最后说：" + Environment.NewLine + string.Join(Environment.NewLine, tail.ToArray());
                    if (previewStart > 0) ClosePreviewWindow("任务失败，预览停在最后一帧");
                    Finish(false, "MAGI-2 没出文件（" + outWhy + "）" + outNote + why);
                    return;
                }
                Log("MAGI-2 完成：" + job.OutputPath);
                if (job.Magi2Refiner)
                {
                    string samples = Path.Combine(refineDir, "samples.safetensors");
                    if (!File.Exists(samples) || new FileInfo(samples).Length < 128)
                    {
                        Finish(false, "MAGI-2 原片已出，但引擎没有导出精修用的采样数据。"
                            + Environment.NewLine + Environment.NewLine
                            + "要用 TELA-MAGI2-Refiner 包里带精修补丁的 tela.exe（当前：" + exe + "）。"
                            + Environment.NewLine + "原片仍在：" + job.OutputPath);
                        return;
                    }
                    Magi2RefineSource src = new Magi2RefineSource();
                    src.Id = refineId; src.Output = job.OutputPath; src.Samples = samples;
                    src.Width = job.Width; src.Height = job.Height; src.Seed = r.Seed;
                    src.Audio = job.Magi2Audio; src.Model = job.Magi2Model ?? "";
                    src.CreatedTicks = DateTime.Now.Ticks;
                    string we = Magi2WriteRefineSource(refineDir, refineId, job.OutputPath, src.Width, src.Height,
                        src.Seed, src.Audio, src.Model, new FileInfo(samples).Length, job.Frames, job.Steps);
                    if (we.Length > 0)
                    {
                        // 没索引的采样数据谁也用不了（「只精修上次原片」只认带索引的目录），留着就是永久垃圾；
                        // 这里不清空 refineDir，让 finally 把它整个删掉
                        Log("MAGI-2 精修：写采样数据索引失败（" + we + "），这次之后不能用「只精修上次原片」，缓存已清掉。");
                    }
                    else refineDir = "";      // 索引写好了，finally 里别再当失败清理
                    if (job.Magi2RefinerAuto)
                    {
                        string refined;
                        string re = RunMagi2Refine(job, src, out refined);
                        if (re.Length > 0)
                        {
                            if (previewStart > 0) ClosePreviewWindow("精修失败，原片已保留");
                            Finish(false, "MAGI-2 原片已完成，但精修没成功：" + re
                                + Environment.NewLine + Environment.NewLine + "原片仍在：" + job.OutputPath
                                + Environment.NewLine + "采样数据也留着，可以用「只精修上次原片」再试。");
                            return;
                        }
                        Log("MAGI-2 精修完成：" + refined);
                        job.OutputPath = refined;   // 生成记录的「成片」要指精修版（原片仍留在目录里）
                        if (!suppressFinish) try { Process.Start("explorer.exe", "/select,\"" + refined + "\""); } catch { }
                        if (previewStart > 0) ClosePreviewWindow("完成，精修版已保存");
                        Finish(true, "MAGI-2 完成（原片 + 精修版）→ " + refined);
                        return;
                    }
                    Log("MAGI-2：采样数据已保留，之后可以用「只精修上次原片」单独跑第二步。");
                }
                if (!suppressFinish) try { Process.Start("explorer.exe", "/select,\"" + job.OutputPath + "\""); } catch { }
                if (previewStart > 0) ClosePreviewWindow("完成，成片已保存");
                Finish(true, "MAGI-2 完成 → " + job.OutputPath);
            }
            catch (Exception ex) { Finish(false, "MAGI-2 失败：" + ex.Message); }
            finally
            {
                try { if (File.Exists(promptFile)) File.Delete(promptFile); } catch { }
                try { if (audioRefEncoded.Length > 0 && File.Exists(audioRefEncoded)) File.Delete(audioRefEncoded); } catch { }
                // 精修缓存：成功并写好索引后 refineDir 已清空；没导出数据就整目录删掉，别留空壳
                if (refineDir.Length > 0)
                {
                    try
                    {
                        string s1 = Path.Combine(refineDir, "samples.safetensors");
                        if (File.Exists(s1)) File.Delete(s1);
                        string s2 = Path.Combine(refineDir, Magi2RefinerSourceFile);
                        if (File.Exists(s2)) File.Delete(s2);
                        Directory.Delete(refineDir);
                    }
                    catch { }
                }
                if (object.ReferenceEquals(activeJob, job)) activeJob = null;
            }
        }

        /// <summary>生成记录 / 素材库「复用参数」：把 MAGI-2 快照填回 MAGI-2 页（不自动开跑）。</summary>
        void ReuseMagi2History(RenderJob j)
        {
            if (j == null) return;
            SelectTab("magi2");
            SyncMode();
            if (!string.IsNullOrEmpty(j.Magi2Root)) txtMagiRoot.Text = j.Magi2Root;
            RefreshMagi2Models(j.Magi2Model);
            RefreshMagi2TextEncoders(j.Magi2TextEncoder);
            if (!string.IsNullOrEmpty(j.Magi2Exe)) txtMagiExe.Text = j.Magi2Exe;
            RefreshMagi2Loras();
            cboMagiMode.SelectedIndex = j.Magi2Mode == "i2v" ? 1 : (j.Magi2Mode == "r2v" ? 2 : 0);
            txtMagiPrompt.Text = j.Prompt ?? "";
            magi2Images.Clear();
            if (j.Magi2Images != null)
                foreach (string f in j.Magi2Images) if (!string.IsNullOrEmpty(f)) magi2Images.Add(f);
            if (magi2Images.Count == 0 && !string.IsNullOrEmpty(j.Magi2Image)) magi2Images.Add(j.Magi2Image);
            if (cboMagiMode.SelectedIndex == 1 && magi2Images.Count > 1) magi2Images.RemoveRange(1, magi2Images.Count - 1);
            RefreshMagi2ImageList();
            txtMagiVideo.Text = cboMagiMode.SelectedIndex == 1 ? "" : (j.Magi2Video ?? "");
            txtMagiAudioRef.Text = cboMagiMode.SelectedIndex == 1 ? "" : (j.Magi2AudioRef ?? "");
            UpdateMagi2AuxLabels();

            int ti = -1, ai = -1;
            for (int t = 0; t < Magi2ResNames.Length && ti < 0; t++)
                for (int a = 0; a < Magi2AspectVals.Length; a++)
                {
                    int w0, h0;
                    Magi2SizeFor(t, a, out w0, out h0);
                    if (w0 == j.Width && h0 == j.Height) { ti = t; ai = a; break; }
                }
            magiSizeSync = true;
            try
            {
                if (ti >= 0) { cboMagiRes.SelectedIndex = ti; cboMagiAspect.SelectedIndex = ai; }
                else { cboMagiRes.SelectedIndex = Magi2ResNames.Length; cboMagiAspect.SelectedIndex = Magi2AspectVals.Length; }
            }
            finally { magiSizeSync = false; }
            if (ti >= 0) { magi2LastResIndex = ti; magi2LastAspectIndex = ai; }
            SetMagi2SizeFields(j.Width, j.Height);

            double fps = j.Magi2Fps > 0 ? j.Magi2Fps : 12.5;
            cboMagiFps.SelectedIndex = fps >= 25.0 ? 1 : 0;
            int sec = (int)Math.Round(j.Frames / fps, MidpointRounding.AwayFromZero);
            if (sec < 1) sec = 1; if (sec > 30) sec = 30;
            numMagiSec.Value = sec;
            numMagiSteps.Value = Math.Max(numMagiSteps.Minimum, Math.Min(numMagiSteps.Maximum, j.Steps));
            decimal sd = j.Seed;
            if (sd < numMagiSeed.Minimum) sd = numMagiSeed.Minimum;
            if (sd > numMagiSeed.Maximum) sd = numMagiSeed.Maximum;
            numMagiSeed.Value = sd;
            decimal vv = (decimal)j.Magi2VramGb; if (vv < numMagiVram.Minimum) vv = numMagiVram.Minimum; if (vv > numMagiVram.Maximum) vv = numMagiVram.Maximum; numMagiVram.Value = vv;
            decimal rr = (decimal)j.Magi2RamGb; if (rr < numMagiRam.Minimum) rr = numMagiRam.Minimum; if (rr > numMagiRam.Maximum) rr = numMagiRam.Maximum; numMagiRam.Value = rr;
            chkMagiAudio.Checked = j.Magi2Audio;
            chkMagiSpark.Checked = j.Magi2Spark;
            chkMagiPreview.Checked = j.Magi2Preview;
            if (chkMagiRefiner != null) chkMagiRefiner.Checked = j.Magi2Refiner;
            if (cboMagiRefScale != null) cboMagiRefScale.SelectedIndex = j.Magi2RefinerScale == "2x" ? 1 : 0;
            if (numMagiRefNoise != null)
            {
                // 和 HistoryStore.Normalize 一个口径：越界一律回默认，不夹到边界
                decimal nv = (j.Magi2RefinerNoise < 1 || j.Magi2RefinerNoise > 600) ? 220 : j.Magi2RefinerNoise;
                if (nv < numMagiRefNoise.Minimum) nv = numMagiRefNoise.Minimum;
                if (nv > numMagiRefNoise.Maximum) nv = numMagiRefNoise.Maximum;
                numMagiRefNoise.Value = nv;
            }
            if (txtMagiRefDir != null) txtMagiRefDir.Text = j.Magi2RefinerDir ?? "";
            if (txtMagiRefLoraDir != null) txtMagiRefLoraDir.Text = j.Magi2RefinerLoraDir ?? "";
            if (txtMagiRefPython != null) txtMagiRefPython.Text = j.Magi2RefinerPython ?? "";
            if (chkMagiRefAuto != null) chkMagiRefAuto.Checked = j.Magi2RefinerAuto;
            if (j.Magi2RefineOnly)
            {
                // 这条记录是「只精修上次原片」的产物（成片是精修版）。复用参数时按「原片 + 自动精修」填回去，
                // 用户点「开始生成」得到的才是同样的东西
                if (chkMagiRefAuto != null) chkMagiRefAuto.Checked = true;
                Log("这条记录是「只精修上次原片」的结果：已按原片参数填回，并勾上「原片出来后自动精修」。");
            }
            string want = Path.GetFileName(j.Magi2Lora ?? "");
            int sel = 0;
            for (int i = 1; i < cboMagiLora.Items.Count; i++)
                if (string.Equals(cboMagiLora.Items[i].ToString(), want, StringComparison.OrdinalIgnoreCase)) { sel = i; break; }
            cboMagiLora.SelectedIndex = sel;
            Log("已复用 MAGI-2 参数（" + j.Width + "×" + j.Height + "，" + j.Frames + " 帧，" + j.Steps + " 步）；点「开始生成 MAGI-2」才会开跑。");
            if (want.Length > 0 && sel == 0) Log("注意：这条记录的 LoRA 现在没在模型目录里找到：" + want);
        }

        /// <summary>开发/截图验证：模拟一次 MAGI-2 成功任务走 Finish → 生成记录 → 复用参数。</summary>
        public string DiagSeedMagi2History(string outputFile)
        {
            RenderJob j = new RenderJob();
            j.Mode = "magi2";
            j.Prompt = "MAGI-2 历史自检：一只橘猫在窗台晒太阳";
            j.Width = 576; j.Height = 432; j.Frames = 63; j.Steps = 6; j.Seed = 4321;
            j.Magi2Root = (txtMagiRoot.Text ?? "").Trim();
            j.Magi2Exe = (txtMagiExe.Text ?? "").Trim();
            j.Magi2Mode = "t2v"; j.Magi2Fps = 12.5; j.Magi2Audio = true; j.Magi2Spark = false;
            j.OutputPath = outputFile ?? "";
            j.RunId = Guid.NewGuid().ToString("N");
            activeJob = j;
            activeJobStart = DateTime.Now.AddSeconds(-12.5);
            Finish(true, "MAGI-2 完成 → " + (outputFile ?? ""));
            activeJob = null;
            if (HistoryVisible()) RefreshHistoryList();
            return "history_count=" + historyEntries.Count + "|mode=" + (historyEntries.Count > 0 ? historyEntries[0].Mode : "");
        }

        /// <summary>开发自检：走一遍真实的 audio_ref.py 参考音频编码（临时文件，用完删）。</summary>
        public string DiagMagi2AudioEncode(string input)
        {
            string exe = (txtMagiExe.Text ?? "").Trim();
            Magi2Paths p = ResolveMagi2Paths((txtMagiRoot.Text ?? "").Trim(), SelectedMagi2ModelKey(), SelectedMagi2TextEncoderKey());
            if (p.Error.Length > 0) return "resolve_error=" + p.Error;
            string outp = Path.Combine(Path.GetTempPath(), "tela-studio-magi2-astest-" + Guid.NewGuid().ToString("N") + ".safetensors");
            string err = EncodeMagi2AudioRef(input, outp, p, exe);
            long bytes = 0;
            try { if (File.Exists(outp)) bytes = new FileInfo(outp).Length; } catch { }
            try { if (File.Exists(outp)) File.Delete(outp); } catch { }
            return err.Length == 0 ? ("ok bytes=" + bytes) : ("error=" + err);
        }

        /// <summary>开发/截图验证：等价于在下拉框里选一个模型版本。</summary>
        public void SetMagi2ModelForTest(string key)
        {
            RefreshMagi2Models(key);
        }

        /// <summary>开发/截图验证：等价于在文本编码器下拉里选一项。</summary>
        public void SetMagi2TextEncoderForTest(string key)
        {
            RefreshMagi2TextEncoders(key);
        }

        // ---------------- Refiner 二采：开关联动 / 单独重跑第二步 ----------------

        /// <summary>精修权重的默认目录：和 TELA-MAGI2-Refiner 并排的 magi2-Tela\Refiner。</summary>
        static string FindMagi2RefinerDirDefault()
        {
            try
            {
                string baseDir = AppInfo.AppDir.TrimEnd('\\', '/');
                string parent = Path.GetDirectoryName(baseDir);
                string[] cands = new string[] {
                    Path.Combine(parent ?? "", "magi2-Tela", "Refiner"),
                    Path.Combine(baseDir, "magi2-Tela", "Refiner")
                };
                foreach (string c in cands) if (Directory.Exists(c)) return c;
            }
            catch { }
            return "";
        }

        /// <summary>勾上精修后原片只能是 12.5 fps；参数控件跟着开关置灰，免得以为改了没用。</summary>
        void OnMagi2RefinerChanged()
        {
            if (chkMagiRefiner == null) return;
            bool on = chkMagiRefiner.Checked;
            if (on && cboMagiFps != null && cboMagiFps.SelectedIndex != 0)
            {
                cboMagiFps.SelectedIndex = 0;
                Log("MAGI-2 精修：原片必须是 12.5 fps（精修输出固定 25 fps），帧率已改回 12.5");
            }
            if (cboMagiRefScale != null) cboMagiRefScale.Enabled = on;
            if (numMagiRefNoise != null) numMagiRefNoise.Enabled = on;
            if (chkMagiRefAuto != null) chkMagiRefAuto.Enabled = on;
        }

        /// <summary>只跑第二步：用最近一条还留着采样数据的原片，按当前界面上的精修参数重新精修。</summary>
        void StartMagi2RefineOnly()
        {
            if (worker != null && worker.IsAlive) { Log("已有任务在跑"); return; }
            string exe = (txtMagiExe.Text ?? "").Trim();
            if (exe.Length == 0 || !File.Exists(exe))
            {
                MessageBox.Show(this, "先选择 MAGI-2 引擎 tela.exe", "提示");
                return;
            }
            List<Magi2RefineSource> srcs = Magi2ListRefineSources(exe);
            if (srcs.Count == 0)
            {
                MessageBox.Show(this,
                    "没有找到带采样数据的原片。\r\n\r\n先勾「启用 Refiner 二采」生成一段 12.5 fps 的原片，引擎才会顺带导出精修要用的数据。",
                    "没有可精修的原片");
                return;
            }
            Magi2RefineSource src = srcs[0];
            RenderJob job = BuildMagi2RefineJobFromUi(src);
            if (job == null) return;
            if (serve != null && serve.IsRunning)
            {
                Log("精修要占显存，先停掉常驻 tela serve；下次 H3 出片会自动重启。");
                try { serve.Stop(); } catch { }
                Thread.Sleep(400);
            }
            cancelRequested = false;
            runStart = DateTime.Now;
            warnedLowMem = false;
            lastJobOk = false;
            suppressFinish = false;
            BeginRunLog();
            btnStart.Enabled = false;
            btnMagiStart.Enabled = false;
            btnCancel.Enabled = true;
            bar.Style = ProgressBarStyle.Marquee;
            bar.Value = 0;
            bar.MarqueeAnimationSpeed = 30;
            lblStatus.Text = "MAGI-2 精修中…";
            worker = new Thread(delegate() { RunMagi2RefineOnly(job, src); });
            worker.IsBackground = true;
            worker.Start();
        }

        /// <summary>只精修时的参数快照：不需要提示词，但要记精修参数和原片信息，进生成记录。
        /// 原片信息必须来自采样数据索引（src），否则详情页会显示默认尺寸/种子，
        /// 「复用参数」「再来一次」也会按默认尺寸去跑一段全新的生成。</summary>
        RenderJob BuildMagi2RefineJobFromUi(Magi2RefineSource src)
        {
            RenderJob j = new RenderJob();
            j.Mode = "magi2";
            j.Prompt = (txtMagiPrompt.Text ?? "").Trim();
            j.Magi2Root = (txtMagiRoot.Text ?? "").Trim();
            j.Magi2Exe = (txtMagiExe.Text ?? "").Trim();
            j.Magi2Model = SelectedMagi2ModelKey();
            j.Magi2TextEncoder = SelectedMagi2TextEncoderKey();
            j.Magi2Mode = "t2v";
            j.Magi2Fps = 12.5;
            if (src != null)
            {
                j.Width = src.Width; j.Height = src.Height; j.Seed = src.Seed;
                j.Magi2Audio = src.Audio;
                if (src.Frames > 0) j.Frames = src.Frames;
                if (src.Steps > 0) j.Steps = src.Steps;
                j.Magi2RefineSourceId = src.Id;
            }
            else j.Magi2Audio = chkMagiAudio.Checked;
            j.Magi2Refiner = true;
            j.Magi2RefinerScale = cboMagiRefScale.SelectedIndex == 1 ? "2x" : "trained";
            j.Magi2RefinerNoise = (int)numMagiRefNoise.Value;
            j.Magi2RefinerDir = (txtMagiRefDir.Text ?? "").Trim();
            j.Magi2RefinerLoraDir = (txtMagiRefLoraDir.Text ?? "").Trim();
            j.Magi2RefinerPython = (txtMagiRefPython.Text ?? "").Trim();
            j.Magi2RefinerAuto = false;
            j.Magi2RefineOnly = true;      // 这条记录是「只精修」的产物，重跑时回到第二步
            j.RunId = Guid.NewGuid().ToString("N");
            return j;
        }

        void RunMagi2RefineOnly(RenderJob job, Magi2RefineSource src)
        {
            activeJob = job;
            activeJobStart = DateTime.Now;
            try
            {
                ResetPreview("精修不产生动态预览");
                string refined;
                string err = RunMagi2Refine(job, src, out refined);
                if (err.Length > 0) { Finish(false, "MAGI-2 精修失败：" + err); return; }
                job.OutputPath = refined;
                Log("MAGI-2 精修完成：" + refined);
                if (!suppressFinish) try { Process.Start("explorer.exe", "/select,\"" + refined + "\""); } catch { }
                Finish(true, "MAGI-2 精修完成 → " + refined);
            }
            catch (Exception ex) { Finish(false, "MAGI-2 精修失败：" + ex.Message); }
            finally { if (object.ReferenceEquals(activeJob, job)) activeJob = null; }
        }

        /// <summary>重跑一条「只精修」记录：按记录里的精修编号找回采样数据再跑第二步；
        /// 找不到就明确报错，不悄悄换成最近一条别的原片。</summary>
        void RunMagi2RefineOnlyFromJob(RenderJob job)
        {
            string exe = (job.Magi2Exe ?? "").Trim();
            if (exe.Length == 0 || !File.Exists(exe)) { Finish(false, "MAGI-2 精修：找不到引擎 tela.exe：" + exe); return; }
            string want = (job.Magi2RefineSourceId ?? "").Trim();
            Magi2RefineSource pick = null;
            if (want.Length > 0)
                foreach (Magi2RefineSource s in Magi2ListRefineSources(exe))
                    if (s.Id == want) { pick = s; break; }
            if (pick == null)
            {
                Finish(false, "MAGI-2 精修：这条记录用的采样数据已经不在了（" + (want.Length > 0 ? want : "记录里没带编号") + "）。"
                    + Environment.NewLine + Environment.NewLine
                    + "可以点「复用参数」把原片参数填回界面，重新生成一段原片再精修。");
                return;
            }
            RunMagi2RefineOnly(job, pick);
        }

        /// <summary>开发/截图用：把精修开关和参数摆到界面上。</summary>
        public void SetMagi2RefinerForTest(bool on, string scale, int noise, string dir, string loraDir, string python)
        {
            if (chkMagiRefiner == null) return;
            chkMagiRefiner.Checked = on;
            if (cboMagiRefScale != null && scale != null) cboMagiRefScale.SelectedIndex = scale == "2x" ? 1 : 0;
            if (numMagiRefNoise != null && noise >= 1 && noise <= 600) numMagiRefNoise.Value = noise;
            if (txtMagiRefDir != null && dir != null) txtMagiRefDir.Text = dir;
            if (txtMagiRefLoraDir != null && loraDir != null) txtMagiRefLoraDir.Text = loraDir;
            if (txtMagiRefPython != null && python != null) txtMagiRefPython.Text = python;
        }

        /// <summary>开发自检：列出当前引擎目录下还能精修的原片。</summary>
        public string DiagMagi2RefineSources()
        {
            string exe = (txtMagiExe.Text ?? "").Trim();
            List<Magi2RefineSource> srcs = Magi2ListRefineSources(exe);
            StringBuilder sb = new StringBuilder();
            sb.Append("count=").Append(srcs.Count);
            for (int i = 0; i < srcs.Count && i < 5; i++)
                sb.Append("|").Append(Path.GetFileName(srcs[i].Output)).Append("@")
                  .Append(srcs[i].Width).Append("x").Append(srcs[i].Height).Append(" seed=").Append(srcs[i].Seed);
            return sb.ToString();
        }

        /// <summary>开发/截图用：指定 MAGI-2 模型目录和引擎（.next 构建放在 build 目录，默认探测不到）。</summary>
        public void SetMagi2PathsForTest(string root, string exe)
        {
            if (!string.IsNullOrEmpty(root))
            {
                txtMagiRoot.Text = root;
                RefreshMagi2Models(); RefreshMagi2TextEncoders(); RefreshMagi2Loras();
            }
            if (!string.IsNullOrEmpty(exe)) txtMagiExe.Text = exe;
        }

        /// <summary>开发用：把一次真实生成要用的参数摆到界面上（走的就是用户点「开始生成」那条路）。</summary>
        public void SetMagi2RunParamsForTest(string prompt, string size, string steps, string seed, string sec,
            bool refiner, string scale, string noise, string dir, string loraDir, string python, bool auto)
        {
            if (!string.IsNullOrEmpty(prompt)) txtMagiPrompt.Text = prompt;
            if (!string.IsNullOrEmpty(size))
            {
                string[] ab = size.ToLower().Split('x');
                int w, h;
                if (ab.Length == 2 && int.TryParse(ab[0], out w) && int.TryParse(ab[1], out h))
                    SetMagi2CustomSizeForTest(w, h);
            }
            int v;
            if (int.TryParse(steps, out v) && v >= 1 && v <= 64) numMagiSteps.Value = v;
            decimal sd;
            if (decimal.TryParse(seed, out sd)) numMagiSeed.Value = sd;
            if (int.TryParse(sec, out v) && v >= 1 && v <= 30) numMagiSec.Value = v;
            cboMagiMode.SelectedIndex = 0;
            cboMagiFps.SelectedIndex = 0;
            chkMagiAudio.Checked = false;
            chkMagiSpark.Checked = false;
            chkMagiPreview.Checked = false;
            magi2Images.Clear(); RefreshMagi2ImageList();
            txtMagiVideo.Text = ""; txtMagiAudioRef.Text = "";
            int nz = 220;
            int.TryParse(noise, out nz);
            SetMagi2RefinerForTest(refiner, scale, nz, dir, loraDir, python);
            if (chkMagiRefAuto != null) chkMagiRefAuto.Checked = auto;
        }

        public void StartMagi2ForTest() { StartMagi2(); }

        /// <summary>开发用：等价于点「只精修上次原片」。</summary>
        public void StartMagi2RefineOnlyForTest() { StartMagi2RefineOnly(); }

        /// <summary>开发用：开跑前先探一遍，避免自动化测试被参数校验的弹窗卡住。</summary>
        public string DiagMagi2Preflight()
        {
            string exe = (txtMagiExe.Text ?? "").Trim();
            if (exe.Length == 0 || !File.Exists(exe)) return "exe_missing=" + exe;
            Magi2Paths p = ResolveMagi2Paths((txtMagiRoot.Text ?? "").Trim(), SelectedMagi2ModelKey(), SelectedMagi2TextEncoderKey());
            if (p.Error.Length > 0) return "paths_error=" + p.Error;
            if ((txtMagiPrompt.Text ?? "").Trim().Length == 0) return "prompt_empty";
            return "ok|model=" + p.ModelKey + "|te=" + p.TextEncoderKey + "|turbo=" + (p.TurboVae.Length > 0);
        }

        /// <summary>开发用：跑完把状态栏结论和可精修原片列表打出来。</summary>
        public string DiagMagi2RunResult()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("status=" + (lblStatus.Text ?? ""));
            sb.AppendLine("lastJobOk=" + lastJobOk);
            sb.AppendLine("sources=" + DiagMagi2RefineSources());
            return sb.ToString();
        }
    }
}
