// StudioSession.cs - 上次运行状态：提示词 / 参数 / 参考素材的保存与恢复
// settings.json 记的是「这台机器的偏好」（模型、编码器、MCP…），
// session.json 记的是「上次填了什么」（提示词、步数、采样器、参考素材…）。两者分开：
// 清掉偏好不该连带清掉输入，反之亦然；升级设置结构也不会把用户输入弄丢。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace TelaStudio
{
    public partial class MainForm
    {
        static string SessionPath { get { return Path.Combine(AppInfo.DataDir, "session.json"); } }

        // 登记表：显式列出要记住的控件（编译期就能发现改名/删除），保存和恢复走同一张表
        readonly List<KeyValuePair<string, Control>> sessionCtl = new List<KeyValuePair<string, Control>>();
        readonly List<KeyValuePair<string, TextBox>> sessionIn = new List<KeyValuePair<string, TextBox>>();    // 输入文件：必须还存在
        readonly List<KeyValuePair<string, TextBox>> sessionOut = new List<KeyValuePair<string, TextBox>>();   // 输出路径：目录还在就恢复
        readonly List<SessionList> sessionLists = new List<SessionList>();
        bool sessionReady;   // 恢复完成后才允许写会话，避免启动过程中的中间状态把旧文件覆盖掉

        class SessionList
        {
            public string Key;
            public ListBox Box;
            public int Max;
        }

        void RegCtl(string key, Control c) { if (c != null) sessionCtl.Add(new KeyValuePair<string, Control>(key, c)); }
        void RegIn(string key, TextBox t) { if (t != null) sessionIn.Add(new KeyValuePair<string, TextBox>(key, t)); }
        void RegOut(string key, TextBox t) { if (t != null) sessionOut.Add(new KeyValuePair<string, TextBox>(key, t)); }
        void RegList(string key, ListBox box, int max)
        {
            if (box == null) return;
            SessionList sl = new SessionList();
            sl.Key = key; sl.Box = box; sl.Max = max;
            sessionLists.Add(sl);
        }

        /// <summary>登记要记住的控件。顺序有意义：先下拉、后数字框——下拉的联动会改数字框，后恢复才不会被覆盖。</summary>
        void RegisterSessionControls()
        {
            sessionCtl.Clear(); sessionIn.Clear(); sessionOut.Clear(); sessionLists.Clear();

            // ---- H3 通用参数 ----
            RegCtl("cboQuality", cboQuality); RegCtl("cboAspect", cboAspect);
            RegCtl("cboSampler", cboSampler); RegCtl("cboRefCache", cboRefCache);
            RegCtl("numW", numW); RegCtl("numH", numH); RegCtl("numMP", numMP);
            RegCtl("numSec", numSec); RegCtl("numSteps", numSteps); RegCtl("numSeed", numSeed);
            RegCtl("numCfg", numCfg); RegCtl("numCrf", numCrf);
            RegCtl("numVram", numVram); RegCtl("numRamLimit", numRamLimit); RegCtl("numKeyUntil", numKeyUntil);
            RegCtl("chkAspectRef", chkAspectRef); RegCtl("chkAspectFL", chkAspectFL);
            RegCtl("chkAspectImgEdit", chkAspectImgEdit); RegCtl("chkAspectVig", chkAspectVig);
            RegCtl("chkWide", chkWide); RegCtl("numWinFrames", numWinFrames);
            RegCtl("numWinOverlap", numWinOverlap); RegCtl("cboWinBlend", cboWinBlend);

            // ---- 提示词（各模式分开记）----
            RegCtl("txtPromptRef", txtPromptRef); RegCtl("txtPromptFL", txtPromptFL);
            RegCtl("txtPromptImg", txtPromptImg); RegCtl("txtPromptVig", txtPromptVig);
            RegCtl("txtPromptInp", txtPromptInp); RegCtl("txtBoardPrompt", txtBoardPrompt);

            // ---- 其它文本 ----
            RegCtl("txtVigPins", txtVigPins); RegCtl("txtPins", txtPins);
            RegCtl("txtAudioWin", txtAudioWin); RegCtl("txtNameTemplate", txtNameTemplate);

            // ---- 局部重绘 / 分镜 ----
            RegCtl("numDenoise", numDenoise); RegCtl("chkFaceFix", chkFaceFix); RegCtl("chkDiffDiff", chkDiffDiff);
            RegCtl("numShotSec", numShotSec); RegCtl("chkShotChain", chkShotChain);
            RegCtl("chkNativeShots", chkNativeShots); RegCtl("cboShotRefMod", cboShotRefMod);

            // ---- 高级选项 ----
            RegCtl("cboStepCache", cboStepCache); RegCtl("cboRefScale", cboRefScale);
            RegCtl("cboPixFmt", cboPixFmt); RegCtl("cboSparkReblock", cboSparkReblock);
            RegCtl("cboSpectral", cboSpectral); RegCtl("cboVideoCodec", cboVideoCodec);
            RegCtl("numGpuLimit", numGpuLimit); RegCtl("numStepThresh", numStepThresh);
            RegCtl("numIdleUnload", numIdleUnload);
            RegCtl("chkSwigluOff", chkSwigluOff); RegCtl("chkPromptOnly", chkPromptOnly);
            RegCtl("chkStartFree", chkStartFree);

            // ---- 控制页 / 放大页 ----
            RegCtl("chkCtrlOn", chkCtrlOn);
            RegCtl("numCtrlStrength", numCtrlStrength); RegCtl("numCtrlStart", numCtrlStart); RegCtl("numCtrlEnd", numCtrlEnd);
            RegCtl("chkUpDetail", chkUpDetail); RegCtl("chkUpChunk", chkUpChunk);
            RegCtl("numUpInterval", numUpInterval); RegCtl("numUpChunkSec", numUpChunkSec);

            // ---- MAGI-2 页：先下拉后数字框 ----
            RegCtl("cboMagiMode", cboMagiMode); RegCtl("cboMagiRes", cboMagiRes);
            RegCtl("cboMagiAspect", cboMagiAspect); RegCtl("cboMagiFps", cboMagiFps);
            RegCtl("numMagiW", numMagiW); RegCtl("numMagiH", numMagiH);
            RegCtl("numMagiSec", numMagiSec); RegCtl("numMagiSteps", numMagiSteps);
            RegCtl("numMagiSeed", numMagiSeed); RegCtl("numMagiVram", numMagiVram); RegCtl("numMagiRam", numMagiRam);
            RegCtl("chkMagiAudio", chkMagiAudio); RegCtl("chkMagiSpark", chkMagiSpark);
            RegCtl("chkMagiPreview", chkMagiPreview);
            RegCtl("cboMagiLora", cboMagiLora); RegCtl("txtMagiPrompt", txtMagiPrompt);
            // Refiner 二采：开关/倍率/强度/三个路径都记住（路径是配置不是素材，目录没了也照原样恢复）
            RegCtl("chkMagiRefiner", chkMagiRefiner); RegCtl("cboMagiRefScale", cboMagiRefScale);
            RegCtl("numMagiRefNoise", numMagiRefNoise); RegCtl("chkMagiRefAuto", chkMagiRefAuto);
            RegCtl("txtMagiRefDir", txtMagiRefDir); RegCtl("txtMagiRefLoraDir", txtMagiRefLoraDir);
            RegCtl("txtMagiRefPython", txtMagiRefPython);

            // ---- 素材路径 ----
            RegIn("txtFirst", txtFirst); RegIn("txtLast", txtLast); RegIn("txtVigSrc", txtVigSrc);
            RegIn("txtCanvas", txtCanvas); RegIn("txtMask", txtMask); RegIn("txtBoardFirst", txtBoardFirst);
            RegIn("txtControlPath", txtControlPath); RegIn("txtUpscaleIn", txtUpscaleIn);
            RegIn("txtMagiVideo", txtMagiVideo); RegIn("txtMagiAudioRef", txtMagiAudioRef);
            RegOut("txtUpscaleOut", txtUpscaleOut);

            // ---- 参考素材列表（上限和界面一致）----
            RegList("refs", lstRefs, 9); RegList("ref_videos", lstRefVideos, 16); RegList("ref_audios", lstRefAudios, 16);
            RegList("img_refs", lstImgRefs, 4); RegList("vig_refs", lstVigRefs, 2);
        }

        /// <summary>把一组控件拍成字典（抽成静态函数，自检直接测它）。</summary>
        internal static Dictionary<string, object> SnapshotControls(IEnumerable<KeyValuePair<string, Control>> list)
        {
            Dictionary<string, object> ui = new Dictionary<string, object>(StringComparer.Ordinal);
            if (list == null) return ui;
            foreach (KeyValuePair<string, Control> kv in list)
            {
                Control c = kv.Value;
                if (c == null || c.IsDisposed) continue;
                if (c is NumericUpDown) ui[kv.Key] = (double)((NumericUpDown)c).Value;
                else if (c is ComboBox)
                {
                    ComboBox cb = (ComboBox)c;
                    ui[kv.Key + "#t"] = cb.SelectedItem == null ? "" : cb.SelectedItem.ToString();
                    ui[kv.Key + "#i"] = cb.SelectedIndex;
                }
                else if (c is CheckBox) ui[kv.Key] = ((CheckBox)c).Checked;
                else if (c is TextBox) ui[kv.Key] = ((TextBox)c).Text;
            }
            return ui;
        }

        /// <summary>把字典套回控件；越界/不存在的值一律跳过并保持默认。返回成功恢复的项数。</summary>
        internal static int RestoreControls(IEnumerable<KeyValuePair<string, Control>> list, IDictionary<string, object> ui, Action<string> warn)
        {
            int n = 0;
            if (list == null || ui == null) return 0;
            foreach (KeyValuePair<string, Control> kv in list)
            {
                Control c = kv.Value;
                if (c == null || c.IsDisposed) continue;
                object v;
                try
                {
                    if (c is NumericUpDown)
                    {
                        if (!ui.TryGetValue(kv.Key, out v) || v == null) continue;
                        NumericUpDown num = (NumericUpDown)c;
                        decimal dv = Convert.ToDecimal(v, CultureInfo.InvariantCulture);
                        if (dv < num.Minimum) dv = num.Minimum;
                        if (dv > num.Maximum) dv = num.Maximum;
                        num.Value = dv; n++;
                    }
                    else if (c is ComboBox)
                    {
                        ComboBox cb = (ComboBox)c;
                        string t = ui.ContainsKey(kv.Key + "#t") && ui[kv.Key + "#t"] != null ? ui[kv.Key + "#t"].ToString() : null;
                        int idx = -1;
                        if (ui.ContainsKey(kv.Key + "#i") && ui[kv.Key + "#i"] != null)
                            try { idx = Convert.ToInt32(ui[kv.Key + "#i"], CultureInfo.InvariantCulture); } catch { idx = -1; }
                        if (!string.IsNullOrEmpty(t) && SelectByText(cb, t)) { n++; continue; }
                        if (idx >= 0 && idx < cb.Items.Count) { cb.SelectedIndex = idx; n++; }
                        else if (t != null && warn != null) warn("上次的选项「" + t + "」不在本机，已保持默认");
                    }
                    else if (c is CheckBox)
                    {
                        if (!ui.TryGetValue(kv.Key, out v) || v == null) continue;
                        ((CheckBox)c).Checked = Convert.ToBoolean(v, CultureInfo.InvariantCulture); n++;
                    }
                    else if (c is TextBox)
                    {
                        if (!ui.TryGetValue(kv.Key, out v) || v == null) continue;
                        ((TextBox)c).Text = v.ToString(); n++;
                    }
                }
                catch { }
            }
            return n;
        }

        void SaveSession()
        {
            if (!sessionReady) return;
            try
            {
                Dictionary<string, object> d = new Dictionary<string, object>(StringComparer.Ordinal);
                d["ui"] = SnapshotControls(sessionCtl);

                Dictionary<string, object> paths = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, TextBox> kv in sessionIn)
                    if (kv.Value != null && !kv.Value.IsDisposed) paths[kv.Key] = kv.Value.Text;
                foreach (KeyValuePair<string, TextBox> kv in sessionOut)
                    if (kv.Value != null && !kv.Value.IsDisposed) paths[kv.Key] = kv.Value.Text;
                d["paths"] = paths;

                Dictionary<string, object> lists = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (SessionList sl in sessionLists)
                {
                    if (sl.Box == null || sl.Box.IsDisposed) continue;
                    List<object> a = new List<object>();
                    foreach (object o in sl.Box.Items) if (o != null) a.Add(o.ToString());
                    lists[sl.Key] = a.ToArray();
                }
                d["lists"] = lists;

                List<object> mi = new List<object>();
                foreach (string f in magi2Images) if (!string.IsNullOrEmpty(f)) mi.Add(f);
                d["magi2_images"] = mi.ToArray();
                d["neg_prompt"] = promptNeg ?? "";

                string err;
                SettingsStore.Save(SessionPath, d, out err);
            }
            catch { }
        }

        /// <summary>启动时把上次填的东西套回来。素材文件不在了就跳过，不把界面指向已删除的文件。</summary>
        void ApplySession()
        {
            bool prev = suppressSettingsSave;
            suppressSettingsSave = true;
            try
            {
                RegisterSessionControls();
                Dictionary<string, object> d = SettingsStore.Load(SessionPath);
                if (d.Count == 0) return;   // 第一次运行：保持默认

                object uiObj, pathObj, listObj, miObj, negObj;
                Dictionary<string, object> ui = d.TryGetValue("ui", out uiObj) ? uiObj as Dictionary<string, object> : null;
                int n = RestoreControls(sessionCtl, ui, delegate(string m) { Log("会话恢复：" + m); });

                int miss = 0;
                Dictionary<string, object> paths = d.TryGetValue("paths", out pathObj) ? pathObj as Dictionary<string, object> : null;
                if (paths != null)
                {
                    foreach (KeyValuePair<string, TextBox> kv in sessionIn)
                    {
                        object v;
                        if (kv.Value == null || kv.Value.IsDisposed || !paths.TryGetValue(kv.Key, out v) || v == null) continue;
                        string p = v.ToString();
                        if (p.Length == 0) continue;
                        if (!File.Exists(p)) { miss++; continue; }
                        kv.Value.Text = p;
                    }
                    foreach (KeyValuePair<string, TextBox> kv in sessionOut)
                    {
                        object v;
                        if (kv.Value == null || kv.Value.IsDisposed || !paths.TryGetValue(kv.Key, out v) || v == null) continue;
                        string p = v.ToString();
                        if (p.Length == 0) continue;
                        string dir = Path.GetDirectoryName(p);
                        if (!File.Exists(p) && (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))) { miss++; continue; }
                        kv.Value.Text = p;
                    }
                }

                Dictionary<string, object> lists = d.TryGetValue("lists", out listObj) ? listObj as Dictionary<string, object> : null;
                if (lists != null)
                {
                    foreach (SessionList sl in sessionLists)
                    {
                        if (sl.Box == null || sl.Box.IsDisposed) continue;
                        object arrObj;
                        if (!lists.TryGetValue(sl.Key, out arrObj) || arrObj == null) continue;
                        System.Collections.IEnumerable arr = arrObj as System.Collections.IEnumerable;
                        if (arr == null || arrObj is string) continue;
                        sl.Box.Items.Clear();
                        int cnt = 0;
                        foreach (object o in arr)
                        {
                            if (o == null) continue;
                            string p = o.ToString();
                            if (p.Length == 0) continue;
                            if (!File.Exists(p)) { miss++; continue; }
                            if (cnt >= sl.Max) break;
                            sl.Box.Items.Add(p); cnt++;
                        }
                    }
                }

                if (d.TryGetValue("magi2_images", out miObj) && miObj != null)
                {
                    System.Collections.IEnumerable arr = miObj as System.Collections.IEnumerable;
                    if (arr != null && !(miObj is string))
                    {
                        magi2Images.Clear();
                        foreach (object o in arr)
                        {
                            if (o == null) continue;
                            string p = o.ToString();
                            if (p.Length == 0) continue;
                            if (!File.Exists(p)) { miss++; continue; }
                            if (magi2Images.Count >= 4) break;
                            if (!magi2Images.Contains(p)) magi2Images.Add(p);
                        }
                    }
                }

                if (d.TryGetValue("neg_prompt", out negObj) && negObj != null) SetNegPrompt(negObj.ToString());

                try { RefreshRefHint(); } catch { }
                try { RefreshMagi2ImageList(); } catch { }
                try { UpdateMagi2AuxLabels(); } catch { }
                try { RefreshLoraHint(); } catch { }

                Log("已恢复上次运行的参数（" + n + " 项"
                    + (miss > 0 ? "；" + miss + " 个素材文件已不在本机，已跳过" : "") + "）");
            }
            catch { }
            finally { suppressSettingsSave = prev; sessionReady = true; }
        }
    }
}
