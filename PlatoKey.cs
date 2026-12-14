// PlatoKey.cs - tela 的 Plato Key（小编码器投影）解析与配对校验
// 只读 safetensors 文件头，不读权重数据：几个 GB 的 key 也能秒开。
//
// tela 源码（native/src/models/common/plato_key.cpp）认的两种写法：
//   A. weight(2D) + mu_x(1D) + mu_y(1D)      —— 线性投影 + 两端均值
//   B. R(2D) + donor_mean(1D) + target_mean(1D)
// 可选：scale（标量）、token0_sink、vision 三件套（weight_vision/mu_x_vision/mu_y_vision
// 或 vision_R/vision_donor_mean/vision_target_mean）、vision_scale。
// 引擎会校验：张量必须 2 维/浮点、来源维度 == 小编码器隐藏维度、目标维度 == 32B 隐藏维度。
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace TelaStudio
{
    /// <summary>safetensors 里的一个张量描述（只有头里的元信息）。</summary>
    public class StTensor
    {
        public string Name = "";
        public string Dtype = "";
        public long[] Shape = new long[0];
        public long Offset;
        public long Bytes;

        public string ShapeText
        {
            get
            {
                if (Shape == null || Shape.Length == 0) return "[]";
                StringBuilder sb = new StringBuilder("[");
                for (int i = 0; i < Shape.Length; i++)
                {
                    if (i > 0) sb.Append("×");
                    sb.Append(Shape[i]);
                }
                sb.Append("]");
                return sb.ToString();
            }
        }
    }

    /// <summary>safetensors 文件头：张量表 + __metadata__。</summary>
    public class StHeader
    {
        public Dictionary<string, StTensor> Tensors = new Dictionary<string, StTensor>(StringComparer.Ordinal);
        public Dictionary<string, string> Meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string Error = "";
        public long HeaderBytes;

        public bool Ok { get { return Error.Length == 0; } }
    }

    /// <summary>一个 Plato Key 文件的自检结果。</summary>
    public class PlatoKeyProbe
    {
        public string Path = "";
        public string FileName = "";
        public long SizeBytes;
        public long HeaderBytes;
        public string HeaderError = "";

        public string Schema = "";              // 检出的写法；空 = 不是 Plato Key
        public int SourceDim;                   // 小编码器隐藏维度
        public int TargetDim;                   // 32B 隐藏维度
        public string WeightName = "";
        public string WeightDtype = "";
        public string WeightShapeText = "";
        public bool HasVision, HasSink, HasScale;
        public string Version = "";
        public string MetaText = "";
        public int TensorCount;

        public List<string> Errors = new List<string>();
        public List<string> Warnings = new List<string>();
        public List<string> TensorLines = new List<string>();

        /// <summary>文件本身没问题（能不能配对要看编码器，见 PlatoKey.CheckPair）。</summary>
        public bool Ok { get { return HeaderError.Length == 0 && Errors.Count == 0; } }

        public string SizeText
        {
            get
            {
                if (SizeBytes <= 0) return "—";
                if (SizeBytes >= 1024L * 1024 * 1024)
                    return (SizeBytes / (1024.0 * 1024 * 1024)).ToString("0.00") + " GB";
                if (SizeBytes >= 1024L * 1024)
                    return (SizeBytes / (1024.0 * 1024)).ToString("0.0") + " MB";
                return (SizeBytes / 1024.0).ToString("0.0") + " KB";
            }
        }

        public string DimText
        {
            get { return SourceDim > 0 || TargetDim > 0 ? SourceDim + " → " + TargetDim : "—"; }
        }

        /// <summary>下拉/列表里的一句话结论。</summary>
        public string Verdict
        {
            get
            {
                if (HeaderError.Length > 0) return "读不了：" + HeaderError;
                if (Errors.Count > 0) return Errors[0];
                if (Warnings.Count > 0) return "可用（有提醒）";
                return "可用";
            }
        }
    }

    /// <summary>text_encoders 里的一个编码器（读头拿隐藏维度）。</summary>
    public class EncoderInfo
    {
        public string Path = "";
        public string Name = "";
        public int Hidden;
        public bool Is32B;
    }

    public static class PlatoKey
    {
        /// <summary>H3 的 32B 文本编码器隐藏维度（qwen3vl-32b = 5120）。</summary>
        public const int H3TargetHiddenDefault = 5120;

        static readonly Dictionary<string, int> hiddenCache = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, bool> visionCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        // ---------------- safetensors 头 ----------------

        /// <summary>读 safetensors 头（前 8 字节是小端头长度，后面是 JSON）。失败时 Header.Error 有原因。</summary>
        public static StHeader ReadStHeader(string path)
        {
            StHeader h = new StHeader();
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) { h.Error = "文件不存在"; return h; }
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    byte[] len = new byte[8];
                    if (fs.Read(len, 0, 8) < 8) { h.Error = "文件太小，不是 safetensors"; return h; }
                    ulong n = 0;
                    for (int i = 7; i >= 0; i--) n = (n << 8) | len[i];
                    if (n < 2 || n > 512UL * 1024 * 1024) { h.Error = "头长度异常（" + n + " 字节）"; return h; }
                    if ((long)n > fs.Length - 8) { h.Error = "头被截断（文件 " + fs.Length + " 字节）"; return h; }
                    byte[] buf = new byte[(int)n];
                    int got = 0;
                    while (got < buf.Length)
                    {
                        int k = fs.Read(buf, got, buf.Length - got);
                        if (k <= 0) break;
                        got += k;
                    }
                    if (got < buf.Length) { h.Error = "头读不全"; return h; }
                    h.HeaderBytes = 8 + (long)n;
                    string json = Encoding.UTF8.GetString(buf).TrimEnd('\0', ' ');
                    Dictionary<string, object> root = Core.ParseJson(json);
                    if (root == null) { h.Error = "头不是合法 JSON"; return h; }
                    foreach (KeyValuePair<string, object> kv in root)
                    {
                        Dictionary<string, object> val = kv.Value as Dictionary<string, object>;
                        if (val == null) continue;
                        if (kv.Key == "__metadata__")
                        {
                            foreach (KeyValuePair<string, object> m in val)
                                h.Meta[m.Key] = m.Value == null ? "" : m.Value.ToString();
                            continue;
                        }
                        StTensor t = new StTensor();
                        t.Name = kv.Key;
                        t.Dtype = Core.GetStr(val, "dtype");
                        t.Shape = ShapeOf(val);
                        object arr;
                        if (val.TryGetValue("data_offsets", out arr))
                        {
                            long[] oo = ToLongArray(arr);
                            if (oo.Length == 2)
                            {
                                t.Offset = oo[0];
                                t.Bytes = oo[1] - t.Offset;
                            }
                        }
                        h.Tensors[kv.Key] = t;
                    }
                }
            }
            catch (Exception ex) { h.Error = ex.Message; }
            return h;
        }

        static long[] ShapeOf(Dictionary<string, object> val)
        {
            object o;
            if (!val.TryGetValue("shape", out o)) return new long[0];
            return ToLongArray(o);
        }

        /// <summary>JavaScriptSerializer 把 JSON 数组读成 ArrayList，别只认 object[]。</summary>
        public static long[] ToLongArray(object o)
        {
            System.Collections.IEnumerable en = o as System.Collections.IEnumerable;
            if (en == null || o is string) return new long[0];
            List<long> list = new List<long>();
            foreach (object x in en) list.Add(ToLong(x));
            return list.ToArray();
        }

        public static long ToLong(object o)
        {
            if (o == null) return 0;
            if (o is long) return (long)o;
            if (o is int) return (int)o;
            if (o is double) return (long)(double)o;
            if (o is decimal) return (long)(decimal)o;
            long v;
            if (long.TryParse(o.ToString(), out v)) return v;
            return 0;
        }

        static bool IsFloat(string dtype)
        {
            string d = (dtype ?? "").ToUpperInvariant();
            return d == "F32" || d == "F16" || d == "BF16" || d == "F64";
        }

        // ---------------- 编码器 ----------------

        /// <summary>读编码器文件的隐藏维度（embed_tokens.weight 的第二维）。读不到返回 0。</summary>
        public static int EncoderHidden(string path)
        {
            if (string.IsNullOrEmpty(path)) return 0;
            string key = "";
            try { key = Path.GetFullPath(path).ToLowerInvariant() + "|" + new FileInfo(path).Length; }
            catch { return 0; }
            int cached;
            if (hiddenCache.TryGetValue(key, out cached)) return cached;
            StHeader h = ReadStHeader(path);
            int dim = 0;
            if (h.Ok)
            {
                foreach (StTensor t in h.Tensors.Values)
                {
                    if (t.Shape == null || t.Shape.Length != 2) continue;
                    if (t.Name.ToLowerInvariant().EndsWith("embed_tokens.weight"))
                    {
                        dim = (int)t.Shape[1];
                        break;
                    }
                }
            }
            hiddenCache[key] = dim;
            return dim;
        }

        /// <summary>H3 的目标隐藏维度：本地有 32B 编码器就从它读，否则用 5120。</summary>
        public static int H3TargetHidden(string modelsDir)
        {
            try
            {
                string dir = Path.Combine(modelsDir == null ? "" : modelsDir, "text_encoders");
                if (Directory.Exists(dir))
                {
                    string best = "";
                    long bestLen = -1;
                    foreach (string f in Directory.GetFiles(dir, "*.safetensors"))
                    {
                        string n = Path.GetFileName(f).ToLowerInvariant();
                        if (n.IndexOf("32b") < 0) continue;
                        long len = 0;
                        try { len = new FileInfo(f).Length; } catch { }
                        if (len > bestLen) { best = f; bestLen = len; }
                    }
                    if (best.Length > 0)
                    {
                        int h = EncoderHidden(best);
                        if (h > 0) return h;
                    }
                }
            }
            catch { }
            return H3TargetHiddenDefault;
        }

        /// <summary>列出 models\text_encoders 下的编码器（带隐藏维度）。</summary>
        public static List<EncoderInfo> ListEncoders(string modelsDir)
        {
            List<EncoderInfo> list = new List<EncoderInfo>();
            try
            {
                string dir = Path.Combine(modelsDir == null ? "" : modelsDir, "text_encoders");
                if (!Directory.Exists(dir)) return list;
                List<string> files = new List<string>(Directory.GetFiles(dir, "*.safetensors"));
                files.Sort(StringComparer.OrdinalIgnoreCase);
                foreach (string f in files)
                {
                    EncoderInfo e = new EncoderInfo();
                    e.Path = f;
                    e.Name = Path.GetFileNameWithoutExtension(f);
                    e.Hidden = EncoderHidden(f);
                    e.Is32B = e.Name.ToLowerInvariant().IndexOf("32b") >= 0;
                    list.Add(e);
                }
            }
            catch { }
            return list;
        }

        /// <summary>把编码器名字按维度筛出来（配对用）。优先 tela 能用（embed 浮点 + 视觉塔）的。</summary>
        public static List<EncoderInfo> MatchingEncoders(List<EncoderInfo> all, int sourceDim)
        {
            List<EncoderInfo> hit = new List<EncoderInfo>();
            if (all == null) return hit;
            List<EncoderInfo> vl = new List<EncoderInfo>();
            List<EncoderInfo> usable = new List<EncoderInfo>();
            foreach (EncoderInfo e in all)
            {
                if (e.Is32B || e.Hidden <= 0 || e.Hidden != sourceDim) continue;
                hit.Add(e);
                if (IsH3EncoderName(e.Name)) vl.Add(e);
                if (EmbedProblem(e.Path).Length == 0 && HasVisionTower(e.Path)) usable.Add(e);
            }
            // tela 只收 embed 浮点的编码器；带参考图还要视觉塔。I8 embed 的同维度 4B/8B 不能排前面。
            if (usable.Count > 0) return usable;
            return vl.Count > 0 ? vl : hit;
        }

        /// <summary>名字像 H3 的小编码器（qwen3vl-2b/4b/8b）。</summary>
        public static bool IsH3EncoderName(string name)
        {
            return (name ?? "").ToLowerInvariant().IndexOf("qwen3vl") >= 0;
        }

        /// <summary>编码器 embed_tokens.weight 的 dtype（读不到返回空串）。</summary>
        public static string EmbedDtype(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "";
            StHeader h = ReadStHeader(path);
            if (!h.Ok) return "";
            foreach (StTensor t in h.Tensors.Values)
            {
                if (!t.Name.ToLowerInvariant().EndsWith("embed_tokens.weight")) continue;
                return (t.Dtype ?? "").ToUpperInvariant();
            }
            return "";
        }

        /// <summary>
        /// tela 只收 embed_tokens 为浮点的编码器（官方 BF16 或 tela 自己的 W4A8/NVFP4）。
        /// ComfyUI 把 embed_tokens 也按 convrot-256 INT8 量化的文件会在 serve 启动时被拒：
        /// "embed_tokens uses unsupported ComfyUI convrot-256 int8 rotation"。
        /// </summary>
        public static string EmbedProblem(string path)
        {
            string d = EmbedDtype(path);
            if (d.Length == 0) return "";
            bool ok = d == "BF16" || d == "F16" || d == "F32" || d == "F64";
            if (ok) return "";
            return "文本编码器 " + Path.GetFileName(path) + " 的 embed_tokens 是 " + d
                + "（ComfyUI 的 convrot-256 量化），tela 不收。\r\n\r\n"
                + "引擎会报：embed_tokens uses unsupported ComfyUI convrot-256 int8 rotation。\r\n\r\n"
                + "两个办法：\r\n① 换官方 BF16 的 qwen3vl_4b_bf16.safetensors（约 8.9 GB，配 4B 的 Plato Key）；\r\n"
                + "② 或者用默认 32B 编码器（隐藏维本来就是 5120，Plato Key 选「不用」）。";
        }

        /// <summary>
        /// 这个编码器带不带视觉塔（Qwen3-VL 的 visual.* 张量）。
        /// 纯文本的 qwen_3_4b 隐藏维度也是 2560，光看维度会配错，带参考图时引擎会报
        /// "vision inputs provided but vision tower is not loaded"。
        /// </summary>
        public static bool HasVisionTower(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string key = "";
            try { key = Path.GetFullPath(path).ToLowerInvariant() + "|vt|" + new FileInfo(path).Length; }
            catch { return false; }
            bool cached;
            if (visionCache.TryGetValue(key, out cached)) return cached;
            StHeader h = ReadStHeader(path);
            bool found = false;
            if (h.Ok)
            {
                foreach (StTensor t in h.Tensors.Values)
                {
                    string n = t.Name.ToLowerInvariant();
                    if (n.IndexOf("visual.") >= 0 || n.IndexOf("vision_tower") >= 0
                        || n.IndexOf("vision_model") >= 0)
                    { found = true; break; }
                }
            }
            visionCache[key] = found;
            return found;
        }

        /// <summary>带参考素材时，编码器和 key 的视觉能力够不够。返回空串 = 没问题。</summary>
        public static string VisionProblem(string encoderPath, string keyPath)
        {
            if (string.IsNullOrEmpty(encoderPath) || string.IsNullOrEmpty(keyPath)) return "";
            List<string> lines = new List<string>();
            if (!HasVisionTower(encoderPath))
                lines.Add("· 编码器 " + Path.GetFileName(encoderPath)
                    + " 没有视觉塔（不是 Qwen3-VL 系）—— 带参考图/视频时引擎会报 "
                    + "vision inputs provided but vision tower is not loaded");
            PlatoKeyProbe p = Probe(keyPath);
            if (p.Ok && !p.HasVision)
                lines.Add("· key " + Path.GetFileName(keyPath) + " 没有 vision 张量，参考图的视觉特征投影不了");
            if (lines.Count == 0) return "";
            StringBuilder sb = new StringBuilder();
            sb.Append("这次的参考素材用不了这个组合：\r\n\r\n");
            foreach (string l in lines) sb.Append(l + "\r\n");
            sb.Append("\r\n两个办法：\r\n① 换成带视觉塔、embed 为浮点的编码器（qwen3vl_4b_bf16、8B 官方 BF16 或默认 32B），");
            sb.Append("key 也要用同名配套的；\r\n② 或者这次不带参考图/视频（纯文本提示词），");
            sb.Append("纯文本用现在的编码器没关系。");
            return sb.ToString();
        }

        /// <summary>
        /// 结合本机编码器的最终结论：可用 / 缺编码器 / 目标维度不对 / 有问题。
        /// usable 为 true 才值得让用户点「用它」。
        /// </summary>
        public static string PairVerdict(PlatoKeyProbe p, List<EncoderInfo> encoders, int targetHidden, out bool usable)
        {
            usable = false;
            if (p == null) return "—";
            if (!p.Ok) return "有问题";
            if (targetHidden > 0 && p.TargetDim > 0 && p.TargetDim != targetHidden) return "目标维度不对";
            if (MatchingEncoders(encoders, p.SourceDim).Count == 0) return "缺 " + p.SourceDim + " 维编码器";
            usable = true;
            return p.Warnings.Count > 0 ? "可用（有提醒）" : "可用";
        }

        // ---------------- Plato Key 自检 ----------------

        /// <summary>读头部并检查 schema/形状/dtype。不看编码器，纯文件级。</summary>
        public static PlatoKeyProbe Probe(string path)
        {
            PlatoKeyProbe p = new PlatoKeyProbe();
            p.Path = path == null ? "" : path;
            p.FileName = Path.GetFileName(p.Path);
            try { if (File.Exists(p.Path)) p.SizeBytes = new FileInfo(p.Path).Length; } catch { }

            StHeader h = ReadStHeader(p.Path);
            p.HeaderError = h.Error;
            p.HeaderBytes = h.HeaderBytes;
            p.TensorCount = h.Tensors.Count;
            if (!h.Ok)
            {
                p.Errors.Add("读不了文件头：" + h.Error);
                return p;
            }

            // __metadata__ 里如果带 plato 相关的 JSON，引擎会去解析；解不开就拒
            string mj = MetaValue(h.Meta, "plato_key", "plato.key", "plato");
            if (mj.Length > 0)
            {
                Dictionary<string, object> m = Core.ParseJson(mj);
                if (m == null)
                    p.Errors.Add("__metadata__ 里的 plato_key 不是合法 JSON（引擎会报 invalid PlatoKey metadata）");
                else
                {
                    object v;
                    if (m.TryGetValue("version", out v) && v != null) p.Version = v.ToString();
                }
            }
            if (h.Meta.Count > 0)
            {
                StringBuilder sb = new StringBuilder();
                int shown = 0;
                foreach (KeyValuePair<string, string> kv in h.Meta)
                {
                    if (shown >= 6) { sb.Append("…"); break; }
                    if (shown > 0) sb.Append("；");
                    sb.Append(kv.Key + "=" + Shorten(kv.Value, 60));
                    shown++;
                }
                p.MetaText = sb.ToString();
            }

            // 主 schema
            bool hasW = h.Tensors.ContainsKey("weight"), hasX = h.Tensors.ContainsKey("mu_x"), hasY = h.Tensors.ContainsKey("mu_y");
            bool hasR = h.Tensors.ContainsKey("R"), hasD = h.Tensors.ContainsKey("donor_mean"), hasT = h.Tensors.ContainsKey("target_mean");
            string wname = "", xname = "", yname = "";
            if (hasW && hasX && hasY) { p.Schema = "weight / mu_x / mu_y"; wname = "weight"; xname = "mu_x"; yname = "mu_y"; }
            else if (hasR && hasD && hasT) { p.Schema = "R / donor_mean / target_mean"; wname = "R"; xname = "donor_mean"; yname = "target_mean"; }
            else
            {
                List<string> have = new List<string>();
                if (hasW) have.Add("weight");
                if (hasX) have.Add("mu_x");
                if (hasY) have.Add("mu_y");
                if (hasR) have.Add("R");
                if (hasD) have.Add("donor_mean");
                if (hasT) have.Add("target_mean");
                p.Errors.Add("没有 weight+mu_x+mu_y，也没有 R+donor_mean+target_mean"
                    + (have.Count > 0 ? "（只找到 " + string.Join("、", have.ToArray()) + "）" : "")
                    + "：这不是 tela 的 Plato Key 文件（引擎会报 unsupported PlatoKey schema）");
            }

            if (p.Schema.Length > 0)
            {
                StTensor w = h.Tensors[wname], mx = h.Tensors[xname], my = h.Tensors[yname];
                p.WeightName = wname;
                p.WeightDtype = w.Dtype;
                p.WeightShapeText = w.ShapeText;

                if (w.Shape.Length != 2)
                    p.Errors.Add(wname + " 必须是 2 维，实际 " + w.Shape.Length + " 维 " + w.ShapeText);
                else if (!IsFloat(w.Dtype))
                    p.Errors.Add(wname + " 必须是浮点（F32/F16/BF16），实际 " + w.Dtype);

                if (mx.Shape.Length != 1) p.Errors.Add(xname + " 必须是 1 维，实际 " + mx.ShapeText);
                if (my.Shape.Length != 1) p.Errors.Add(yname + " 必须是 1 维，实际 " + my.ShapeText);
                if (!IsFloat(mx.Dtype) || !IsFloat(my.Dtype))
                    p.Errors.Add(xname + " / " + yname + " 必须是浮点");

                if (mx.Shape.Length >= 1) p.SourceDim = (int)mx.Shape[0];
                if (my.Shape.Length >= 1) p.TargetDim = (int)my.Shape[0];

                if (w.Shape.Length == 2 && p.SourceDim > 0 && p.TargetDim > 0)
                {
                    // 官方 key（qwen3vl_*_to_h3_32b_ridge）的 weight 是 [目标×来源]，例如 4B 是 [5120, 2560]。
                    // 引擎实测按这个方向读。
                    if (w.Shape[0] == p.TargetDim && w.Shape[1] == p.SourceDim) { }
                    else if (w.Shape[0] == p.SourceDim && w.Shape[1] == p.TargetDim)
                        p.Warnings.Add(wname + " 是 [来源×目标]，tela 按 [目标×来源] 读（官方 key 是 [目标×来源]）；"
                            + "维度能对上就先试，报 dim 不符就用官方脚本重标");
                    else
                        p.Errors.Add(wname + " 的形状 " + w.ShapeText + " 和 " + xname + "(" + p.SourceDim
                            + ")、" + yname + "(" + p.TargetDim + ") 对不上");
                }
            }

            // 可选张量
            StTensor t2;
            if (h.Tensors.TryGetValue("scale", out t2))
            {
                p.HasScale = true;
                bool one = t2.Shape.Length == 0 || (t2.Shape.Length == 1 && t2.Shape[0] == 1);
                if (!one) p.Errors.Add("标量 scale 必须只有 1 个元素，实际 " + t2.ShapeText);
                if (!IsFloat(t2.Dtype)) p.Errors.Add("标量 scale 必须是浮点，实际 " + t2.Dtype);
            }
            if (h.Tensors.TryGetValue("token0_sink", out t2))
            {
                p.HasSink = true;
                if (!IsFloat(t2.Dtype)) p.Errors.Add("token0_sink 必须是浮点，实际 " + t2.Dtype);
            }

            bool vw = h.Tensors.ContainsKey("weight_vision") && h.Tensors.ContainsKey("mu_x_vision") && h.Tensors.ContainsKey("mu_y_vision");
            bool vr = h.Tensors.ContainsKey("vision_R") && h.Tensors.ContainsKey("vision_donor_mean") && h.Tensors.ContainsKey("vision_target_mean");
            p.HasVision = vw || vr;
            if (!p.HasVision && p.Schema.Length > 0)
            {
                List<string> vHave = new List<string>();
                string[] vNames = { "weight_vision", "mu_x_vision", "mu_y_vision", "vision_R", "vision_donor_mean", "vision_target_mean" };
                foreach (string s in vNames) if (h.Tensors.ContainsKey(s)) vHave.Add(s);
                if (vHave.Count > 0)
                    p.Errors.Add("vision 张量不完整（有 " + string.Join("、", vHave.ToArray())
                        + "）；要三件套 weight_vision+mu_x_vision+mu_y_vision 或 vision_R+vision_donor_mean+vision_target_mean");
                else
                    p.Warnings.Add("没有 vision 张量：参考图/视频的视觉特征投影不了，纯文本提示词不受影响");
            }

            // 展示用
            string[] shown2 = { "weight", "mu_x", "mu_y", "R", "donor_mean", "target_mean", "scale",
                                "token0_sink", "weight_vision", "mu_x_vision", "mu_y_vision",
                                "vision_R", "vision_donor_mean", "vision_target_mean", "vision_scale" };
            int listed = 0;
            foreach (string key in shown2)
            {
                StTensor t;
                if (h.Tensors.TryGetValue(key, out t))
                {
                    p.TensorLines.Add(PadRight(key, 18) + PadRight(t.Dtype, 6) + t.ShapeText);
                    listed++;
                }
            }
            if (h.Tensors.Count > listed)
                p.TensorLines.Add("（另有 " + (h.Tensors.Count - listed) + " 个张量）");

            return p;
        }

        static string MetaValue(Dictionary<string, string> meta, params string[] keys)
        {
            foreach (string k in keys)
            {
                string v;
                if (meta.TryGetValue(k, out v) && !string.IsNullOrEmpty(v)) return v;
            }
            return "";
        }

        // ---------------- 配对检查（开跑前用） ----------------

        /// <summary>
        /// 小编码器 + Plato Key 能不能配套用。返回空串 = 没问题；否则是给用户看的整段说明。
        /// 对应引擎在 plato_key.cpp 里的两条硬校验：来源维度 == 编码器隐藏维度、目标维度 == 32B 隐藏维度。
        /// </summary>
        public static string CheckPair(string modelsDir, string encoderPath, string keyPath)
        {
            if (string.IsNullOrEmpty(keyPath)) return "";
            if (string.IsNullOrEmpty(encoderPath))
                return "Plato Key 必须配一个小编码器一起用（高级选项页的「文本编码器」）。\r\n\r\n"
                     + "Key 只负责把小编码器的隐藏态投影到 32B 的空间，没有小编码器它没有可投影的对象。";
            if (!File.Exists(encoderPath)) return "小编码器文件不存在：" + encoderPath;
            if (!File.Exists(keyPath)) return "Plato Key 文件不存在：" + keyPath;

            PlatoKeyProbe p = Probe(keyPath);
            if (!p.Ok)
            {
                StringBuilder sb = new StringBuilder();
                sb.Append("Plato Key 检查没过：" + Path.GetFileName(keyPath) + "\r\n\r\n");
                for (int i = 0; i < p.Errors.Count && i < 4; i++) sb.Append("· " + p.Errors[i] + "\r\n");
                sb.Append("\r\n在「高级选项 → Plato Key → 管理…」里能看到张量清单和完整原因。");
                return sb.ToString();
            }

            int enc = EncoderHidden(encoderPath);
            if (enc > 0 && p.SourceDim > 0 && enc != p.SourceDim)
                return "Plato Key 和小编码器不配对：\r\n\r\n"
                    + "· " + Path.GetFileName(keyPath) + " 的来源维度 " + p.SourceDim + "\r\n"
                    + "· " + Path.GetFileName(encoderPath) + " 的隐藏维度 " + enc + "\r\n\r\n"
                    + "换一个和这个编码器配套的 key（同一套标定出来的），否则引擎会报 source hidden dim 不符。";

            int target = H3TargetHidden(modelsDir);
            if (target > 0 && p.TargetDim > 0 && target != p.TargetDim)
                return "Plato Key 的目标维度不对：\r\n\r\n"
                    + "· key 的目标维度 " + p.TargetDim + "\r\n"
                    + "· H3 的 32B 文本编码器隐藏维度 " + target + "\r\n\r\n"
                    + "这个 key 不是给 H3 标定的（大概是别的模型的），引擎会拒。";

            return "";
        }

        /// <summary>给日志用的一句话摘要。</summary>
        public static string Describe(PlatoKeyProbe p)
        {
            if (p == null) return "";
            return Path.GetFileName(p.Path) + "（" + (p.Schema.Length > 0 ? p.Schema : "未知写法")
                + "，" + p.DimText + (p.HasVision ? "，带 vision" : "，无 vision") + "）";
        }

        static string PadRight(string s, int w)
        {
            if (s == null) s = "";
            if (s.Length >= w) return s + " ";
            return s + new string(' ', w - s.Length);
        }

        public static string Shorten(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.Length <= max) return s;
            return s.Substring(0, max) + "…";
        }
    }
}
