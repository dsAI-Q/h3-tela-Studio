// StudioPresetPage.cs - 预设中心 + 参数回放
// 逻辑层在 PresetStore.cs（存取 / ComfyUI 工作流解析 / 成片元数据读取），这里只做界面。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace TelaStudio
{
    public partial class MainForm
    {
        TabPage tabPreset;
        ListBox lstPresets;
        TextBox txtPresetName;
        Label lblPresetInfo;

        string PresetDir { get { return Path.Combine(AppInfo.DataDir, "presets"); } }

        void BuildPresetTab()
        {
            tabPreset = new SmokeTabPage("预设中心");
            tabPreset.BackColor = Color.White;
            tabs.TabPages.Add(tabPreset);

            Label t = new Label();
            t.Text = "把当前参数存成预设，下次一键套回；也能从 ComfyUI 工作流或成片里把参数读回来。";
            t.SetBounds(12, 8, 980, 20);
            tabPreset.Controls.Add(t);

            Label n1 = new Label(); n1.Text = "预设名"; n1.SetBounds(12, 40, 60, 20);
            tabPreset.Controls.Add(n1);
            txtPresetName = new TextBox(); txtPresetName.SetBounds(72, 38, 300, 24);
            tabPreset.Controls.Add(txtPresetName);

            Button bSave = new Button(); bSave.Text = "把当前参数存成预设"; bSave.SetBounds(382, 37, 160, 26);
            bSave.Click += delegate { SaveCurrentAsPreset(); };
            tabPreset.Controls.Add(bSave);

            Button bComfy = new Button(); bComfy.Text = "从 ComfyUI 工作流导入…"; bComfy.SetBounds(550, 37, 180, 26);
            bComfy.Click += delegate { ImportComfyWorkflow(); };
            tabPreset.Controls.Add(bComfy);

            Button bReplay = new Button(); bReplay.Text = "从成片读回参数…"; bReplay.SetBounds(738, 37, 150, 26);
            bReplay.Click += delegate { ReplayFromOutput(); };
            tabPreset.Controls.Add(bReplay);

            lstPresets = new ListBox();
            lstPresets.SetBounds(12, 72, 420, 188);
            lstPresets.HorizontalScrollbar = true;
            lstPresets.SelectedIndexChanged += delegate { ShowPresetInfo(); };
            tabPreset.Controls.Add(lstPresets);

            Button bLoad = new Button(); bLoad.Text = "套用选中预设"; bLoad.SetBounds(12, 266, 130, 28);
            bLoad.Click += delegate { LoadSelectedPreset(); };
            tabPreset.Controls.Add(bLoad);

            Button bDel = new Button(); bDel.Text = "删除"; bDel.SetBounds(150, 266, 80, 28);
            bDel.Click += delegate { DeleteSelectedPreset(); };
            tabPreset.Controls.Add(bDel);

            Button bOpen = new Button(); bOpen.Text = "打开预设文件夹"; bOpen.SetBounds(238, 266, 130, 28);
            bOpen.Click += delegate
            {
                try { Directory.CreateDirectory(PresetDir); Process.Start("explorer.exe", "\"" + PresetDir + "\""); }
                catch (Exception ex) { Log("打不开预设文件夹：" + ex.Message); }
            };
            tabPreset.Controls.Add(bOpen);

            Button bRefresh = new Button(); bRefresh.Text = "刷新"; bRefresh.SetBounds(376, 266, 56, 28);
            bRefresh.Click += delegate { RefreshPresetList(); };
            tabPreset.Controls.Add(bRefresh);

            lblPresetInfo = new Label();
            lblPresetInfo.ForeColor = Color.FromArgb(60, 80, 80);
            lblPresetInfo.SetBounds(448, 72, 550, 222);
            tabPreset.Controls.Add(lblPresetInfo);

            Label tail = new Label();
            tail.ForeColor = Color.Gray;
            tail.SetBounds(12, 302, 990, 34);
            tail.Text = "预设只存参数、不存参考图和输出路径。套用后仍要自己选参考素材再点「开始生成」。\r\n"
                + "从成片读回参数依赖引擎写进 PNG / MP4 的元数据；旧版本成片没有元数据，会提示读不到。";
            tabPreset.Controls.Add(tail);

            RefreshPresetList();
        }

        // ---------------- 列表 ----------------

        void RefreshPresetList()
        {
            if (lstPresets == null) return;
            object keep = lstPresets.SelectedItem;
            lstPresets.Items.Clear();
            try
            {
                if (Directory.Exists(PresetDir))
                    foreach (string f in Directory.GetFiles(PresetDir, "*.json"))
                        lstPresets.Items.Add(Path.GetFileNameWithoutExtension(f));
            }
            catch (Exception ex) { Log("读预设列表失败：" + ex.Message); }
            if (keep != null && lstPresets.Items.Contains(keep)) lstPresets.SelectedItem = keep;
            ShowPresetInfo();
        }

        string SelectedPresetPath()
        {
            if (lstPresets == null || lstPresets.SelectedItem == null) return "";
            return Path.Combine(PresetDir, lstPresets.SelectedItem.ToString() + ".json");
        }

        void ShowPresetInfo()
        {
            if (lblPresetInfo == null) return;
            string path = SelectedPresetPath();
            if (path.Length == 0) { lblPresetInfo.Text = "（没选预设）"; return; }
            string err;
            Dictionary<string, object> f = PresetStore.Load(path, out err);
            if (f == null) { lblPresetInfo.Text = "读不了这个预设：" + err; return; }
            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<string, object> kv in f)
            {
                string v = kv.Value == null ? "" : kv.Value.ToString();
                if (v.Length > 60) v = v.Substring(0, 60) + "…";
                sb.AppendLine(kv.Key + " = " + v);
            }
            lblPresetInfo.Text = sb.ToString();
        }

        // ---------------- 收集 / 套用 ----------------

        static void Put(Dictionary<string, object> d, string k, object v) { d[k] = v; }

        /// <summary>把界面当前参数收成一个字典（只收能跨会话复现的，参考素材/输出路径不收）。</summary>
        Dictionary<string, object> CollectPresetFields()
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            Put(d, "mode", CurrentMode());
            Put(d, "prompt", PromptFor(CurrentMode()));
            Put(d, "prompt_neg", promptNeg ?? "");
            Put(d, "width", (int)numW.Value);
            Put(d, "height", (int)numH.Value);
            Put(d, "frames", (int)Math.Round((double)numSec.Value * 24));
            Put(d, "steps", (int)numSteps.Value);
            Put(d, "seed", (int)numSeed.Value);
            Put(d, "sampler", SamplerName());
            Put(d, "cfg", (double)numCfg.Value);
            Put(d, "crf", (int)numCrf.Value);
            Put(d, "checkpoint", cboCkpt.SelectedItem == null ? "" : cboCkpt.SelectedItem.ToString());
            Put(d, "lora", cboLora.SelectedIndex > 0 && cboLora.SelectedItem != null ? cboLora.SelectedItem.ToString() : "");
            if (cboRefMod != null) Put(d, "refmod", cboRefMod.SelectedIndex > 0 && cboRefMod.SelectedItem != null ? cboRefMod.SelectedItem.ToString() : "");
            if (numRefModStrength != null) Put(d, "refmod_strength", (double)numRefModStrength.Value);
            Put(d, "ref_cache", cboRefCache.SelectedIndex <= 0 ? "" : cboRefCache.SelectedItem.ToString());
            Put(d, "vram_mb", (int)numVram.Value);
            Put(d, "wide", chkWide.Checked);
            Put(d, "win_frames", (int)numWinFrames.Value);
            Put(d, "win_overlap", (int)numWinOverlap.Value);
            Put(d, "win_blend", cboWinBlend.SelectedItem == null ? "auto" : cboWinBlend.SelectedItem.ToString());

            if (numGpuLimit != null) Put(d, "gpu_limit", (int)numGpuLimit.Value);
            if (chkSwigluOff != null) Put(d, "swiglu_off", chkSwigluOff.Checked);
            if (cboSparkReblock != null) Put(d, "spark_reblock", cboSparkReblock.SelectedIndex > 0 ? cboSparkReblock.SelectedItem.ToString() : "");
            if (cboStepCache != null) Put(d, "step_cache", cboStepCache.SelectedIndex > 0 ? cboStepCache.SelectedItem.ToString() : "");
            if (numStepThresh != null) Put(d, "step_cache_thresh", (double)numStepThresh.Value);
            if (cboRefScale != null) Put(d, "ref_scale", cboRefScale.SelectedIndex > 0 ? cboRefScale.SelectedItem.ToString() : "");
            if (chkPromptOnly != null) Put(d, "prompt_only", chkPromptOnly.Checked);
            if (txtPins != null) Put(d, "pins", txtPins.Text.Trim());
            if (txtAudioWin != null) Put(d, "audio_window", txtAudioWin.Text.Trim());
            if (cboPixFmt != null) Put(d, "pix_fmt", cboPixFmt.SelectedIndex == 1 ? "yuv444p" : "");
            if (txtNameTemplate != null) Put(d, "name_template", txtNameTemplate.Text.Trim());
            if (cboTextEnc != null) Put(d, "text_encoder", cboTextEnc.SelectedIndex > 0 && cboTextEnc.SelectedItem != null ? cboTextEnc.SelectedItem.ToString() : "");
            if (cboPlatoKey != null) Put(d, "plato_key", cboPlatoKey.SelectedIndex > 0 && cboPlatoKey.SelectedItem != null ? cboPlatoKey.SelectedItem.ToString() : "");
            if (cboSpectral != null) Put(d, "spectral", cboSpectral.SelectedIndex > 0 ? (cboSpectral.SelectedIndex == 1 ? "on" : "speed") : "");
            if (cboVideoCodec != null) Put(d, "video_codec", cboVideoCodec.SelectedIndex > 0 ? (cboVideoCodec.SelectedIndex == 1 ? "h264_nvenc" : "auto") : "");
            if (numIdleUnload != null) Put(d, "idle_unload_seconds", (int)numIdleUnload.Value);
            if (chkStartFree != null) Put(d, "start_free", chkStartFree.Checked);
            if (chkPreview != null) Put(d, "preview", chkPreview.Checked);

            if (chkCtrlOn != null)
            {
                Put(d, "ctrl_on", chkCtrlOn.Checked);
                Put(d, "ctrl_model", cboControlModel == null || cboControlModel.SelectedItem == null ? "" : cboControlModel.SelectedItem.ToString());
                Put(d, "ctrl_path", txtControlPath == null ? "" : txtControlPath.Text.Trim());
                Put(d, "ctrl_strength", (double)numCtrlStrength.Value);
                Put(d, "ctrl_start", (double)numCtrlStart.Value);
                Put(d, "ctrl_end", (double)numCtrlEnd.Value);
            }
            return d;
        }

        static int GetInt(IDictionary<string, object> f, string k, int def)
        {
            if (f == null || !f.ContainsKey(k) || f[k] == null) return def;
            try { return Convert.ToInt32(f[k], CultureInfo.InvariantCulture); } catch { return def; }
        }

        static double GetDbl(IDictionary<string, object> f, string k, double def)
        {
            if (f == null || !f.ContainsKey(k) || f[k] == null) return def;
            try { return Convert.ToDouble(f[k], CultureInfo.InvariantCulture); } catch { return def; }
        }

        static bool GetBool(IDictionary<string, object> f, string k, bool def)
        {
            if (f == null || !f.ContainsKey(k) || f[k] == null) return def;
            if (f[k] is bool) return (bool)f[k];
            try { return Convert.ToBoolean(f[k], CultureInfo.InvariantCulture); } catch { return def; }
        }

        static string GetText(IDictionary<string, object> f, string k, string def)
        {
            if (f == null || !f.ContainsKey(k) || f[k] == null) return def;
            return f[k].ToString();
        }

        static void SetNum(NumericUpDown n, double v)
        {
            if (n == null) return;
            if (v < (double)n.Minimum) v = (double)n.Minimum;
            if (v > (double)n.Maximum) v = (double)n.Maximum;
            try { n.Value = (decimal)v; } catch { }
        }

        /// <summary>按名字在下拉里选中；没有就保持原样并返回 false（不猜）。</summary>
        static bool SelectByText(ComboBox c, string want)
        {
            if (c == null || string.IsNullOrEmpty(want)) return false;
            for (int i = 0; i < c.Items.Count; i++)
            {
                if (string.Equals(c.Items[i].ToString(), want, StringComparison.OrdinalIgnoreCase))
                {
                    c.SelectedIndex = i;
                    return true;
                }
            }
            return false;
        }

        /// <summary>把字典套回界面。只动字典里出现的键；下拉里没有的值保持原样并记一笔提示。</summary>
        void ApplyPresetFields(IDictionary<string, object> f, string source)
        {
            if (f == null) return;
            List<string> missed = new List<string>();

            string prompt = GetText(f, "prompt", null);
            if (prompt != null)
            {
                TextBox pb = PromptBoxForMode(CurrentMode());
                if (pb != null) pb.Text = prompt;
            }
            if (f.ContainsKey("prompt_neg")) SetNegPrompt(GetText(f, "prompt_neg", ""));
            if (f.ContainsKey("width")) SetNum(numW, GetInt(f, "width", (int)numW.Value));
            if (f.ContainsKey("height")) SetNum(numH, GetInt(f, "height", (int)numH.Value));
            if (f.ContainsKey("frames"))
            {
                double sec = Core.FramesToSeconds(GetInt(f, "frames", 0));
                if (sec > 0) SetNum(numSec, sec);
            }
            if (f.ContainsKey("steps")) SetNum(numSteps, GetInt(f, "steps", (int)numSteps.Value));
            if (f.ContainsKey("seed")) SetNum(numSeed, GetInt(f, "seed", (int)numSeed.Value));
            if (f.ContainsKey("cfg")) SetNum(numCfg, GetDbl(f, "cfg", (double)numCfg.Value));
            if (f.ContainsKey("crf")) SetNum(numCrf, GetInt(f, "crf", (int)numCrf.Value));

            string smp = GetText(f, "sampler", null);
            if (smp != null)
            {
                // 引擎只认 lcm / euler / piflow；认不出来就保留当前选择并明说
                int idx = smp.Equals("euler", StringComparison.OrdinalIgnoreCase) ? 1
                        : smp.Equals("piflow", StringComparison.OrdinalIgnoreCase) ? 2
                        : smp.Equals("lcm", StringComparison.OrdinalIgnoreCase) ? 0 : -1;
                if (idx >= 0) cboSampler.SelectedIndex = idx;
                else missed.Add("采样器 " + smp);
            }
            if (f.ContainsKey("checkpoint"))
            {
                string ck = GetText(f, "checkpoint", "");
                if (ck.Length > 0 && !SelectByText(cboCkpt, ck)) missed.Add("权重 " + ck);
            }
            if (f.ContainsKey("lora"))
            {
                string lr = GetText(f, "lora", "");
                if (lr.Length == 0) cboLora.SelectedIndex = 0;
                else if (!SelectByText(cboLora, lr)) missed.Add("LoRA " + lr);
            }
            if (f.ContainsKey("refmod") && cboRefMod != null)
            {
                string rm = GetText(f, "refmod", "");
                if (rm.Length == 0) cboRefMod.SelectedIndex = 0;
                else if (!SelectByText(cboRefMod, rm)) missed.Add("RefMod " + rm);
            }
            if (f.ContainsKey("refmod_strength")) SetNum(numRefModStrength, GetDbl(f, "refmod_strength", 1.0));
            if (f.ContainsKey("vram_mb")) SetNum(numVram, GetInt(f, "vram_mb", 0));
            if (f.ContainsKey("wide")) chkWide.Checked = GetBool(f, "wide", false);
            if (f.ContainsKey("win_frames")) SetNum(numWinFrames, GetInt(f, "win_frames", (int)numWinFrames.Value));
            if (f.ContainsKey("win_overlap")) SetNum(numWinOverlap, GetInt(f, "win_overlap", (int)numWinOverlap.Value));

            if (f.ContainsKey("gpu_limit")) SetNum(numGpuLimit, GetInt(f, "gpu_limit", 0));
            if (f.ContainsKey("swiglu_off") && chkSwigluOff != null) chkSwigluOff.Checked = GetBool(f, "swiglu_off", false);
            if (f.ContainsKey("spark_reblock") && cboSparkReblock != null)
            {
                string v = GetText(f, "spark_reblock", "");
                if (v.Length == 0) cboSparkReblock.SelectedIndex = 0;
                else if (!SelectByText(cboSparkReblock, v)) missed.Add("spark 分块复用 " + v);
            }
            if (f.ContainsKey("step_cache") && cboStepCache != null)
            {
                string v = GetText(f, "step_cache", "");
                if (v.Length == 0) cboStepCache.SelectedIndex = 0;
                else if (!SelectByText(cboStepCache, v)) missed.Add("步进缓存 " + v);
            }
            if (f.ContainsKey("step_cache_thresh")) SetNum(numStepThresh, GetDbl(f, "step_cache_thresh", 0.30));
            if (f.ContainsKey("ref_scale") && cboRefScale != null)
            {
                string v = GetText(f, "ref_scale", "");
                cboRefScale.SelectedIndex = v == "match" ? 1 : (v == "max" ? 2 : 0);
            }
            if (f.ContainsKey("prompt_only") && chkPromptOnly != null) chkPromptOnly.Checked = GetBool(f, "prompt_only", false);
            if (f.ContainsKey("pins") && txtPins != null) txtPins.Text = GetText(f, "pins", "");
            if (f.ContainsKey("audio_window") && txtAudioWin != null) txtAudioWin.Text = GetText(f, "audio_window", "");
            if (f.ContainsKey("pix_fmt") && cboPixFmt != null)
                cboPixFmt.SelectedIndex = GetText(f, "pix_fmt", "") == "yuv444p" ? 1 : 0;
            if (f.ContainsKey("name_template") && txtNameTemplate != null) txtNameTemplate.Text = GetText(f, "name_template", "");
            if (f.ContainsKey("spectral") && cboSpectral != null)
            {
                string v = GetText(f, "spectral", "");
                cboSpectral.SelectedIndex = v == "on" ? 1 : (v == "speed" ? 2 : 0);
            }
            if (f.ContainsKey("video_codec") && cboVideoCodec != null)
            {
                string v = GetText(f, "video_codec", "");
                cboVideoCodec.SelectedIndex = v == "h264_nvenc" ? 1 : (v == "auto" ? 2 : 0);
            }
            if (f.ContainsKey("idle_unload_seconds")) SetNum(numIdleUnload, GetInt(f, "idle_unload_seconds", 0));
            if (f.ContainsKey("start_free") && chkStartFree != null) chkStartFree.Checked = GetBool(f, "start_free", false);
            if (f.ContainsKey("preview") && chkPreview != null) chkPreview.Checked = GetBool(f, "preview", false);

            if (f.ContainsKey("ctrl_on") && chkCtrlOn != null) chkCtrlOn.Checked = GetBool(f, "ctrl_on", false);
            if (f.ContainsKey("ctrl_path") && txtControlPath != null) txtControlPath.Text = GetText(f, "ctrl_path", "");
            if (f.ContainsKey("ctrl_strength")) SetNum(numCtrlStrength, GetDbl(f, "ctrl_strength", 1.0));
            if (f.ContainsKey("ctrl_start")) SetNum(numCtrlStart, GetDbl(f, "ctrl_start", 0.0));
            if (f.ContainsKey("ctrl_end")) SetNum(numCtrlEnd, GetDbl(f, "ctrl_end", 1.0));

            UpdateSizeLabel();
            RefreshLoraHint();
            RefreshFps();

            string mode = GetText(f, "mode", "");
            if (mode.Length > 0 && mode != CurrentMode())
                Log("提醒：这份参数是「" + mode + "」页存的，当前在「" + CurrentMode() + "」页；参数已套上，但参考素材要自己重选。");
            if (missed.Count > 0)
                Log("这几项本机下拉里没有，保持原样：" + string.Join("、", missed.ToArray()));
            Log("已套用参数（来源：" + source + "）");
        }

        // ---------------- 动作 ----------------

        void SaveCurrentAsPreset()
        {
            string name = txtPresetName == null ? "" : txtPresetName.Text.Trim();
            if (name.Length == 0) { MessageBox.Show(this, "先给预设起个名字", "提示"); return; }
            foreach (char c in Path.GetInvalidFileNameChars())
                if (name.IndexOf(c) >= 0) { MessageBox.Show(this, "名字里有不能用作文件名的字符：" + c, "提示"); return; }
            try { Directory.CreateDirectory(PresetDir); } catch (Exception ex) { MessageBox.Show(this, "建预设目录失败：" + ex.Message, "提示"); return; }
            string path = Path.Combine(PresetDir, name + ".json");
            if (File.Exists(path))
            {
                DialogResult dr = MessageBox.Show(this, "已经有一份叫「" + name + "」的预设，覆盖它？", "确认",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (dr != DialogResult.Yes) return;
            }
            string err;
            if (!PresetStore.Save(path, CollectPresetFields(), out err))
            {
                MessageBox.Show(this, "存预设失败：" + err, "提示");
                return;
            }
            Log("已存预设：" + path);
            RefreshPresetList();
            if (lstPresets.Items.Contains(name)) lstPresets.SelectedItem = name;
        }

        void LoadSelectedPreset()
        {
            string path = SelectedPresetPath();
            if (path.Length == 0) { MessageBox.Show(this, "先在左边选一个预设", "提示"); return; }
            string err;
            Dictionary<string, object> f = PresetStore.Load(path, out err);
            if (f == null) { MessageBox.Show(this, "读不了这个预设：" + err, "提示"); return; }
            ApplyPresetFields(f, Path.GetFileName(path));
        }

        void DeleteSelectedPreset()
        {
            string path = SelectedPresetPath();
            if (path.Length == 0) { MessageBox.Show(this, "先在左边选一个预设", "提示"); return; }
            DialogResult dr = MessageBox.Show(this, "删掉预设「" + Path.GetFileNameWithoutExtension(path) + "」？\r\n（只删这个 json 文件，不动任何成片）",
                "确认", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (dr != DialogResult.Yes) return;
            try { File.Delete(path); Log("已删预设：" + path); }
            catch (Exception ex) { MessageBox.Show(this, "删不掉：" + ex.Message, "提示"); }
            RefreshPresetList();
        }

        void ImportComfyWorkflow()
        {
            OpenFileDialog d = new OpenFileDialog();
            d.Filter = "ComfyUI 工作流|*.json|所有文件|*.*";
            d.Title = "选 ComfyUI 导出的工作流（API 格式）";
            if (d.ShowDialog(this) != DialogResult.OK) return;
            string err;
            Dictionary<string, object> f = PresetStore.FromComfyJson(File.ReadAllText(d.FileName, Encoding.UTF8), out err);
            if (f == null) { MessageBox.Show(this, "这个工作流读不出参数：" + err, "提示"); return; }
            ApplyPresetFields(f, Path.GetFileName(d.FileName));
            MessageBox.Show(this, "已从工作流读出 " + f.Count + " 项参数并套到界面上。\r\n\r\n"
                + "权重 / LoRA / RefMod 名字对不上本机下拉的话会保持原样（详情看日志）。", "导入完成");
        }

        void ReplayFromOutput()
        {
            OpenFileDialog d = new OpenFileDialog();
            d.Filter = "成片或图片|*.mp4;*.mov;*.webm;*.mkv;*.png;*.jpg;*.jpeg;*.webp;*.safetensors|所有文件|*.*";
            d.Title = "选一个 tela 生成的成片 / 图片";
            try { d.InitialDirectory = Path.Combine(AppInfo.AppDir, "output"); } catch { }
            if (d.ShowDialog(this) != DialogResult.OK) return;
            string err;
            Dictionary<string, object> meta = PresetStore.ReadOutputMetadata(d.FileName, EnvFixer.FindFfprobe(), out err);
            if (meta == null)
            {
                MessageBox.Show(this, "这个文件里读不到参数：" + err + "\r\n\r\n"
                    + "只有引擎写进元数据的成片才能回放；更早的成片没有。", "读不到参数");
                return;
            }
            ApplyPresetFields(meta, Path.GetFileName(d.FileName));
            MessageBox.Show(this, "已从成片读出参数并套到界面上（详情看日志）。", "回放完成");
        }
    }
}
