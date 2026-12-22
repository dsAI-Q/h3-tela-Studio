// PresetStore.cs - 参数预设存取、ComfyUI 工作流导入、成片元数据回读
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace TelaStudio
{
    /// <summary>
    /// 参数预设 / ComfyUI API 工作流 / 成片内嵌元数据的纯逻辑存取。
    /// 不碰界面、不启动引擎，方便 GUI 复用，也方便单独编译自检。
    /// </summary>
    public static class PresetStore
    {
        public const string Schema = "tela-studio-preset-v1";

        const int MaxJsonLength = 64 * 1024 * 1024;
        const long MaxPngScan = 64L * 1024 * 1024;
        const ulong MaxSafetensorsHeader = 16UL * 1024 * 1024;

        // 引擎认的采样器名（顺序与需求一致）；认不出的不猜，映射成空串
        static readonly string[] SamplerNames = new string[]
        {
            "lcm", "euler", "piflow", "res_multistep", "res_2s", "er_sde",
            "euler_ancestral", "dpmpp_2m", "dpmpp_2m_sde", "dpmpp_3m_sde"
        };

        static readonly string[] TextKeys = new string[]
        {
            "text", "text_g", "text_l", "prompt", "positive_prompt", "negative_prompt", "wildcard_text", "string"
        };

        static readonly string[] ScalarCandidateKeys = new string[]
        {
            "value", "int", "integer", "float", "double", "number", "seed", "noise_seed",
            "sampler_name", "width", "height", "length", "frames", "num_frames",
            "steps", "cfg", "ckpt_name", "unet_name", "model_name", "text", "string"
        };

        static JavaScriptSerializer NewJson()
        {
            return new JavaScriptSerializer { MaxJsonLength = MaxJsonLength };
        }

        // ================= 1. 预设存取 =================

        /// <summary>
        /// 保存预设为 {"schema":"tela-studio-preset-v1","fields":{...}}（UTF-8 无 BOM）。
        /// 先写同目录临时文件再原子替换：写到一半失败时原文件不受损，临时文件也会清掉。
        /// </summary>
        public static bool Save(string path, IDictionary<string, object> fields, out string err)
        {
            err = "";
            string full = null, tmp = null;
            try
            {
                if (string.IsNullOrEmpty(path) || path.Trim().Length == 0)
                {
                    err = "预设保存路径为空";
                    return false;
                }
                full = Path.GetFullPath(path);

                // 复制一份再序列化：任意 IDictionary 实现都统一成 Dictionary，顺便挡住 null 键
                Dictionary<string, object> copy = new Dictionary<string, object>(StringComparer.Ordinal);
                if (fields != null)
                {
                    foreach (KeyValuePair<string, object> kv in fields)
                    {
                        if (kv.Key == null) { err = "预设字段名不能为空"; return false; }
                        copy[kv.Key] = kv.Value;
                    }
                }

                Dictionary<string, object> payload = new Dictionary<string, object>(StringComparer.Ordinal);
                payload["schema"] = Schema;
                payload["fields"] = copy;

                string json;
                try { json = NewJson().Serialize(payload); }
                catch (Exception ex) { err = "预设序列化失败：" + ex.Message; return false; }

                string dir = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

                tmp = full + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllText(tmp, json, new UTF8Encoding(false));

                // 目标存在走 File.Replace（同卷原子替换）；不存在才 File.Move。
                // 受限环境/部分文件系统上 Replace 会报「路径的形式不合法」，退回「复制覆盖 + 删临时文件」。
                if (File.Exists(full))
                {
                    try { File.Replace(tmp, full, null); }
                    catch
                    {
                        File.Copy(tmp, full, true);
                        File.Delete(tmp);
                    }
                }
                else File.Move(tmp, full);
                tmp = null;
                return true;
            }
            catch (Exception ex)
            {
                err = "保存预设失败：" + ex.Message;
                return false;
            }
            finally
            {
                if (tmp != null)
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }
        }

        /// <summary>
        /// 读取预设并校验 schema。读不到、坏 JSON、schema 不匹配都返回 null + 中文原因。
        /// </summary>
        public static Dictionary<string, object> Load(string path, out string err)
        {
            err = "";
            try
            {
                if (string.IsNullOrEmpty(path) || path.Trim().Length == 0)
                {
                    err = "预设读取路径为空";
                    return null;
                }
                if (!File.Exists(path))
                {
                    err = "预设文件不存在：" + path;
                    return null;
                }

                string text;
                try { text = File.ReadAllText(path, Encoding.UTF8); }
                catch (Exception ex) { err = "读取预设文件失败：" + ex.Message; return null; }

                string perr;
                Dictionary<string, object> root = ParseJsonObject(text, "预设文件", out perr);
                if (root == null) { err = perr; return null; }

                object schObj;
                if (!root.TryGetValue("schema", out schObj) || schObj == null)
                {
                    err = "预设缺少 schema 字段（期望 " + Schema + "）";
                    return null;
                }
                string schema = schObj as string;
                if (schema != Schema)
                {
                    err = "预设 schema 不匹配：期望 " + Schema + "，实际 " + Convert.ToString(schObj, CultureInfo.InvariantCulture);
                    return null;
                }

                object fieldsObj;
                if (!root.TryGetValue("fields", out fieldsObj))
                {
                    err = "预设缺少 fields 对象";
                    return null;
                }
                Dictionary<string, object> fields = fieldsObj as Dictionary<string, object>;
                if (fields == null)
                {
                    err = "预设的 fields 不是 JSON 对象";
                    return null;
                }
                return fields;
            }
            catch (Exception ex)
            {
                err = "读取预设失败：" + ex.Message;
                return null;
            }
        }

        // ================= 2. ComfyUI 工作流导入 =================

        sealed class CNode
        {
            public string Id = "";
            public string ClassType = "";
            public string ClassKey = "";
            public Dictionary<string, object> Inputs = new Dictionary<string, object>();
            public int Mode;
            public bool Disabled;
        }

        /// <summary>
        /// 解析 ComfyUI API 格式工作流（顶层 节点ID -> {class_type, inputs, mode?}），尽力提取参数。
        /// 被绕过/禁用的节点（mode 2/4、LoRA strength == 0）不读取；采样器名只认引擎集合，认不出就留空串；
        /// 畸形输入一律返回 null + 中文原因，不抛异常。
        /// </summary>
        public static Dictionary<string, object> FromComfyJson(string json, out string err)
        {
            err = "";
            try
            {
                string text = json == null ? "" : json.Trim('\uFEFF', '\0', ' ', '\t', '\r', '\n');
                if (text.Length == 0)
                {
                    err = "ComfyUI 工作流为空";
                    return null;
                }

                object raw;
                try { raw = NewJson().DeserializeObject(text); }
                catch (Exception ex) { err = "ComfyUI 工作流不是合法 JSON：" + ex.Message; return null; }

                Dictionary<string, object> root = raw as Dictionary<string, object>;
                if (root == null)
                {
                    err = "不是 ComfyUI API 格式工作流：顶层必须是 JSON 对象";
                    return null;
                }

                Dictionary<string, CNode> nodes = new Dictionary<string, CNode>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, object> kv in root)
                {
                    Dictionary<string, object> nd = kv.Value as Dictionary<string, object>;
                    if (nd == null) continue;
                    object ctObj;
                    if (!nd.TryGetValue("class_type", out ctObj)) continue;
                    string ct = ctObj as string;
                    if (string.IsNullOrEmpty(ct)) continue;

                    CNode n = new CNode();
                    n.Id = kv.Key ?? "";
                    n.ClassType = ct;
                    n.ClassKey = NormalizeClassKey(ct);
                    object inpObj;
                    Dictionary<string, object> inputs = nd.TryGetValue("inputs", out inpObj) ? inpObj as Dictionary<string, object> : null;
                    n.Inputs = inputs ?? new Dictionary<string, object>();
                    int mode;
                    object modeObj;
                    if (nd.TryGetValue("mode", out modeObj) && TryToInt(modeObj, out mode)) n.Mode = mode;
                    n.Disabled = IsDisabledNode(n);
                    nodes[n.Id] = n;
                }
                if (nodes.Count == 0)
                {
                    err = "不是 ComfyUI API 格式工作流：顶层没有带 class_type 的节点";
                    return null;
                }

                List<CNode> ordered = SortedNodes(nodes);

                // 多个采样器时取节点号最小的活动采样器（和 ComfyUI 默认编号顺序一致）
                CNode sampler = null;
                for (int i = 0; i < ordered.Count; i++)
                {
                    if (LooksLikeSampler(ordered[i])) { sampler = ordered[i]; break; }
                }

                Dictionary<string, object> res = new Dictionary<string, object>(StringComparer.Ordinal);

                // ---- 提示词：优先顺着采样器的 positive / negative 链接找 ----
                string prompt = null, promptNeg = null, promptSource = null, negSource = null;
                if (sampler != null)
                {
                    object pv = GetRoleInput(sampler, "positive", nodes);
                    if (pv != null)
                        prompt = ResolvePrompt(pv, nodes, "positive", 0, new HashSet<string>(StringComparer.Ordinal), out promptSource);
                    object nv = GetRoleInput(sampler, "negative", nodes);
                    if (nv != null)
                        promptNeg = ResolvePrompt(nv, nodes, "negative", 0, new HashSet<string>(StringComparer.Ordinal), out negSource);
                }

                // 兜底：工作流没接采样器或链接断了，按节点号顺序找活动的文字节点
                List<CNode> textNodes = new List<CNode>();
                for (int i = 0; i < ordered.Count; i++)
                {
                    if (!ordered[i].Disabled && LooksLikeTextSource(ordered[i])) textNodes.Add(ordered[i]);
                }
                if (!IsUsableText(prompt))
                {
                    prompt = null;
                    promptSource = null;
                    for (int i = 0; i < textNodes.Count; i++)
                    {
                        string src;
                        string t = OwnText(textNodes[i], nodes, out src);
                        if (!IsUsableText(t)) continue;
                        prompt = t;
                        promptSource = src;
                        break;
                    }
                }
                if (!IsUsableText(promptNeg))
                {
                    promptNeg = null;
                    negSource = null;
                    for (int i = 0; i < textNodes.Count; i++)
                    {
                        // 不把正向那一个节点再当成负向
                        if (promptSource != null && textNodes[i].Id == promptSource) continue;
                        string src;
                        string t = OwnText(textNodes[i], nodes, out src);
                        if (!IsUsableText(t)) continue;
                        promptNeg = t;
                        negSource = src;
                        break;
                    }
                }
                if (IsUsableText(prompt)) res["prompt"] = prompt;
                if (IsUsableText(promptNeg)) res["prompt_neg"] = promptNeg;

                // ---- 采样参数 ----
                object stepsObj = null, cfgObj = null, seedObj = null, samplerNameObj = null;
                if (sampler != null)
                {
                    stepsObj = ResolveSamplerSteps(sampler, nodes);
                    cfgObj = ResolveSamplerCfg(sampler, nodes);
                    seedObj = ResolveSamplerSeed(sampler, nodes);
                    samplerNameObj = ResolveSamplerName(sampler, nodes);
                }
                if (stepsObj == null) stepsObj = ScanActiveScalar(ordered, nodes, new string[] { "steps" });
                if (cfgObj == null) cfgObj = ScanActiveScalar(ordered, nodes, new string[] { "cfg" });
                if (seedObj == null) seedObj = ScanActiveScalar(ordered, nodes, new string[] { "seed", "noise_seed" });
                if (samplerNameObj == null) samplerNameObj = ScanActiveScalar(ordered, nodes, new string[] { "sampler_name" });

                if (stepsObj != null)
                {
                    int steps;
                    if (TryToInt(stepsObj, out steps) && steps > 0) res["steps"] = steps;
                }
                if (cfgObj != null)
                {
                    double cfg;
                    if (TryToDouble(cfgObj, out cfg) && cfg >= 0) res["cfg"] = cfg;
                }
                if (seedObj != null)
                {
                    long seed;
                    if (TryToLong(seedObj, out seed)) res["seed"] = seed;
                }
                if (samplerNameObj != null && !(samplerNameObj is bool))
                {
                    string rawName = Convert.ToString(samplerNameObj, CultureInfo.InvariantCulture);
                    if (rawName != null) rawName = rawName.Trim();
                    // 找到了采样器名但引擎不认：明确给空串，让 GUI 知道「没映射上」，而不是当没读到
                    if (!string.IsNullOrEmpty(rawName)) res["sampler"] = MapSampler(rawName);
                }

                // ---- 尺寸 / 帧数：优先顺着采样器的 latent_image 链接找 latent 节点 ----
                int? width = null, height = null, frames = null;
                CNode latent = null;
                if (sampler != null)
                {
                    object lv;
                    if (sampler.Inputs.TryGetValue("latent_image", out lv))
                        latent = ResolveLatentNode(lv, nodes, 0, new HashSet<string>(StringComparer.Ordinal));
                }
                if (latent != null) FillDims(latent, nodes, ref width, ref height, ref frames);
                if (width == null || height == null || frames == null)
                {
                    // pass 0 先挑 EmptyLatent*；pass 1 再看其他带尺寸的 latent 节点
                    for (int pass = 0; pass < 2 && (width == null || height == null || frames == null); pass++)
                    {
                        for (int i = 0; i < ordered.Count; i++)
                        {
                            CNode n = ordered[i];
                            if (n.Disabled || n == latent) continue;
                            if (!IsLatentSource(n, pass == 0)) continue;
                            FillDims(n, nodes, ref width, ref height, ref frames);
                            if (width != null && height != null && frames != null) break;
                        }
                    }
                }
                if (width.HasValue) res["width"] = width.Value;
                if (height.HasValue) res["height"] = height.Value;
                if (frames.HasValue) res["frames"] = frames.Value;

                // ---- 检查点：顺着采样器的 model 链一路往上（跳过 LoRA 名） ----
                string checkpoint = ResolveSamplerCheckpoint(sampler, nodes);
                if (string.IsNullOrEmpty(checkpoint)) checkpoint = ScanCheckpoint(ordered, nodes);
                if (!string.IsNullOrEmpty(checkpoint)) res["checkpoint"] = checkpoint;

                return res;
            }
            catch (Exception ex)
            {
                err = "解析 ComfyUI 工作流失败：" + ex.Message;
                return null;
            }
        }

        static string NormalizeClassKey(string ct)
        {
            if (ct == null) return "";
            string lower = ct.Trim().ToLowerInvariant();
            StringBuilder sb = new StringBuilder(lower.Length);
            for (int i = 0; i < lower.Length; i++)
            {
                char c = lower[i];
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) sb.Append(c);
            }
            return sb.ToString();
        }

        static bool IsDisabledNode(CNode n)
        {
            // ComfyUI：mode 2 = muted（禁用），mode 4 = bypass（绕过）
            if (n.Mode == 2 || n.Mode == 4) return true;
            if (n.ClassKey.Contains("lora"))
            {
                object stObj;
                if (n.Inputs.TryGetValue("strength", out stObj))
                {
                    double st;
                    if (TryToDouble(stObj, out st) && st == 0) return true;
                }
                // LoraLoader 实际用的是 strength_model / strength_clip；都挂 0 也等于没开
                object smObj, scObj;
                double sm = 0, sc = 0;
                bool hasSm = false, hasSc = false, smZero = false, scZero = false;
                if (n.Inputs.TryGetValue("strength_model", out smObj)) { hasSm = true; if (TryToDouble(smObj, out sm) && sm == 0) smZero = true; }
                if (n.Inputs.TryGetValue("strength_clip", out scObj)) { hasSc = true; if (TryToDouble(scObj, out sc) && sc == 0) scZero = true; }
                if (hasSm && hasSc) { if (smZero && scZero) return true; }
                else if (hasSm) { if (smZero) return true; }
                else if (hasSc) { if (scZero) return true; }
            }
            return false;
        }

        static List<CNode> SortedNodes(Dictionary<string, CNode> nodes)
        {
            List<CNode> list = new List<CNode>(nodes.Values);
            list.Sort(delegate(CNode a, CNode b)
            {
                long x, y;
                bool ax = long.TryParse(a.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out x);
                bool bx = long.TryParse(b.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out y);
                if (ax && bx)
                {
                    int c = x.CompareTo(y);
                    if (c != 0) return c;
                }
                else if (ax != bx) return ax ? -1 : 1;
                return string.CompareOrdinal(a.Id, b.Id);
            });
            return list;
        }

        static bool LooksLikeSampler(CNode n)
        {
            if (n == null || n.Disabled) return false;
            string k = n.ClassKey;
            if (k.Contains("select") || k.Contains("scheduler") || k.Contains("guidance") || k.Contains("settings") || k.Contains("guider")) return false;
            bool named = k.Contains("sampler");
            if (named)
            {
                return n.Inputs.ContainsKey("positive") || n.Inputs.ContainsKey("negative") || n.Inputs.ContainsKey("guider")
                    || n.Inputs.ContainsKey("latent_image") || n.Inputs.ContainsKey("steps") || n.Inputs.ContainsKey("cfg")
                    || n.Inputs.ContainsKey("sampler_name") || n.Inputs.ContainsKey("noise_seed") || n.Inputs.ContainsKey("seed");
            }
            // 不按 KSampler 命名的自定义采样器：必须带 latent_image + 采样参数，避免把 guider / 别的节点认成采样器
            return n.Inputs.ContainsKey("latent_image")
                && (n.Inputs.ContainsKey("steps") || n.Inputs.ContainsKey("cfg") || n.Inputs.ContainsKey("noise_seed")
                    || n.Inputs.ContainsKey("seed") || n.Inputs.ContainsKey("sampler_name"));
        }

        static object GetRoleInput(CNode sampler, string role, Dictionary<string, CNode> nodes)
        {
            if (sampler == null) return null;
            object v;
            if (sampler.Inputs.TryGetValue(role, out v)) return v;
            // SamplerCustomAdvanced：positive/negative 挂在 guider 上（BasicGuider 用 conditioning）
            object g;
            if (!sampler.Inputs.TryGetValue("guider", out g)) return null;
            string gid; int slot;
            if (!TryGetLink(g, out gid, out slot)) return null;
            CNode gn;
            if (!nodes.TryGetValue(gid, out gn)) return null;
            if (gn.Inputs.TryGetValue(role, out v)) return v;
            if (role == "positive" && gn.Inputs.TryGetValue("conditioning", out v)) return v;
            return null;
        }

        static bool LooksLikeTextSource(CNode n)
        {
            if (n == null || n.Disabled) return false;
            for (int i = 0; i < TextKeys.Length; i++)
                if (n.Inputs.ContainsKey(TextKeys[i])) return true;
            return false;
        }

        static bool IsUsableText(string s)
        {
            return s != null && s.Trim().Length > 0;
        }

        static string OwnText(CNode n, Dictionary<string, CNode> nodes, out string sourceId)
        {
            sourceId = null;
            if (n == null) return null;
            string firstEmpty = null;
            for (int i = 0; i < TextKeys.Length; i++)
            {
                object tv;
                if (!n.Inputs.TryGetValue(TextKeys[i], out tv)) continue;
                string r = ResolveStringValue(tv, nodes, TextKeys[i], 0, new HashSet<string>(StringComparer.Ordinal));
                if (r == null) continue;
                if (r.Trim().Length > 0) { sourceId = n.Id; return r; }
                if (firstEmpty == null) firstEmpty = r;
            }
            if (firstEmpty != null) sourceId = n.Id;
            return firstEmpty;
        }

        /// <summary>
        /// 顺着 positive/negative 链接找文字来源。sourceId 是真正带文字的那个节点号，
        /// 方便兜底找 prompt_neg 时避开同一个节点。
        /// </summary>
        static string ResolvePrompt(object value, Dictionary<string, CNode> nodes, string hintKey, int depth, HashSet<string> seen, out string sourceId)
        {
            sourceId = null;
            if (value == null || depth > 32) return null;
            string lit = value as string;
            if (lit != null) return lit;
            string linkId; int slot;
            if (!TryGetLink(value, out linkId, out slot)) return null;
            CNode n;
            if (!nodes.TryGetValue(linkId, out n)) return null;
            if (seen.Contains(n.Id)) return null;
            seen.Add(n.Id);

            if (n.Disabled)
            {
                // 绕过/禁用的节点不读它自己的文字，只沿链接输入穿透（ComfyUI bypass 语义）
                object pt;
                if (!string.IsNullOrEmpty(hintKey) && n.Inputs.TryGetValue(hintKey, out pt))
                {
                    string src;
                    string r = ResolvePrompt(pt, nodes, hintKey, depth + 1, seen, out src);
                    if (r != null) { sourceId = src; return r; }
                }
                string[] passKeys = { "conditioning", "positive", "negative", "conditioning_1", "conditioning_2", "conditioning_to", "conditioning_from", "text", "value", "string", "latent_image", "samples", "latent", "noise", "guider", "sampler", "sigmas" };
                for (int i = 0; i < passKeys.Length; i++)
                {
                    object pv;
                    if (!n.Inputs.TryGetValue(passKeys[i], out pv)) continue;
                    if (!IsLink(pv)) continue;
                    string src;
                    string r = ResolvePrompt(pv, nodes, passKeys[i], depth + 1, seen, out src);
                    if (r != null) { sourceId = src; return r; }
                }
                return null;
            }

            // 文字节点：先读自身文字输入；有文字字段但解析不到就停，别顺着 clip/model 乱找文件名
            bool hadTextKey = false;
            for (int i = 0; i < TextKeys.Length; i++)
            {
                object tv;
                if (!n.Inputs.TryGetValue(TextKeys[i], out tv)) continue;
                hadTextKey = true;
                string r = ResolveStringValue(tv, nodes, TextKeys[i], 0, new HashSet<string>(StringComparer.Ordinal));
                if (r != null) { sourceId = n.Id; return r; }
            }
            if (hadTextKey) return null;

            // 中间节点（ConditioningCombine / FluxGuidance / ControlNetApply / BasicGuider 等）
            if (!string.IsNullOrEmpty(hintKey))
            {
                object hv;
                if (n.Inputs.TryGetValue(hintKey, out hv) && IsLink(hv))
                {
                    string src;
                    string r = ResolvePrompt(hv, nodes, hintKey, depth + 1, seen, out src);
                    if (r != null) { sourceId = src; return r; }
                }
            }
            string[] priority = { "positive", "negative", "conditioning", "conditioning_1", "conditioning_2", "conditioning_to", "conditioning_from", "value" };
            for (int i = 0; i < priority.Length; i++)
            {
                object lv;
                if (!n.Inputs.TryGetValue(priority[i], out lv)) continue;
                if (!IsLink(lv)) continue;
                string src;
                string r = ResolvePrompt(lv, nodes, priority[i], depth + 1, seen, out src);
                if (r != null) { sourceId = src; return r; }
            }
            foreach (KeyValuePair<string, object> kv in n.Inputs)
            {
                if (!IsLink(kv.Value)) continue;
                string lk = (kv.Key ?? "").ToLowerInvariant();
                if (lk == "model" || lk == "clip" || lk == "vae" || lk == "image" || lk == "control_net" || lk == "latent_image" || lk == "samples" || lk == "latent") continue;
                string src;
                string r = ResolvePrompt(kv.Value, nodes, kv.Key, depth + 1, seen, out src);
                if (r != null) { sourceId = src; return r; }
            }
            return null;
        }

        /// <summary>顺着链接找字符串字面量（文本可以由 PrimitiveNode / String 节点喂进来）。</summary>
        static string ResolveStringValue(object value, Dictionary<string, CNode> nodes, string hintKey, int depth, HashSet<string> seen)
        {
            if (value == null || depth > 32) return null;
            string lit = value as string;
            if (lit != null) return lit;
            string linkId; int slot;
            if (!TryGetLink(value, out linkId, out slot)) return null;
            CNode n;
            if (!nodes.TryGetValue(linkId, out n)) return null;
            string visitKey = "str|" + n.Id;
            if (seen.Contains(visitKey)) return null;
            seen.Add(visitKey);

            if (n.Disabled)
            {
                object pt;
                if (!string.IsNullOrEmpty(hintKey) && n.Inputs.TryGetValue(hintKey, out pt) && IsLink(pt))
                {
                    string r = ResolveStringValue(pt, nodes, hintKey, depth + 1, seen);
                    if (r != null) return r;
                }
                foreach (KeyValuePair<string, object> kv in n.Inputs)
                {
                    if (!IsLink(kv.Value)) continue;
                    string r = ResolveStringValue(kv.Value, nodes, kv.Key, depth + 1, seen);
                    if (r != null) return r;
                }
                return null;
            }

            string[] keys = { hintKey, "text", "text_g", "text_l", "value", "string", "prompt", "wildcard_text", "positive", "negative" };
            string firstEmpty = null;
            for (int i = 0; i < keys.Length; i++)
            {
                string k = keys[i];
                if (string.IsNullOrEmpty(k)) continue;
                object v;
                if (!n.Inputs.TryGetValue(k, out v)) continue;
                string r = ResolveStringValue(v, nodes, k, depth + 1, seen);
                if (r == null) continue;
                if (r.Trim().Length > 0) return r;
                if (firstEmpty == null) firstEmpty = r;
            }
            if (firstEmpty != null) return firstEmpty;
            // 有些字符串节点字段名不固定：只对类名像字符串/文本/原始值的节点兜底扫字面量，避免误取 clip_name 之类
            string ck = n.ClassKey;
            if (ck.Contains("string") || ck.Contains("text") || ck.Contains("primitive"))
            {
                foreach (KeyValuePair<string, object> kv in n.Inputs)
                {
                    string sv = kv.Value as string;
                    if (sv != null && sv.Trim().Length > 0) return sv;
                }
            }
            return null;
        }

        /// <summary>沿链接找标量值（数值/字符串/布尔）。</summary>
        static object ResolveInput(CNode n, string key, Dictionary<string, CNode> nodes)
        {
            if (n == null) return null;
            object raw;
            if (!n.Inputs.TryGetValue(key, out raw)) return null;
            return ResolveScalar(raw, nodes, key, 0, new HashSet<string>(StringComparer.Ordinal));
        }

        static object ResolveScalar(object value, Dictionary<string, CNode> nodes, string hintKey, int depth, HashSet<string> seen)
        {
            if (value == null || depth > 32) return null;
            if (value is string || value is bool || IsNumber(value)) return value;
            string linkId; int slot;
            if (!TryGetLink(value, out linkId, out slot)) return null;
            CNode n;
            if (!nodes.TryGetValue(linkId, out n)) return null;
            string visitKey = "s|" + n.Id + "|" + (hintKey ?? "");
            if (seen.Contains(visitKey)) return null;
            seen.Add(visitKey);

            if (n.Disabled)
            {
                // 绕过节点：同名链接输入优先，其次按常见信号输入顺序穿透，不读它自己的字面量
                object pt;
                if (!string.IsNullOrEmpty(hintKey) && n.Inputs.TryGetValue(hintKey, out pt) && IsLink(pt))
                {
                    object r = ResolveScalar(pt, nodes, hintKey, depth + 1, seen);
                    if (r != null) return r;
                }
                string[] passKeys = { "model", "clip", "vae", "conditioning", "positive", "negative", "samples", "latent", "latent_image", "noise", "guider", "sigmas", "sampler", "value" };
                for (int i = 0; i < passKeys.Length; i++)
                {
                    if (n.Inputs.TryGetValue(passKeys[i], out pt) && IsLink(pt))
                    {
                        object r = ResolveScalar(pt, nodes, hintKey, depth + 1, seen);
                        if (r != null) return r;
                    }
                }
                foreach (KeyValuePair<string, object> kv in n.Inputs)
                {
                    if (!IsLink(kv.Value)) continue;
                    object r = ResolveScalar(kv.Value, nodes, hintKey, depth + 1, seen);
                    if (r != null) return r;
                }
                return null;
            }

            object direct;
            if (!string.IsNullOrEmpty(hintKey) && n.Inputs.TryGetValue(hintKey, out direct))
            {
                object r = ResolveScalar(direct, nodes, hintKey, depth + 1, seen);
                if (r != null) return r;
            }
            for (int i = 0; i < ScalarCandidateKeys.Length; i++)
            {
                string k = ScalarCandidateKeys[i];
                if (k == hintKey) continue;
                object v;
                if (!n.Inputs.TryGetValue(k, out v)) continue;
                object r = ResolveScalar(v, nodes, k, depth + 1, seen);
                if (r != null) return r;
            }
            return null;
        }

        static object ResolveSamplerSteps(CNode s, Dictionary<string, CNode> nodes)
        {
            object v = ResolveInput(s, "steps", nodes);
            if (v != null) return v;
            // SamplerCustom / SamplerCustomAdvanced：步数挂在 sigmas 指向的调度器节点上
            return ResolveInput(s, "sigmas", nodes);
        }

        static object ResolveSamplerCfg(CNode s, Dictionary<string, CNode> nodes)
        {
            object v = ResolveInput(s, "cfg", nodes);
            if (v != null) return v;
            // SamplerCustomAdvanced：cfg 在 guider（CFGGuider）里
            return ResolveInput(s, "guider", nodes);
        }

        static object ResolveSamplerSeed(CNode s, Dictionary<string, CNode> nodes)
        {
            object v = ResolveInput(s, "seed", nodes);
            if (v != null) return v;
            v = ResolveInput(s, "noise_seed", nodes);
            if (v != null) return v;
            // SamplerCustomAdvanced：种子在 noise（RandomNoise）里
            return ResolveInput(s, "noise", nodes);
        }

        static object ResolveSamplerName(CNode s, Dictionary<string, CNode> nodes)
        {
            object v = ResolveInput(s, "sampler_name", nodes);
            if (v != null) return v;
            // SamplerCustom / SamplerCustomAdvanced：sampler 指向 KSamplerSelect，里面有 sampler_name
            return ResolveInput(s, "sampler", nodes);
        }

        static object ScanActiveScalar(List<CNode> ordered, Dictionary<string, CNode> nodes, string[] keys)
        {
            for (int i = 0; i < ordered.Count; i++)
            {
                CNode n = ordered[i];
                if (n.Disabled) continue;
                for (int j = 0; j < keys.Length; j++)
                {
                    if (!n.Inputs.ContainsKey(keys[j])) continue;
                    object v = ResolveInput(n, keys[j], nodes);
                    if (v != null) return v;
                }
            }
            return null;
        }

        /// <summary>
        /// 顺着 model 链找检查点文件名：只在真正的 loader 节点上取 ckpt_name/unet_name 等，
        /// 不会把 LoRA 的 lora_name 或 guider 的 cfg 当成检查点。
        /// </summary>
        static string ResolveModelCheckpoint(object value, Dictionary<string, CNode> nodes, int depth, HashSet<string> seen)
        {
            if (value == null || depth > 32) return null;
            string s = value as string;
            if (s != null) return s.Trim().Length > 0 ? s.Trim() : null;
            string id; int slot;
            if (!TryGetLink(value, out id, out slot)) return null;
            CNode n;
            if (!nodes.TryGetValue(id, out n)) return null;
            string visitKey = "m|" + n.Id;
            if (seen.Contains(visitKey)) return null;
            seen.Add(visitKey);

            if (n.Disabled)
            {
                // 绕过节点沿 model 链接穿透，不读它自己的字段
                object pt;
                if (n.Inputs.TryGetValue("model", out pt))
                {
                    string r = ResolveModelCheckpoint(pt, nodes, depth + 1, seen);
                    if (r != null) return r;
                }
                foreach (KeyValuePair<string, object> kv in n.Inputs)
                {
                    if (kv.Key == "model") continue;
                    if (!IsLink(kv.Value)) continue;
                    string r = ResolveModelCheckpoint(kv.Value, nodes, depth + 1, seen);
                    if (r != null) return r;
                }
                return null;
            }

            object mv;
            if (n.Inputs.TryGetValue("model", out mv) && IsLink(mv))
            {
                string r = ResolveModelCheckpoint(mv, nodes, depth + 1, seen);
                if (r != null) return r;
            }
            string[] ckKeys = { "ckpt_name", "unet_name", "model_name", "checkpoint" };
            for (int i = 0; i < ckKeys.Length; i++)
            {
                object v;
                if (!n.Inputs.TryGetValue(ckKeys[i], out v)) continue;
                object r = ResolveScalar(v, nodes, ckKeys[i], 0, new HashSet<string>(StringComparer.Ordinal));
                string rs = r as string;
                if (!string.IsNullOrEmpty(rs) && rs.Trim().Length > 0) return rs.Trim();
            }
            return null;
        }

        static string ResolveSamplerCheckpoint(CNode sampler, Dictionary<string, CNode> nodes)
        {
            if (sampler == null) return null;
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            object mv;
            if (sampler.Inputs.TryGetValue("model", out mv))
            {
                string r = ResolveModelCheckpoint(mv, nodes, 0, seen);
                if (r != null) return r;
            }
            // SamplerCustomAdvanced：model 在 guider 里；只认 model 输入，避免把 cfg 当成检查点
            object gv;
            if (sampler.Inputs.TryGetValue("guider", out gv))
            {
                string gid; int slot;
                if (TryGetLink(gv, out gid, out slot))
                {
                    CNode gn;
                    if (nodes.TryGetValue(gid, out gn))
                    {
                        object gm;
                        if (gn.Inputs.TryGetValue("model", out gm))
                        {
                            string r = ResolveModelCheckpoint(gm, nodes, 0, seen);
                            if (r != null) return r;
                        }
                    }
                }
            }
            return null;
        }

        static string ScanCheckpoint(List<CNode> ordered, Dictionary<string, CNode> nodes)
        {
            string[] ckKeys = { "ckpt_name", "unet_name", "model_name", "checkpoint" };
            for (int i = 0; i < ordered.Count; i++)
            {
                CNode n = ordered[i];
                if (n.Disabled) continue;
                string k = n.ClassKey;
                bool loaderClass = k.Contains("checkpoint") || k.Contains("unetloader")
                    || k.Contains("diffusionmodelloader") || k.Contains("modelloader");
                if (!loaderClass) continue;
                for (int j = 0; j < ckKeys.Length; j++)
                {
                    object v;
                    if (!n.Inputs.TryGetValue(ckKeys[j], out v)) continue;
                    object r = ResolveScalar(v, nodes, ckKeys[j], 0, new HashSet<string>(StringComparer.Ordinal));
                    string rs = r as string;
                    if (!string.IsNullOrEmpty(rs) && rs.Trim().Length > 0) return rs.Trim();
                }
            }
            return null;
        }

        static CNode ResolveLatentNode(object value, Dictionary<string, CNode> nodes, int depth, HashSet<string> seen)
        {
            if (value == null || depth > 16) return null;
            string id; int slot;
            if (!TryGetLink(value, out id, out slot)) return null;
            CNode n;
            if (!nodes.TryGetValue(id, out n)) return null;
            if (seen.Contains(n.Id)) return null;
            seen.Add(n.Id);

            if (n.Disabled)
            {
                string[] passKeys = { "latent_image", "samples", "latent", "value" };
                for (int i = 0; i < passKeys.Length; i++)
                {
                    object pt;
                    if (!n.Inputs.TryGetValue(passKeys[i], out pt)) continue;
                    if (!IsLink(pt)) continue;
                    CNode r = ResolveLatentNode(pt, nodes, depth + 1, seen);
                    if (r != null) return r;
                }
                foreach (KeyValuePair<string, object> kv in n.Inputs)
                {
                    if (!IsLink(kv.Value)) continue;
                    CNode r = ResolveLatentNode(kv.Value, nodes, depth + 1, seen);
                    if (r != null) return r;
                }
                return null;
            }

            if (n.Inputs.ContainsKey("width") || n.Inputs.ContainsKey("height")
                || n.Inputs.ContainsKey("length") || n.Inputs.ContainsKey("frames") || n.Inputs.ContainsKey("num_frames"))
                return n;
            string[] linkKeys = { "samples", "latent", "latent_image" };
            for (int i = 0; i < linkKeys.Length; i++)
            {
                object lv;
                if (!n.Inputs.TryGetValue(linkKeys[i], out lv)) continue;
                if (!IsLink(lv)) continue;
                CNode r = ResolveLatentNode(lv, nodes, depth + 1, seen);
                if (r != null) return r;
            }
            return null;
        }

        static bool IsLatentSource(CNode n, bool requireEmpty)
        {
            if (n == null || n.Disabled) return false;
            string k = n.ClassKey;
            if (!k.Contains("latent")) return false;
            if (requireEmpty) return k.Contains("empty");
            return n.Inputs.ContainsKey("width") || n.Inputs.ContainsKey("height")
                || n.Inputs.ContainsKey("length") || n.Inputs.ContainsKey("frames") || n.Inputs.ContainsKey("num_frames");
        }

        static void FillDims(CNode n, Dictionary<string, CNode> nodes, ref int? width, ref int? height, ref int? frames)
        {
            if (n == null) return;
            if (!width.HasValue)
            {
                object v = ResolveInput(n, "width", nodes);
                int x;
                if (v != null && TryToInt(v, out x) && x > 0) width = x;
            }
            if (!height.HasValue)
            {
                object v = ResolveInput(n, "height", nodes);
                int x;
                if (v != null && TryToInt(v, out x) && x > 0) height = x;
            }
            if (!frames.HasValue)
            {
                string[] keys = { "length", "frames", "num_frames", "video_length", "frame_count" };
                for (int i = 0; i < keys.Length && !frames.HasValue; i++)
                {
                    object v = ResolveInput(n, keys[i], nodes);
                    int x;
                    if (v != null && TryToInt(v, out x) && x > 0) frames = x;
                }
            }
        }

        static string MapSampler(string raw)
        {
            if (raw == null) return "";
            string s = raw.Trim().ToLowerInvariant();
            for (int i = 0; i < SamplerNames.Length; i++)
                if (SamplerNames[i] == s) return s;
            return "";
        }

        // ================= 3. 从成片读回参数 =================

        /// <summary>
        /// 读 tela 0.5.21+ 内嵌在成片里的 RenderSpec JSON（返回解析后的字典）。
        /// PNG：tEXt/iTXt 关键字 tela（只扫前 64 MB）；safetensors：头部 __metadata__.tela（头最多 16 MB）；
        /// 媒体文件：ffprobe 的 format.tags.comment（或 tela）。读不到返回 null + 中文原因。
        /// </summary>
        public static Dictionary<string, object> ReadOutputMetadata(string file, string ffprobePath, out string err)
        {
            err = "";
            try
            {
                if (string.IsNullOrEmpty(file) || file.Trim().Length == 0)
                {
                    err = "成片路径为空";
                    return null;
                }
                if (!File.Exists(file))
                {
                    err = "成片文件不存在：" + file;
                    return null;
                }
                string ext = (Path.GetExtension(file) ?? "").ToLowerInvariant();
                if (ext == ".png") return ReadPngMetadata(file, out err);
                if (ext == ".safetensors") return ReadSafetensorsMetadata(file, out err);
                if (ext == ".mp4" || ext == ".mov" || ext == ".webm" || ext == ".jpg"
                    || ext == ".jpeg" || ext == ".mkv" || ext == ".webp")
                    return ReadMediaMetadata(file, ffprobePath, out err);

                err = "不支持的文件类型：" + (ext.Length > 0 ? ext : "（无扩展名）");
                return null;
            }
            catch (Exception ex)
            {
                err = "读取成片元数据失败：" + ex.Message;
                return null;
            }
        }

        static byte[] ReadExact(Stream s, int count)
        {
            if (count < 0) return null;
            byte[] buf = new byte[count];
            int got = 0;
            while (got < count)
            {
                int k = s.Read(buf, got, count - got);
                if (k <= 0) return null;
                got += k;
            }
            return buf;
        }

        static bool IsTelaKeyword(byte[] data, int nulIndex)
        {
            return nulIndex == 4
                && data[0] == (byte)'t' && data[1] == (byte)'e' && data[2] == (byte)'l' && data[3] == (byte)'a';
        }

        /// <summary>从 PNG tEXt/iTXt chunk 数据里取出 JSON 文本；不是 tela 关键字返回 false。</summary>
        static bool ExtractPngChunk(string type, byte[] data, out string json, out string error)
        {
            json = null;
            error = "";
            int firstNul = Array.IndexOf(data, (byte)0);
            if (firstNul < 0) return false;
            if (!IsTelaKeyword(data, firstNul)) return false;

            if (type == "tEXt")
            {
                json = Encoding.UTF8.GetString(data, firstNul + 1, data.Length - firstNul - 1);
                return true;
            }

            // iTXt: keyword \0 compFlag compMethod languageTag \0 translatedKeyword \0 text(UTF-8)
            int idx = firstNul + 1;
            if (idx + 2 > data.Length) { error = "PNG iTXt chunk 太短"; return true; }
            int compFlag = data[idx];
            int compMethod = data[idx + 1];
            idx += 2;
            int langEnd = Array.IndexOf(data, (byte)0, idx);
            if (langEnd < 0) { error = "PNG iTXt chunk 缺少语言标签结束符"; return true; }
            idx = langEnd + 1;
            int transEnd = Array.IndexOf(data, (byte)0, idx);
            if (transEnd < 0) { error = "PNG iTXt chunk 缺少翻译关键字结束符"; return true; }
            idx = transEnd + 1;
            if (idx > data.Length) { error = "PNG iTXt chunk 太短"; return true; }

            int textLen = data.Length - idx;
            byte[] textBytes = new byte[textLen];
            if (textLen > 0) Buffer.BlockCopy(data, idx, textBytes, 0, textLen);
            if (compFlag == 0)
            {
                json = Encoding.UTF8.GetString(textBytes);
                return true;
            }
            if (compFlag != 1) { error = "PNG iTXt 压缩标志异常（" + compFlag + "）"; return true; }
            if (compMethod != 0) { error = "PNG iTXt 使用了不支持的压缩方法（" + compMethod + "）"; return true; }
            if (textBytes.Length < 6) { error = "PNG iTXt 压缩数据不完整"; return true; }
            byte[] plain;
            if (!TryInflateZlib(textBytes, 16 * 1024 * 1024, out plain, out error)) return true;
            json = Encoding.UTF8.GetString(plain);
            return true;
        }

        /// <summary>
        /// iTXt 压缩块是 zlib（2 字节头 + raw deflate + 4 字节 adler32）。
        /// .NET 4 的 DeflateStream 只吃 raw deflate，所以掐头去尾再解。
        /// </summary>
        static bool TryInflateZlib(byte[] zlib, int maxBytes, out byte[] plain, out string error)
        {
            plain = null;
            error = "";
            try
            {
                using (MemoryStream input = new MemoryStream(zlib, 2, zlib.Length - 6, false))
                using (DeflateStream ds = new DeflateStream(input, CompressionMode.Decompress))
                using (MemoryStream output = new MemoryStream())
                {
                    byte[] buf = new byte[8192];
                    int total = 0;
                    while (true)
                    {
                        int k = ds.Read(buf, 0, buf.Length);
                        if (k <= 0) break;
                        total += k;
                        if (total > maxBytes) { error = "PNG iTXt 解压后数据超过 16 MB 上限"; return false; }
                        output.Write(buf, 0, k);
                    }
                    plain = output.ToArray();
                    return true;
                }
            }
            catch (Exception ex)
            {
                error = "PNG iTXt 解压失败：" + ex.Message;
                return false;
            }
        }

        static Dictionary<string, object> ReadPngMetadata(string file, out string err)
        {
            err = "";
            try
            {
                using (FileStream fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    long fileLen = fs.Length;
                    if (fileLen < 8) { err = "不是有效的 PNG 文件（文件太小）"; return null; }
                    byte[] sig = ReadExact(fs, 8);
                    if (sig == null || sig[0] != 0x89 || sig[1] != 0x50 || sig[2] != 0x4E || sig[3] != 0x47
                        || sig[4] != 0x0D || sig[5] != 0x0A || sig[6] != 0x1A || sig[7] != 0x0A)
                    {
                        err = "不是有效的 PNG 文件（签名不匹配）";
                        return null;
                    }
                    long pos = 8;
                    while (pos + 8 <= fileLen)
                    {
                        if (pos + 8 > MaxPngScan) { err = "PNG 前 64 MB 内没有找到 tela 元数据（超过扫描上限）"; return null; }
                        byte[] head = ReadExact(fs, 8);
                        if (head == null) { err = "PNG 文件被截断"; return null; }
                        uint len = ((uint)head[0] << 24) | ((uint)head[1] << 16) | ((uint)head[2] << 8) | head[3];
                        string type = Encoding.ASCII.GetString(head, 4, 4);
                        pos += 8;

                        // 数据 + CRC 不能越出文件
                        if ((long)len + 4 > fileLen - pos) { err = "PNG chunk 长度越界（" + type + "）"; return null; }

                        bool interesting = (type == "tEXt" || type == "iTXt");
                        if (!interesting)
                        {
                            long skip = (long)len + 4;
                            if (pos + skip > MaxPngScan) { err = "PNG 前 64 MB 内没有找到 tela 元数据（超过扫描上限）"; return null; }
                            fs.Seek(skip, SeekOrigin.Current);
                            pos += skip;
                            if (type == "IEND") break;
                            continue;
                        }

                        if (pos + (long)len + 4 > MaxPngScan)
                        {
                            err = "PNG 的 " + type + " chunk 超过 64 MB 扫描上限";
                            return null;
                        }
                        byte[] data = ReadExact(fs, (int)len);
                        if (data == null) { err = "PNG 文件被截断"; return null; }
                        if (!ReadCrc(fs)) { err = "PNG 文件被截断"; return null; }
                        pos += (long)len + 4;

                        string json, xerr;
                        if (ExtractPngChunk(type, data, out json, out xerr))
                        {
                            if (!string.IsNullOrEmpty(xerr)) { err = xerr; return null; }
                            string perr;
                            Dictionary<string, object> d = ParseJsonObject(json, "PNG 里的 tela 元数据", out perr);
                            if (d == null) { err = perr; return null; }
                            return d;
                        }
                    }
                    err = "PNG 里没有 tela 元数据（缺少关键字为 tela 的 tEXt/iTXt chunk）";
                    return null;
                }
            }
            catch (Exception ex)
            {
                err = "读取 PNG 元数据失败：" + ex.Message;
                return null;
            }
        }

        static bool ReadCrc(Stream s)
        {
            byte[] crc = ReadExact(s, 4);
            return crc != null;
        }

        static Dictionary<string, object> ReadSafetensorsMetadata(string file, out string err)
        {
            err = "";
            try
            {
                using (FileStream fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    long fileLen = fs.Length;
                    if (fileLen < 8) { err = "不是有效的 safetensors 文件（文件太小）"; return null; }
                    byte[] lenBuf = ReadExact(fs, 8);
                    if (lenBuf == null) { err = "safetensors 文件被截断"; return null; }
                    ulong n = 0;
                    for (int i = 7; i >= 0; i--) n = (n << 8) | lenBuf[i];
                    if (n == 0) { err = "safetensors 头部长度为 0"; return null; }
                    if (n > MaxSafetensorsHeader)
                    {
                        err = "safetensors 头部超过 16 MB 上限（" + n.ToString(CultureInfo.InvariantCulture) + " 字节）";
                        return null;
                    }
                    if ((long)n > fileLen - 8) { err = "safetensors 头部被截断（文件 " + fileLen + " 字节）"; return null; }
                    byte[] buf = ReadExact(fs, (int)n);
                    if (buf == null) { err = "safetensors 头部读不全"; return null; }

                    string json = Encoding.UTF8.GetString(buf).TrimEnd('\0', ' ');
                    string perr;
                    Dictionary<string, object> header = ParseJsonObject(json, "safetensors 头部", out perr);
                    if (header == null) { err = perr; return null; }

                    object metaObj;
                    if (!header.TryGetValue("__metadata__", out metaObj) || metaObj == null)
                    {
                        err = "safetensors 头部没有 __metadata__";
                        return null;
                    }
                    Dictionary<string, object> meta = metaObj as Dictionary<string, object>;
                    if (meta == null) { err = "safetensors 的 __metadata__ 不是对象"; return null; }

                    object telaObj;
                    if (!meta.TryGetValue("tela", out telaObj) || telaObj == null)
                    {
                        err = "safetensors 的 __metadata__ 里没有 tela 元数据";
                        return null;
                    }
                    string telaStr = telaObj as string;
                    if (telaStr != null)
                    {
                        Dictionary<string, object> d = ParseJsonObject(telaStr, "safetensors 的 tela 元数据", out perr);
                        if (d == null) { err = perr; return null; }
                        return d;
                    }
                    Dictionary<string, object> telaDict = telaObj as Dictionary<string, object>;
                    if (telaDict != null) return telaDict;
                    err = "safetensors 的 __metadata__.tela 不是 JSON 字符串";
                    return null;
                }
            }
            catch (Exception ex)
            {
                err = "读取 safetensors 元数据失败：" + ex.Message;
                return null;
            }
        }

        static Dictionary<string, object> ReadMediaMetadata(string file, string ffprobePath, out string err)
        {
            err = "";
            if (string.IsNullOrEmpty(ffprobePath) || ffprobePath.Trim().Length == 0)
            {
                err = "没有配置 ffprobe 路径，无法读取成片元数据";
                return null;
            }
            Process proc = null;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = ffprobePath;
                psi.Arguments = "-v error -show_format -of json " + QuoteArg(file);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.RedirectStandardInput = false;

                proc = new Process();
                proc.StartInfo = psi;
                proc.Start();

                // 两个管道必须同时读：成片的 comment 里可能有完整 RenderSpec，超过管道缓冲会死锁
                Task<string> outTask = Task.Factory.StartNew(delegate { return ReadStreamUtf8(proc.StandardOutput.BaseStream); });
                Task<string> errTask = Task.Factory.StartNew(delegate { return ReadStreamUtf8(proc.StandardError.BaseStream); });

                if (!proc.WaitForExit(15000))
                {
                    try { proc.Kill(); } catch { }
                    err = "ffprobe 读取超时（15 秒）";
                    return null;
                }
                string stdout = outTask.Result;
                string stderr = errTask.Result;
                if (proc.ExitCode != 0)
                {
                    string m = (stderr ?? "").Trim();
                    err = "ffprobe 读取失败" + (m.Length > 0 ? "：" + m : "（退出码 " + proc.ExitCode + "）");
                    return null;
                }

                string perr;
                Dictionary<string, object> root = ParseJsonObject(stdout, "ffprobe 输出", out perr);
                if (root == null) { err = perr; return null; }

                Dictionary<string, object> fmt = GetDictCI(root, "format");
                if (fmt == null) { err = "ffprobe 输出里没有 format 段"; return null; }
                Dictionary<string, object> tags = GetDictCI(fmt, "tags");
                if (tags == null) { err = "成片里没有 tela 元数据（ffprobe 输出没有 format.tags）"; return null; }

                string comment = GetTagCI(tags, "comment");
                string tela = GetTagCI(tags, "tela");
                string lastErr = "";
                if (!string.IsNullOrEmpty(comment) && comment.Trim().Length > 0)
                {
                    string e2;
                    Dictionary<string, object> d = ParseJsonObject(comment, "成片 comment 元数据", out e2);
                    if (d != null) return d;
                    lastErr = e2;
                }
                if (!string.IsNullOrEmpty(tela) && tela.Trim().Length > 0)
                {
                    string e3;
                    Dictionary<string, object> d = ParseJsonObject(tela, "成片 tela 元数据", out e3);
                    if (d != null) return d;
                    if (lastErr.Length == 0) lastErr = e3;
                }
                if (lastErr.Length > 0) { err = lastErr; return null; }
                err = "成片里没有 tela 元数据（format.tags.comment / format.tags.tela 为空）";
                return null;
            }
            catch (Exception ex)
            {
                err = "调用 ffprobe 读取成片元数据失败：" + ex.Message;
                return null;
            }
            finally
            {
                if (proc != null)
                {
                    try { proc.Dispose(); } catch { }
                }
            }
        }

        /// <summary>按 Windows 命令行规则给参数加引号（处理路径里的空格、引号、结尾反斜杠）。</summary>
        static string QuoteArg(string arg)
        {
            if (arg == null) return "\"\"";
            StringBuilder sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (c == '\\') { backslashes++; }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0) { sb.Append('\\', backslashes); backslashes = 0; }
                    sb.Append(c);
                }
            }
            if (backslashes > 0) sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        static string ReadStreamUtf8(Stream s)
        {
            if (s == null) return "";
            try
            {
                byte[] buf = new byte[8192];
                using (MemoryStream ms = new MemoryStream())
                {
                    int total = 0;
                    while (true)
                    {
                        int k = s.Read(buf, 0, buf.Length);
                        if (k <= 0) break;
                        total += k;
                        if (total > MaxJsonLength) break;
                        ms.Write(buf, 0, k);
                    }
                    return Encoding.UTF8.GetString(ms.ToArray());
                }
            }
            catch { return ""; }
        }

        static Dictionary<string, object> GetDictCI(Dictionary<string, object> d, string key)
        {
            if (d == null) return null;
            object v;
            if (d.TryGetValue(key, out v)) return v as Dictionary<string, object>;
            foreach (KeyValuePair<string, object> kv in d)
            {
                if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
                    return kv.Value as Dictionary<string, object>;
            }
            return null;
        }

        static string GetTagCI(Dictionary<string, object> d, string key)
        {
            if (d == null) return null;
            object v;
            if (d.TryGetValue(key, out v)) return AsString(v);
            foreach (KeyValuePair<string, object> kv in d)
            {
                if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
                    return AsString(kv.Value);
            }
            return null;
        }

        static string AsString(object v)
        {
            if (v == null) return null;
            string s = v as string;
            if (s != null) return s;
            return Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        // ================= 通用 JSON / 数值 / 链接工具 =================

        /// <summary>JSON 文本 -> 对象字典。失败时 err 是可直接给用户看的中文原因。</summary>
        static Dictionary<string, object> ParseJsonObject(string text, string label, out string err)
        {
            err = "";
            if (text == null) { err = label + "为空"; return null; }
            text = text.Trim('\uFEFF', '\0', ' ', '\t', '\r', '\n');
            if (text.Length == 0) { err = label + "为空"; return null; }
            try
            {
                object raw = NewJson().DeserializeObject(text);
                Dictionary<string, object> d = raw as Dictionary<string, object>;
                if (d == null) { err = label + "不是 JSON 对象"; return null; }
                return d;
            }
            catch (Exception ex)
            {
                err = label + "不是合法 JSON：" + ex.Message;
                return null;
            }
        }

        static bool IsLink(object value)
        {
            string id; int slot;
            return TryGetLink(value, out id, out slot);
        }

        /// <summary>ComfyUI 链接是 [节点ID, 输出槽位]（可能还多一个类型名）；节点ID 可能是数字或字符串。</summary>
        static bool TryGetLink(object value, out string nodeId, out int slot)
        {
            nodeId = "";
            slot = 0;
            if (value == null || value is string || value is IDictionary) return false;
            IList list = value as IList;
            if (list == null)
            {
                IEnumerable en = value as IEnumerable;
                if (en == null) return false;
                List<object> tmp = new List<object>();
                foreach (object x in en) tmp.Add(x);
                if (tmp.Count < 2) return false;
                return TryGetLinkParts(tmp[0], tmp[1], out nodeId, out slot);
            }
            if (list.Count < 2) return false;
            return TryGetLinkParts(list[0], list[1], out nodeId, out slot);
        }

        static bool TryGetLinkParts(object idObj, object slotObj, out string nodeId, out int slot)
        {
            nodeId = "";
            slot = 0;
            if (idObj == null || idObj is bool) return false;
            string sid = idObj as string;
            if (sid != null)
            {
                if (sid.Length == 0) return false;
                nodeId = sid;
            }
            else
            {
                if (!IsNumber(idObj)) return false;
                nodeId = Convert.ToString(idObj, CultureInfo.InvariantCulture);
                if (string.IsNullOrEmpty(nodeId)) return false;
            }
            if (slotObj == null || slotObj is bool) return false;
            string sslot = slotObj as string;
            if (sslot != null)
                return int.TryParse(sslot, NumberStyles.Integer, CultureInfo.InvariantCulture, out slot);
            double d;
            if (!TryToDouble(slotObj, out d)) return false;
            slot = (int)d;
            return true;
        }

        static bool IsNumber(object o)
        {
            return o is int || o is long || o is short || o is byte || o is uint || o is ulong
                || o is decimal || o is double || o is float || o is ushort || o is sbyte;
        }

        static bool TryToDouble(object o, out double d)
        {
            d = 0;
            if (o == null || o is bool) return false;
            string s = o as string;
            if (s != null)
            {
                return double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out d)
                    && !double.IsNaN(d) && !double.IsInfinity(d);
            }
            try
            {
                d = Convert.ToDouble(o, CultureInfo.InvariantCulture);
                return !double.IsNaN(d) && !double.IsInfinity(d);
            }
            catch { return false; }
        }

        static bool TryToInt(object o, out int v)
        {
            v = 0;
            if (o == null || o is bool) return false;
            string s = o as string;
            if (s != null)
                return int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v);
            double d;
            if (!TryToDouble(o, out d)) return false;
            if (d < int.MinValue || d > int.MaxValue) return false;
            v = (int)Math.Round(d);
            return true;
        }

        static bool TryToLong(object o, out long v)
        {
            v = 0;
            if (o == null || o is bool) return false;
            string s = o as string;
            if (s != null)
            {
                string t = s.Trim();
                if (long.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return true;
                double dd;
                if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out dd)
                    && !double.IsNaN(dd) && !double.IsInfinity(dd)
                    && dd >= -9.2233720368547758E18 && dd <= 9.2233720368547758E18)
                {
                    v = (long)Math.Round(dd);
                    return true;
                }
                return false;
            }
            try
            {
                v = Convert.ToInt64(o, CultureInfo.InvariantCulture);
                return true;
            }
            catch
            {
                double d;
                if (TryToDouble(o, out d) && d >= -9.2233720368547758E18 && d <= 9.2233720368547758E18)
                {
                    v = (long)d;
                    return true;
                }
                return false;
            }
        }

        // ================= 4. 自检 =================

        /// <summary>找一个能建临时目录的位置：%TEMP% 优先，被拒就退到程序目录/当前目录。</summary>
        static string CreateWritableTempDir(string prefix)
        {
            List<string> bases = new List<string>();
            try { bases.Add(Path.GetTempPath()); } catch { }
            try { string b = AppDomain.CurrentDomain.BaseDirectory; if (!string.IsNullOrEmpty(b)) bases.Add(b); } catch { }
            try { string b = Path.GetDirectoryName(typeof(PresetStore).Assembly.Location); if (!string.IsNullOrEmpty(b)) bases.Add(b); } catch { }
            try { string b = Environment.CurrentDirectory; if (!string.IsNullOrEmpty(b)) bases.Add(b); } catch { }
            for (int i = 0; i < bases.Count; i++)
            {
                try
                {
                    string d = Path.Combine(bases[i], prefix + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(d);
                    return d;
                }
                catch { }
            }
            return null;
        }

        static byte[] BuildPngChunk(string type, byte[] data)
        {
            byte[] chunk = new byte[12 + data.Length];
            uint len = (uint)data.Length;
            chunk[0] = (byte)(len >> 24);
            chunk[1] = (byte)(len >> 16);
            chunk[2] = (byte)(len >> 8);
            chunk[3] = (byte)len;
            byte[] tb = Encoding.ASCII.GetBytes(type);
            Buffer.BlockCopy(tb, 0, chunk, 4, 4);
            if (data.Length > 0) Buffer.BlockCopy(data, 0, chunk, 8, data.Length);
            // CRC 留 0：读取器只按长度切块，不校验 CRC；自检数据图省事
            return chunk;
        }

        static byte[] BuildPng(string textChunkType, byte[] chunkData)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] sig = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
                ms.Write(sig, 0, sig.Length);
                // 1x1、8bit、RGB 的 IHDR；读取器只看签名和 chunk 结构，这里只是让文件长得像 PNG
                byte[] ihdrData = new byte[13];
                ihdrData[3] = 1; ihdrData[7] = 1; ihdrData[8] = 8; ihdrData[9] = 2;
                byte[] ihdr = BuildPngChunk("IHDR", ihdrData);
                ms.Write(ihdr, 0, ihdr.Length);
                byte[] tc = BuildPngChunk(textChunkType, chunkData);
                ms.Write(tc, 0, tc.Length);
                byte[] iend = BuildPngChunk("IEND", new byte[0]);
                ms.Write(iend, 0, iend.Length);
                return ms.ToArray();
            }
        }

        static byte[] BuildSafetensors(byte[] header)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                ulong n = (ulong)header.Length;
                byte[] lb = new byte[8];
                for (int i = 0; i < 8; i++) { lb[i] = (byte)(n & 0xFF); n >>= 8; }
                ms.Write(lb, 0, 8);
                ms.Write(header, 0, header.Length);
                ms.Write(new byte[] { 0, 0, 0, 0 }, 0, 4);
                return ms.ToArray();
            }
        }

        /// <summary>
        /// 内置回归自检：预设往返、schema 拒绝、ComfyUI 提取（含被绕过节点）、PNG tEXt、safetensors 元数据、
        /// 以及各类畸形输入不崩。返回失败数；临时文件全部放在系统临时目录的独立子目录，跑完删除。
        /// </summary>
        public static int SelfTest(Action<bool, string> check)
        {
            int failures = 0;
            Action<bool, string> cb = check;
            Action<bool, string> ck = delegate(bool ok, string name)
            {
                if (!ok) failures++;
                if (cb != null) cb(ok, name);
            };

            // 受限环境里 %TEMP% 可能不可写（和现有 SelfTest.TempBase 同样的退路），依次试程序目录、当前目录
            string dir = CreateWritableTempDir("tela_preset_selftest_");
            if (dir == null)
            {
                ck(false, "创建自检临时目录失败（%TEMP% 和程序目录都不可写）");
                return failures;
            }

            try
            {
                // ---- 预设存取往返 ----
                try
                {
                    string presetPath = Path.Combine(dir, "sub", "roundtrip.preset.json");
                    Dictionary<string, object> fields = new Dictionary<string, object>();
                    fields["prompt"] = "一只橘猫\n第二行";
                    fields["width"] = 832;
                    fields["cfg"] = 7.5;
                    fields["seed"] = 1234567890123L;
                    fields["sampler"] = "euler_ancestral";
                    List<object> tags = new List<object>();
                    tags.Add("a"); tags.Add("b");
                    fields["tags"] = tags;

                    string e;
                    bool saved = Save(presetPath, fields, out e);
                    ck(saved && e == "", "预设保存成功（自动建目录 + 原子替换）");
                    Dictionary<string, object> back = Load(presetPath, out e);
                    ck(back != null && e == "", "预设读回成功");
                    ck(back != null && Convert.ToString(back["prompt"]) == "一只橘猫\n第二行", "预设提示词往返一致");
                    ck(back != null && Convert.ToInt32(back["width"]) == 832 && Convert.ToInt64(back["seed"]) == 1234567890123L, "预设宽度/种子往返一致");
                    ck(back != null && Math.Abs(Convert.ToDouble(back["cfg"]) - 7.5) < 1e-9, "预设 cfg 往返一致");

                    // 再存一次覆盖旧文件，验证原子替换路径
                    fields["prompt"] = "覆盖后的提示词";
                    saved = Save(presetPath, fields, out e);
                    back = Load(presetPath, out e);
                    ck(saved && back != null && Convert.ToString(back["prompt"]) == "覆盖后的提示词", "预设覆盖保存成功");
                }
                catch (Exception ex)
                {
                    ck(false, "预设存取往返抛异常：" + ex.Message);
                }

                // ---- schema 不匹配 / 坏 JSON ----
                try
                {
                    string wrong = Path.Combine(dir, "wrong_schema.json");
                    File.WriteAllText(wrong, "{\"schema\":\"other-schema\",\"fields\":{\"prompt\":\"x\"}}", new UTF8Encoding(false));
                    string e;
                    Dictionary<string, object> r = Load(wrong, out e);
                    ck(r == null && !string.IsNullOrEmpty(e), "schema 不匹配被拒");
                    string bad = Path.Combine(dir, "bad.json");
                    File.WriteAllText(bad, "{not json", new UTF8Encoding(false));
                    r = Load(bad, out e);
                    ck(r == null && !string.IsNullOrEmpty(e), "坏 JSON 预设被拒");
                }
                catch (Exception ex)
                {
                    ck(false, "schema 校验测试抛异常：" + ex.Message);
                }

                // ---- ComfyUI 工作流提取 ----
                try
                {
                    string wf = @"{
                      ""1"": {""class_type"": ""CheckpointLoaderSimple"", ""inputs"": {""ckpt_name"": ""minimax-h3.safetensors""}},
                      ""2"": {""class_type"": ""CLIPLoader"", ""inputs"": {""clip_name"": ""qwen3vl.safetensors""}},
                      ""3"": {""class_type"": ""KSampler"", ""inputs"": {""seed"": 123456789, ""steps"": 20, ""cfg"": [""12"", 0], ""sampler_name"": ""euler_ancestral"", ""positive"": [""6"", 0], ""negative"": [""7"", 0], ""latent_image"": [""5"", 0], ""model"": [""4"", 0]}},
                      ""4"": {""class_type"": ""LoraLoader"", ""inputs"": {""lora_name"": ""off-lora.safetensors"", ""strength"": 0, ""model"": [""1"", 0], ""clip"": [""2"", 0]}},
                      ""5"": {""class_type"": ""EmptyLatentVideo"", ""inputs"": {""width"": 832, ""height"": 480, ""length"": 49, ""batch_size"": 1}},
                      ""6"": {""class_type"": ""CLIPTextEncode"", ""inputs"": {""text"": ""一只橘猫在窗台晒太阳"", ""clip"": [""2"", 0]}},
                      ""7"": {""class_type"": ""CLIPTextEncode"", ""inputs"": {""text"": ""模糊，低质量"", ""clip"": [""2"", 0]}},
                      ""8"": {""class_type"": ""CLIPTextEncode"", ""mode"": 4, ""inputs"": {""text"": ""被绕过的提示词"", ""clip"": [""2"", 0]}},
                      ""12"": {""class_type"": ""PrimitiveNode"", ""inputs"": {""value"": 7.5}}
                    }";
                    string e;
                    Dictionary<string, object> r = FromComfyJson(wf, out e);
                    ck(r != null && e == "", "ComfyUI 工作流解析成功");
                    ck(r != null && Convert.ToString(r["prompt"]) == "一只橘猫在窗台晒太阳", "ComfyUI 正向提示词取到活动节点");
                    ck(r != null && Convert.ToString(r["prompt"]) != "被绕过的提示词"
                        && Convert.ToString(r["prompt_neg"]) != "被绕过的提示词", "ComfyUI 被绕过节点被忽略");
                    ck(r != null && Convert.ToString(r["prompt_neg"]) == "模糊，低质量", "ComfyUI 反向提示词正确");
                    ck(r != null && Convert.ToInt32(r["width"]) == 832 && Convert.ToInt32(r["height"]) == 480
                        && Convert.ToInt32(r["frames"]) == 49, "ComfyUI 尺寸/帧数正确");
                    ck(r != null && Convert.ToInt32(r["steps"]) == 20
                        && Math.Abs(Convert.ToDouble(r["cfg"]) - 7.5) < 1e-9, "ComfyUI 步数/CFG（含链接取值）正确");
                    ck(r != null && Convert.ToString(r["sampler"]) == "euler_ancestral", "ComfyUI 采样器映射正确");
                    ck(r != null && Convert.ToInt64(r["seed"]) == 123456789L, "ComfyUI 种子正确");
                    ck(r != null && Convert.ToString(r["checkpoint"]) == "minimax-h3.safetensors", "ComfyUI 检查点穿过零强度 LoRA 取到");

                    // 采样器 positive 直接接到被绕过节点：不能取它的文字，应兜底到活动节点
                    string wfBypassPos = wf.Replace("\"positive\": [\"6\", 0]", "\"positive\": [\"8\", 0]");
                    Dictionary<string, object> rb = FromComfyJson(wfBypassPos, out e);
                    ck(rb != null && Convert.ToString(rb["prompt"]) == "一只橘猫在窗台晒太阳", "ComfyUI positive 接被绕过节点时忽略它");

                    // 认不出的采样器必须映射成空串，不能瞎猜
                    string wfUnknown = wf.Replace("euler_ancestral", "dpmpp_sde_unknown");
                    Dictionary<string, object> ru = FromComfyJson(wfUnknown, out e);
                    ck(ru != null && ru.ContainsKey("sampler") && Convert.ToString(ru["sampler"]) == "", "ComfyUI 认不出的采样器映射为空串");
                }
                catch (Exception ex)
                {
                    ck(false, "ComfyUI 提取测试抛异常：" + ex.Message);
                }

                // ---- PNG tEXt 读取 ----
                try
                {
                    string metaJson = "{\"schema\":\"tela-render-v1\",\"seed\":42,\"prompt\":\"窗台的猫\",\"width\":832}";
                    byte[] png = BuildPng("tEXt", Encoding.UTF8.GetBytes("tela\0" + metaJson));
                    string p = Path.Combine(dir, "shot.png");
                    File.WriteAllBytes(p, png);
                    string e;
                    Dictionary<string, object> r = ReadOutputMetadata(p, "", out e);
                    ck(r != null && e == "", "PNG tEXt 读取成功");
                    ck(r != null && Convert.ToInt64(r["seed"]) == 42L && Convert.ToString(r["prompt"]) == "窗台的猫", "PNG tEXt 字段正确");
                }
                catch (Exception ex)
                {
                    ck(false, "PNG tEXt 测试抛异常：" + ex.Message);
                }

                // ---- safetensors metadata 读取 ----
                try
                {
                    string inner = "{\"schema\":\"tela-render-v1\",\"seed\":77,\"frames\":49}";
                    string metaEsc = inner.Replace("\\", "\\\\").Replace("\"", "\\\"");
                    string header = "{\"__metadata__\":{\"tela\":\"" + metaEsc + "\"},\"w\":{\"dtype\":\"F32\",\"shape\":[1],\"data_offsets\":[0,4]}}";
                    byte[] st = BuildSafetensors(Encoding.UTF8.GetBytes(header));
                    string p = Path.Combine(dir, "shot.safetensors");
                    File.WriteAllBytes(p, st);
                    string e;
                    Dictionary<string, object> r = ReadOutputMetadata(p, "", out e);
                    ck(r != null && e == "", "safetensors 元数据读取成功");
                    ck(r != null && Convert.ToInt64(r["seed"]) == 77L && Convert.ToInt32(r["frames"]) == 49, "safetensors 元数据字段正确");
                }
                catch (Exception ex)
                {
                    ck(false, "safetensors 元数据测试抛异常：" + ex.Message);
                }

                // ---- 畸形输入 ----
                try
                {
                    string e;
                    bool okSave = Save("", new Dictionary<string, object>(), out e);
                    ck(!okSave && !string.IsNullOrEmpty(e), "畸形输入：空路径保存被拒");

                    Dictionary<string, object> r = FromComfyJson(null, out e);
                    ck(r == null && !string.IsNullOrEmpty(e), "畸形输入：null 工作流被拒");
                    r = FromComfyJson("", out e);
                    ck(r == null && !string.IsNullOrEmpty(e), "畸形输入：空工作流被拒");
                    r = FromComfyJson("{bad", out e);
                    ck(r == null && !string.IsNullOrEmpty(e), "畸形输入：坏 JSON 工作流被拒");
                    r = FromComfyJson("[]", out e);
                    ck(r == null && !string.IsNullOrEmpty(e), "畸形输入：数组工作流被拒");
                    r = FromComfyJson("{\"1\":{\"inputs\":{}}}", out e);
                    ck(r == null && !string.IsNullOrEmpty(e), "畸形输入：缺 class_type 被拒");

                    bool threw = false;
                    try
                    {
                        FromComfyJson("{\"1\":{\"class_type\":\"CLIPTextEncode\",\"inputs\":{\"text\":[\"2\",0]}},\"2\":{\"class_type\":\"CLIPTextEncode\",\"inputs\":{\"text\":[\"1\",0]}}}", out e);
                    }
                    catch { threw = true; }
                    ck(!threw, "畸形输入：循环链接不抛异常");

                    threw = false;
                    try
                    {
                        FromComfyJson("{\"1\":{\"class_type\":\"KSampler\",\"inputs\":{\"positive\":[null],\"negative\":\"x\",\"steps\":{\"a\":1},\"cfg\":true,\"seed\":\"abc\"},\"mode\":\"bad\"}}", out e);
                    }
                    catch { threw = true; }
                    ck(!threw, "畸形输入：节点字段类型错乱不抛异常");

                    r = ReadOutputMetadata(null, "", out e);
                    ck(r == null && !string.IsNullOrEmpty(e), "畸形输入：空成片路径被拒");
                    r = ReadOutputMetadata(Path.Combine(dir, "nope.png"), "", out e);
                    ck(r == null && !string.IsNullOrEmpty(e), "畸形输入：不存在的成片被拒");

                    string badPng = Path.Combine(dir, "truncated.png");
                    File.WriteAllBytes(badPng, new byte[] { 1, 2, 3 });
                    r = ReadOutputMetadata(badPng, "", out e);
                    ck(r == null && !string.IsNullOrEmpty(e), "畸形输入：截断 PNG 被拒");

                    string noMetaPng = Path.Combine(dir, "nometa.png");
                    File.WriteAllBytes(noMetaPng, BuildPng("tEXt", Encoding.UTF8.GetBytes("other\0hello")));
                    r = ReadOutputMetadata(noMetaPng, "", out e);
                    ck(r == null && !string.IsNullOrEmpty(e), "畸形输入：无 tela 元数据 PNG 被拒");

                    string hugeSt = Path.Combine(dir, "huge.safetensors");
                    using (FileStream fs = new FileStream(hugeSt, FileMode.Create, FileAccess.Write))
                    {
                        ulong n = 17UL * 1024 * 1024;
                        byte[] lb = new byte[8];
                        for (int i = 0; i < 8; i++) { lb[i] = (byte)(n & 0xFF); n >>= 8; }
                        fs.Write(lb, 0, 8);
                        fs.Write(new byte[] { 123, 125 }, 0, 2);
                    }
                    r = ReadOutputMetadata(hugeSt, "", out e);
                    ck(r == null && !string.IsNullOrEmpty(e), "畸形输入：safetensors 头部超 16 MB 被拒");

                    string badSt = Path.Combine(dir, "bad.safetensors");
                    File.WriteAllBytes(badSt, BuildSafetensors(Encoding.UTF8.GetBytes("{bad")));
                    r = ReadOutputMetadata(badSt, "", out e);
                    ck(r == null && !string.IsNullOrEmpty(e), "畸形输入：safetensors 坏头被拒");

                    string txt = Path.Combine(dir, "x.txt");
                    File.WriteAllText(txt, "x");
                    r = ReadOutputMetadata(txt, "", out e);
                    ck(r == null && !string.IsNullOrEmpty(e), "畸形输入：不支持的扩展名被拒");
                }
                catch (Exception ex)
                {
                    ck(false, "畸形输入测试抛异常：" + ex.Message);
                }
            }
            finally
            {
                try { if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            }
            return failures;
        }
    }
}
