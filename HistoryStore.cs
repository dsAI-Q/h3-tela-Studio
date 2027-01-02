// HistoryStore.cs - 生成记录（成功/失败/取消的任务快照）存取
// data\history.json 是 HistoryEntry 数组；每条带完整 RenderJob 快照、成片路径、收藏标记。
// 只存参数与路径，不复制成片；删除记录时可选把成片移到 output 同目录的 .trash。
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace TelaStudio
{
    public class HistoryEntry
    {
        public string Id = "";
        public string CreatedAt = "";
        public string Mode = "";
        public string Prompt = "";
        public string Status = "done";       // done / failed / canceled
        public string Output = "";
        public string Error = "";
        public double Seconds;
        public bool Star;
        public RenderJob Job;
    }

    public static class HistoryStore
    {
        public const int MaxEntries = 500;

        public static string DefaultPath
        {
            get { return Path.Combine(AppInfo.DataDir, "history.json"); }
        }

        static JavaScriptSerializer NewJson()
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = 64 * 1024 * 1024;
            return js;
        }

        public static void Normalize(RenderJob j)
        {
            if (j == null) return;
            if (j.Mode == null) j.Mode = "ref2va";
            if (j.Prompt == null) j.Prompt = "";
            if (j.NegPrompt == null) j.NegPrompt = "";
            if (j.Refs == null) j.Refs = new List<string>();
            if (j.RefVideos == null) j.RefVideos = new List<string>();
            if (j.RefAudios == null) j.RefAudios = new List<string>();
            if (j.Loras == null) j.Loras = new List<LoraPick>();
            if (j.VigRefs == null) j.VigRefs = new List<string>();
            if (j.Options == null) j.Options = new List<string>();
            if (j.Shots == null) j.Shots = new List<Shot>();
            if (j.FirstFrame == null) j.FirstFrame = "";
            if (j.LastFrame == null) j.LastFrame = "";
            if (j.Lora == null) j.Lora = "";
            if (j.VigSrc == null) j.VigSrc = "";
            if (j.VigPins == null) j.VigPins = "";
            if (j.OutputPath == null) j.OutputPath = "";
            if (j.Checkpoint == null) j.Checkpoint = "";
            if (j.VramBudget == null) j.VramBudget = "";
            if (j.RefCache == null) j.RefCache = "";
            if (j.CanvasPath == null) j.CanvasPath = "";
            if (j.MaskSpec == null) j.MaskSpec = "";
            if (j.Pins == null) j.Pins = "";
            if (j.AudioWindow == null) j.AudioWindow = "";
            if (j.PixFmt == null) j.PixFmt = "";
            if (j.NameTemplate == null) j.NameTemplate = "";
            if (j.SparkReblock == null) j.SparkReblock = "";
            if (j.StepCache == null) j.StepCache = "";
            if (j.RefScale == null) j.RefScale = "";
            if (j.TextEncoder == null) j.TextEncoder = "";
            if (j.PlatoKey == null) j.PlatoKey = "";
            if (j.Upscaler == null) j.Upscaler = "";
            if (j.UpscaleInput == null) j.UpscaleInput = "";
            if (j.ControlNet == null) j.ControlNet = "";
            if (j.Control == null) j.Control = "";
            if (j.WinBlend == null) j.WinBlend = "auto";
            if (j.Spectral == null) j.Spectral = "";
            if (j.VideoCodec == null) j.VideoCodec = "";
            if (j.RunId == null) j.RunId = "";
            if (j.Magi2Root == null) j.Magi2Root = "";
            if (j.Magi2Exe == null) j.Magi2Exe = "";
            if (j.Magi2Model == null) j.Magi2Model = "";
            if (j.Magi2TextEncoder == null) j.Magi2TextEncoder = "";
            if (j.Magi2Mode == null || j.Magi2Mode.Length == 0) j.Magi2Mode = "t2v";
            if (j.Magi2Image == null) j.Magi2Image = "";
            if (j.Magi2Images == null) j.Magi2Images = new List<string>();
            if (j.Magi2Images.Count == 0 && !string.IsNullOrEmpty(j.Magi2Image))
                j.Magi2Images.Add(j.Magi2Image);
            if (j.Magi2Video == null) j.Magi2Video = "";
            if (j.Magi2AudioRef == null) j.Magi2AudioRef = "";
            if (j.Magi2Lora == null) j.Magi2Lora = "";
            if (j.Magi2LoraStrength <= 0) j.Magi2LoraStrength = 1.0;
            if (j.Magi2Fps <= 0) j.Magi2Fps = 12.5;
            // 倍率只认两个值：手工改坏成 "3x"、"2X" 的记录要在这里拉回来，
            // 否则「再来一次」会一路跑到第二步才被 worker 拒绝，白白浪费一轮生成
            if (j.Magi2RefinerScale != "trained" && j.Magi2RefinerScale != "2x") j.Magi2RefinerScale = "trained";
            if (j.Magi2RefinerNoise < 1 || j.Magi2RefinerNoise > 600) j.Magi2RefinerNoise = 220;
            if (j.Magi2RefinerDir == null) j.Magi2RefinerDir = "";
            if (j.Magi2RefinerLoraDir == null) j.Magi2RefinerLoraDir = "";
            if (j.Magi2RefinerPython == null) j.Magi2RefinerPython = "";
            if (j.Magi2RefineSourceId == null) j.Magi2RefineSourceId = "";
            for (int i = 0; i < j.Loras.Count; i++)
            {
                if (j.Loras[i] == null) j.Loras[i] = new LoraPick();
                if (j.Loras[i].Name == null) j.Loras[i].Name = "";
            }
            for (int i = 0; i < j.Shots.Count; i++)
            {
                Shot s = j.Shots[i];
                if (s == null) { j.Shots[i] = new Shot(); continue; }
                if (s.Prompt == null) s.Prompt = "";
                if (s.FirstFrame == null) s.FirstFrame = "";
                if (s.Refs == null) s.Refs = new List<string>();
                if (s.RefMod == null) s.RefMod = "";
            }
        }

        public static List<HistoryEntry> Load(string path, out string err)
        {
            err = "";
            List<HistoryEntry> list = new List<HistoryEntry>();
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return list;
                string text = File.ReadAllText(path, Encoding.UTF8);
                if (text.Length == 0) return list;
                List<HistoryEntry> arr = NewJson().Deserialize<List<HistoryEntry>>(text);
                if (arr == null) return list;
                foreach (HistoryEntry h in arr)
                {
                    if (h == null) continue;
                    if (string.IsNullOrEmpty(h.Id)) h.Id = Guid.NewGuid().ToString("N");
                    if (h.CreatedAt == null) h.CreatedAt = "";
                    if (h.Mode == null) h.Mode = "";
                    if (h.Prompt == null) h.Prompt = "";
                    if (h.Status == null || h.Status.Length == 0) h.Status = "done";
                    if (h.Output == null) h.Output = "";
                    if (h.Error == null) h.Error = "";
                    Normalize(h.Job);
                    list.Add(h);
                }
            }
            catch (Exception ex)
            {
                err = "读取生成记录失败：" + ex.Message;
                list.Clear();
            }
            return list;
        }

        public static bool Save(string path, List<HistoryEntry> items, out string err)
        {
            err = "";
            try
            {
                if (string.IsNullOrEmpty(path)) { err = "生成记录路径为空"; return false; }
                List<HistoryEntry> copy = items ?? new List<HistoryEntry>();
                if (copy.Count > MaxEntries) copy = copy.GetRange(0, MaxEntries);
                string json = NewJson().Serialize(copy);
                string dir = Path.GetDirectoryName(Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                try
                {
                    if (File.Exists(path)) File.Replace(tmp, path, null);
                    else File.Move(tmp, path);
                }
                catch
                {
                    File.Copy(tmp, path, true);
                    try { File.Delete(tmp); } catch { }
                }
                return true;
            }
            catch (Exception ex)
            {
                err = ex.Message;
                return false;
            }
        }

        public static int SelfTest(Action<bool, string> check)
        {
            int fail = 0;
            Action<bool, string> ck = delegate(bool ok, string name)
            {
                if (!ok) fail++;
                if (check != null) check(ok, "HistoryStore：" + name);
            };
            string dir = Path.Combine(Path.GetTempPath(), "tela_history_selftest_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, "history.json");
                RenderJob j = new RenderJob();
                j.Mode = "ref2va";
                j.Prompt = "测试提示词\n第二行";
                j.NegPrompt = "blurry, low quality";
                j.Width = 832; j.Height = 480; j.Frames = 39; j.Steps = 4; j.Seed = 7;
                j.Loras.Add(new LoraPick("a.safetensors", 0.8));
                j.Refs.Add("ref.png");
                j.Options.Add("preview=on");
                j.Shots.Add(new Shot { Prompt = "镜一", Frames = 22 });
                j.RunId = "run-1";
                HistoryEntry h = new HistoryEntry();
                h.Id = "id-1"; h.Mode = "ref2va"; h.Prompt = j.Prompt; h.Status = "done";
                h.Output = "out.mp4"; h.Star = true; h.Seconds = 12.5; h.Job = j;
                List<HistoryEntry> list = new List<HistoryEntry>();
                list.Add(h);
                string e;
                ck(Save(file, list, out e) && e.Length == 0, "保存成功");
                List<HistoryEntry> back = Load(file, out e);
                ck(back.Count == 1 && back[0].Star, "收藏标记读回");
                ck(back.Count == 1 && back[0].Job != null && back[0].Job.Prompt == j.Prompt, "提示词读回");
                ck(back.Count == 1 && back[0].Job != null && back[0].Job.NegPrompt == "blurry, low quality", "反向提示词读回");
                ck(back.Count == 1 && back[0].Job != null && back[0].Job.Frames == 39 && back[0].Job.Seed == 7, "尺寸/步数/种子读回");
                ck(back.Count == 1 && back[0].Job != null && back[0].Job.Loras.Count == 1 && back[0].Job.Loras[0].Strength == 0.8, "LoRA 读回");
                ck(back.Count == 1 && back[0].Job != null && back[0].Job.Shots.Count == 1 && back[0].Job.Shots[0].Prompt == "镜一", "分镜读回");
                File.WriteAllText(file, "{not json", new UTF8Encoding(false));
                back = Load(file, out e);
                ck(back.Count == 0 && e.Length > 0, "坏 JSON 不抛异常且有原因");
                ck(!Save("", list, out e) && e.Length > 0, "空路径保存失败");
            }
            catch (Exception ex)
            {
                ck(false, "抛异常：" + ex.Message);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
            return fail;
        }
    }
}
