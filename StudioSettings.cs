// StudioSettings.cs - 记住上次选择的模型/LoRA/编码器/预览/MCP 设置
// 设置写在 data\settings.json。模型目录和 LoRA 是本轮用户点名要记的；
// 另外顺手记住 MCP 开关/端口/允许目录、预览复选框、文本编码器、RefMod、ControlNet、放大模型。
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;

namespace TelaStudio
{
    public partial class MainForm
    {
        Dictionary<string, object> savedSettings = new Dictionary<string, object>(StringComparer.Ordinal);
        readonly Dictionary<string, string> ckptByMode = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool settingsLoaded;
        bool suppressSettingsSave;
        bool mcpAutoStartPending;

        static string SetStr(IDictionary<string, object> d, string k, string def)
        {
            if (d == null || !d.ContainsKey(k) || d[k] == null) return def;
            return d[k].ToString();
        }

        static int SetInt(IDictionary<string, object> d, string k, int def)
        {
            if (d == null || !d.ContainsKey(k) || d[k] == null) return def;
            try { return Convert.ToInt32(d[k], System.Globalization.CultureInfo.InvariantCulture); }
            catch { return def; }
        }

        static bool SetBool(IDictionary<string, object> d, string k, bool def)
        {
            if (d == null || !d.ContainsKey(k) || d[k] == null) return def;
            if (d[k] is bool) return (bool)d[k];
            try { return Convert.ToBoolean(d[k], System.Globalization.CultureInfo.InvariantCulture); }
            catch { return def; }
        }

        string CkptModeKey(string mode)
        {
            if (mode == "inpaint") mode = "image";
            if (mode == "board") mode = "ref2va";
            if (IsGenerationMode(mode)) return mode;
            string lg = lastGenMode;
            if (lg == "inpaint") return "image";
            if (lg == "board") return "ref2va";
            return lg;
        }

        /// <summary>在 Load 里、RefreshResources 之前调用：先把路径/MCP 等简单字段套上。</summary>
        void LoadSavedSettings()
        {
            suppressSettingsSave = true;
            try
            {
                savedSettings = SettingsStore.Load(SettingsStore.DefaultPath);
                if (SettingsStore.LastLoadError.Length > 0)
                    Log("设置文件读不出来（" + SettingsStore.LastLoadError + "），已按默认值启动；旧文件另存为 " + SettingsStore.LastBadFileBackup);
                string tel = SetStr(savedSettings, "tela_exe", "");
                if (tel.Length > 0 && File.Exists(tel)) txtTela.Text = tel;
                string md = SetStr(savedSettings, "models_dir", "");
                if (md.Length > 0 && Directory.Exists(md)) txtModels.Text = md;
                string mgr = SetStr(savedSettings, "magi2_root", "");
                if (txtMagiRoot != null && mgr.Length > 0 && Directory.Exists(mgr)) txtMagiRoot.Text = mgr;
                string mge = SetStr(savedSettings, "magi2_exe", "");
                if (txtMagiExe != null && mge.Length > 0 && File.Exists(mge)) txtMagiExe.Text = mge;
                string mgm = SetStr(savedSettings, "magi2_model", "");
                if (cboMagiModel != null) RefreshMagi2Models(mgm);
                string mgte = SetStr(savedSettings, "magi2_text_encoder", "");
                if (cboMagiTe != null) RefreshMagi2TextEncoders(mgte);
                if (chkPreview != null && savedSettings.ContainsKey("preview"))
                    chkPreview.Checked = SetBool(savedSettings, "preview", true);
                if (txtMcpPort != null && savedSettings.ContainsKey("mcp_port"))
                {
                    string p = SetStr(savedSettings, "mcp_port", "8766");
                    if (p.Length > 0) txtMcpPort.Text = p;
                }
                if (txtMcpRoots != null && savedSettings.ContainsKey("mcp_roots"))
                    txtMcpRoots.Text = SetStr(savedSettings, "mcp_roots", "");
                ckptByMode.Clear();
                object cpObj;
                if (savedSettings.TryGetValue("checkpoints", out cpObj) && cpObj != null)
                {
                    Dictionary<string, object> cp = cpObj as Dictionary<string, object>;
                    if (cp != null)
                        foreach (KeyValuePair<string, object> kv in cp)
                            if (kv.Key != null && kv.Value != null)
                                ckptByMode[kv.Key.ToString().ToLowerInvariant()] = kv.Value.ToString();
                }
                mcpAutoStartPending = SetBool(savedSettings, "mcp_enabled", false);
            }
            catch { }
            finally { suppressSettingsSave = false; }
        }

        /// <summary>在 RefreshResources 之后调用：下拉已经有条目了，再恢复上次选择。</summary>
        void ApplySavedSelections()
        {
            suppressSettingsSave = true;
            try
            {
                string md = txtModels == null ? "" : txtModels.Text.Trim();
                // LoRA：主下拉 + 多 LoRA 槽位
                extraLoras.Clear();
                string lora = SetStr(savedSettings, "lora", "");
                if (cboLora != null)
                {
                    if (lora.Length == 0) cboLora.SelectedIndex = cboLora.Items.Count > 0 ? 0 : -1;
                    else if (!SelectByText(cboLora, lora)) Log("上次的 LoRA 不在本机：已回退「不挂 LoRA」");
                }
                object exObj;
                if (savedSettings.TryGetValue("extra_loras", out exObj) && exObj != null)
                {
                    System.Collections.IEnumerable arr = exObj as System.Collections.IEnumerable;
                    if (arr != null && !(exObj is string))
                    {
                        foreach (object o in arr)
                        {
                            Dictionary<string, object> one = o as Dictionary<string, object>;
                            if (one == null) continue;
                            string nm = SetStr(one, "name", "");
                            if (nm.Length == 0) continue;
                            if (md.Length > 0 && !File.Exists(Path.Combine(md, "loras", nm)))
                            {
                                Log("上次多 LoRA 槽位里的 " + nm + " 不在本机：已跳过");
                                continue;
                            }
                            double str = 1.0;
                            try { if (one.ContainsKey("strength") && one["strength"] != null) str = Convert.ToDouble(one["strength"], System.Globalization.CultureInfo.InvariantCulture); } catch { }
                            extraLoras.Add(new LoraPick(nm, str));
                        }
                    }
                }
                RefreshLoraHint();

                // 文本编码器 / Plato Key（下拉里是完整路径）
                if (cboTextEnc != null)
                {
                    string te = SetStr(savedSettings, "text_encoder", "");
                    if (te.Length == 0) cboTextEnc.SelectedIndex = cboTextEnc.Items.Count > 0 ? 0 : -1;
                    else if (cboTextEnc.Items.Contains(te)) cboTextEnc.SelectedItem = te;
                    else Log("上次的文本编码器不在本机：已回退默认 32B");
                }
                if (cboPlatoKey != null)
                {
                    string pk = SetStr(savedSettings, "plato_key", "");
                    if (pk.Length == 0) cboPlatoKey.SelectedIndex = cboPlatoKey.Items.Count > 0 ? 0 : -1;
                    else if (cboPlatoKey.Items.Contains(pk)) cboPlatoKey.SelectedItem = pk;
                    else Log("上次的 Plato Key 不在本机：已回退不使用");
                }
                if (cboRefMod != null)
                {
                    string rm = SetStr(savedSettings, "refmod", "");
                    if (rm.Length == 0) cboRefMod.SelectedIndex = cboRefMod.Items.Count > 0 ? 0 : -1;
                    else if (!SelectByText(cboRefMod, rm)) Log("上次的 RefMod 不在本机：已回退不使用");
                }
                if (numRefModStrength != null && savedSettings.ContainsKey("refmod_strength"))
                {
                    try { numRefModStrength.Value = Math.Max(numRefModStrength.Minimum, Math.Min(numRefModStrength.Maximum, Convert.ToDecimal(savedSettings["refmod_strength"]))); } catch { }
                }
                if (cboControlModel != null)
                {
                    string cm = SetStr(savedSettings, "control_model", "");
                    if (cm.Length == 0) cboControlModel.SelectedIndex = cboControlModel.Items.Count > 0 ? 0 : -1;
                    else if (!SelectByText(cboControlModel, cm)) Log("上次的 ControlNet 模型不在本机：已回退");
                }
                if (cboUpscaler != null)
                {
                    string up = SetStr(savedSettings, "upscaler", "");
                    if (up.Length == 0) cboUpscaler.SelectedIndex = cboUpscaler.Items.Count > 0 ? 0 : -1;
                    else if (!SelectByText(cboUpscaler, up)) cboUpscaler.SelectedIndex = cboUpscaler.Items.Count > 0 ? 0 : -1;
                }
                // settingsLoaded 挪到 finally：前面任何一步抛异常都不能让设置从此不落盘
            }
            catch { }
            finally { settingsLoaded = true; suppressSettingsSave = false; }
        }

        void WireSettingsEvents()
        {
            if (cboCkpt != null)
                cboCkpt.SelectionChangeCommitted += delegate
                {
                    RememberCurrentCheckpoint();
                    SaveSettings();
                };
            if (cboLora != null) cboLora.SelectionChangeCommitted += delegate { SaveSettings(); };
            if (cboTextEnc != null) cboTextEnc.SelectionChangeCommitted += delegate { SaveSettings(); };
            if (cboPlatoKey != null) cboPlatoKey.SelectionChangeCommitted += delegate { SaveSettings(); };
            if (cboRefMod != null) cboRefMod.SelectionChangeCommitted += delegate { SaveSettings(); };
            if (numRefModStrength != null) numRefModStrength.ValueChanged += delegate { SaveSettings(); };
            if (cboControlModel != null) cboControlModel.SelectionChangeCommitted += delegate { SaveSettings(); };
            if (cboUpscaler != null) cboUpscaler.SelectionChangeCommitted += delegate { SaveSettings(); };
            if (cboMagiModel != null) cboMagiModel.SelectionChangeCommitted += delegate { SaveSettings(); };
            if (cboMagiTe != null) cboMagiTe.SelectionChangeCommitted += delegate { SaveSettings(); };
            if (txtMagiRoot != null) txtMagiRoot.LostFocus += delegate { SaveSettings(); };
            if (chkPreview != null) chkPreview.CheckedChanged += delegate { SaveSettings(); };
            if (txtTela != null) txtTela.LostFocus += delegate { SaveSettings(); };
            if (txtModels != null) txtModels.LostFocus += delegate { SaveSettings(); };
            if (chkMcpOn != null) chkMcpOn.CheckedChanged += delegate { SaveSettings(); };
            if (txtMcpPort != null) txtMcpPort.LostFocus += delegate { SaveSettings(); };
            if (txtMcpRoots != null) txtMcpRoots.LostFocus += delegate { SaveSettings(); };
            FormClosing += delegate { SaveSettings(); };
        }

        void RememberCurrentCheckpoint()
        {
            if (cboCkpt == null || cboCkpt.SelectedItem == null) return;
            if (CurrentMode() == "magi2") return;   // MAGI-2 不记 H3 权重
            string sel = cboCkpt.SelectedItem.ToString();
            if (sel.Length == 0 || sel.IndexOf("（", StringComparison.Ordinal) >= 0) return;
            ckptByMode[CkptModeKey(CurrentMode())] = sel;
        }

        void SaveSettings()
        {
            if (!settingsLoaded || suppressSettingsSave) return;
            try
            {
                RememberCurrentCheckpoint();
                Dictionary<string, object> d = new Dictionary<string, object>(StringComparer.Ordinal);
                d["tela_exe"] = txtTela == null ? "" : txtTela.Text.Trim();
                d["models_dir"] = txtModels == null ? "" : txtModels.Text.Trim();
                d["magi2_root"] = txtMagiRoot == null ? "" : txtMagiRoot.Text.Trim();
                d["magi2_exe"] = txtMagiExe == null ? "" : txtMagiExe.Text.Trim();
                d["magi2_model"] = SelectedMagi2ModelKey();
                d["magi2_text_encoder"] = SelectedMagi2TextEncoderKey();
                Dictionary<string, object> cp = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, string> kv in ckptByMode)
                    if (!string.IsNullOrEmpty(kv.Value)) cp[kv.Key] = kv.Value;
                d["checkpoints"] = cp;
                d["lora"] = cboLora != null && cboLora.SelectedIndex > 0 && cboLora.SelectedItem != null
                    ? cboLora.SelectedItem.ToString() : "";
                List<object> ex = new List<object>();
                foreach (LoraPick p in extraLoras)
                {
                    if (p == null || p.IsEmpty) continue;
                    Dictionary<string, object> one = new Dictionary<string, object>();
                    one["name"] = p.Name;
                    one["strength"] = p.Strength;
                    ex.Add(one);
                }
                d["extra_loras"] = ex.ToArray();
                d["text_encoder"] = cboTextEnc != null && cboTextEnc.SelectedIndex > 0 && cboTextEnc.SelectedItem != null
                    ? cboTextEnc.SelectedItem.ToString() : "";
                d["plato_key"] = cboPlatoKey != null && cboPlatoKey.SelectedIndex > 0 && cboPlatoKey.SelectedItem != null
                    ? cboPlatoKey.SelectedItem.ToString() : "";
                d["refmod"] = cboRefMod != null && cboRefMod.SelectedIndex > 0 && cboRefMod.SelectedItem != null
                    ? cboRefMod.SelectedItem.ToString() : "";
                d["refmod_strength"] = numRefModStrength == null ? 1.0 : (double)numRefModStrength.Value;
                d["control_model"] = cboControlModel != null && cboControlModel.SelectedIndex > 0 && cboControlModel.SelectedItem != null
                    ? cboControlModel.SelectedItem.ToString() : "";
                d["upscaler"] = cboUpscaler != null && cboUpscaler.SelectedIndex > 0 && cboUpscaler.SelectedItem != null
                    ? cboUpscaler.SelectedItem.ToString() : "";
                d["preview"] = chkPreview != null && chkPreview.Checked;
                // 开 MCP 失败时勾选框会被拨回去，但用户的意愿是「开」：按 mcpKeepEnabledPref 记住，
                // 否则端口临时被占一次，关窗时就把偏好写成关闭，下次打开再也不会自动启动
                d["mcp_enabled"] = chkMcpOn != null && (chkMcpOn.Checked || mcpKeepEnabledPref);
                d["mcp_port"] = txtMcpPort == null ? "" : txtMcpPort.Text.Trim();
                d["mcp_roots"] = txtMcpRoots == null ? "" : txtMcpRoots.Text;
                string err;
                SettingsStore.Save(SettingsStore.DefaultPath, d, out err);
            }
            catch { }
        }
    }
}
