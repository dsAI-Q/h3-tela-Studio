// StudioMcpPage.cs - 把 tela 引擎以白名单 MCP 工具的形式暴露给本机 agent
// 逻辑层在 McpServer.cs（HttpListener + JSON-RPC 2.0 + Bearer/x-api-key + 工具白名单），这里只做界面。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

namespace TelaStudio
{
    public partial class MainForm
    {
        TabPage tabMcp;
        TextBox txtMcpPort, txtMcpToken, txtMcpRoots;
        CheckBox chkMcpOn;
        Label lblMcpState, lblDshSteps;
        McpServer mcp;
        bool mcpQuietStart;   // 启动时按上次设置自动开 MCP：失败只写日志，不弹窗
        bool mcpRollingBack;      // 正在把勾选框拨回去（启动失败回滚），这次 CheckedChanged 不算用户改主意
        bool mcpKeepEnabledPref;  // 开 MCP 失败后记住「本来想开着」：关窗自动保存时不能把它写成关闭，
                                  // 否则端口临时被占一次，用户下次打开就再也等不到自动启动

        string McpTokenPath { get { return Path.Combine(AppInfo.DataDir, "mcp-token.txt"); } }
        string McpOutDir { get { return Path.Combine(AppInfo.AppDir, "output", "mcp"); } }

        void BuildMcpTab()
        {
            tabMcp = new SmokeTabPage("MCP 服务");
            tabMcp.BackColor = Color.White;
            tabs.TabPages.Add(tabMcp);

            Label t = new Label();
            t.Text = "让本机 agent（DeepSeek Harness / Claude Code / Cursor 等）通过 MCP 调你的 tela：只放行 8 个白名单工具，别的什么都干不了。";
            t.SetBounds(12, 8, 980, 20);
            tabMcp.Controls.Add(t);

            chkMcpOn = new CheckBox();
            chkMcpOn.Text = "启用 MCP 服务（只监听 127.0.0.1）";
            chkMcpOn.SetBounds(12, 36, 260, 24);
            chkMcpOn.CheckedChanged += delegate { ToggleMcp(); };
            tabMcp.Controls.Add(chkMcpOn);

            Label p1 = new Label(); p1.Text = "端口"; p1.SetBounds(286, 38, 34, 20);
            tabMcp.Controls.Add(p1);
            txtMcpPort = new TextBox(); txtMcpPort.SetBounds(320, 36, 64, 24);
            txtMcpPort.Text = "8766";
            tabMcp.Controls.Add(txtMcpPort);

            Label p2 = new Label(); p2.Text = "访问令牌"; p2.SetBounds(396, 38, 60, 20);
            tabMcp.Controls.Add(p2);
            txtMcpToken = new TextBox(); txtMcpToken.SetBounds(456, 36, 330, 24);
            txtMcpToken.ReadOnly = true;
            tabMcp.Controls.Add(txtMcpToken);

            Button bCopy = new Button(); bCopy.Text = "复制"; bCopy.SetBounds(792, 35, 56, 26);
            bCopy.Click += delegate { CopyMcpToken(); };
            tabMcp.Controls.Add(bCopy);

            Button bRegen = new Button(); bRegen.Text = "重新生成"; bRegen.SetBounds(854, 35, 80, 26);
            bRegen.Click += delegate { RegenerateMcpToken(); };
            tabMcp.Controls.Add(bRegen);

            Label r1 = new Label(); r1.Text = "允许读取的参考素材目录（分号分隔；留空＝agent 不能传任何本地参考图）";
            r1.SetBounds(12, 70, 700, 20);
            tabMcp.Controls.Add(r1);

            txtMcpRoots = new TextBox(); txtMcpRoots.SetBounds(12, 92, 780, 24);
            tabMcp.Controls.Add(txtMcpRoots);

            Button bRoot = new Button(); bRoot.Text = "添加目录…"; bRoot.SetBounds(800, 91, 134, 26);
            bRoot.Click += delegate
            {
                FolderBrowserDialog d = new FolderBrowserDialog();
                d.Description = "选一个允许 agent 读取参考素材的目录";
                if (d.ShowDialog(this) == DialogResult.OK)
                {
                    string cur = txtMcpRoots.Text.Trim();
                    txtMcpRoots.Text = cur.Length == 0 ? d.SelectedPath : (cur + ";" + d.SelectedPath);
                }
            };
            tabMcp.Controls.Add(bRoot);

            lblMcpState = new Label();
            lblMcpState.ForeColor = Color.FromArgb(60, 80, 80);
            lblMcpState.SetBounds(12, 124, 990, 40);
            lblMcpState.Text = "未启动。";
            tabMcp.Controls.Add(lblMcpState);

            Button bServe = new Button(); bServe.Text = "拉起空闲 tela serve（--start-free，不占显存）";
            bServe.SetBounds(12, 170, 320, 28);
            bServe.Click += delegate { StartIdleServe(); };
            tabMcp.Controls.Add(bServe);

            Label s1 = new Label();
            s1.ForeColor = Color.Gray;
            s1.SetBounds(342, 172, 660, 40);
            s1.Text = "MCP 工具是转发给本机 tela serve（端口 " + AppInfo.DefaultPort + "）的，serve 没跑时工具会报「引擎连不上」。"
                + "这个按钮起一个不加载权重的 serve：第一次调用才加载，空闲 10 分钟自动释放显存。";
            tabMcp.Controls.Add(s1);

            Label tools = new Label();
            tools.ForeColor = Color.FromArgb(40, 60, 60);
            tools.SetBounds(12, 214, 416, 130);
            tools.Font = new Font(Font.FontFamily, 7.5f);
            tools.Text =
                "放行的 8 个工具：\r\n"
                + "· tela_health　· tela_list_models　· tela_list_refmods（只读）\r\n"
                + "· tela_submit_video（提示词/尺寸/帧数/步数/采样器/CFG/种子/CRF/参考图/预览）\r\n"
                + "· tela_submit_image（文生图或带参考图的编辑）\r\n"
                + "· tela_job_status　· tela_job_content（成片落 output\\mcp）　· tela_cancel_job\r\n"
                + "不开放：改模型目录、改 serve 参数、读任意路径、永久删除。请求体 64 MB 上限，只接受回环 Host。";
            tabMcp.Controls.Add(tools);

            // 红框位置：给 DSH 举例的 MCP 接入说明（与左侧工具白名单并排）
            Label dshTitle = new Label();
            dshTitle.ForeColor = Color.FromArgb(255, 210, 120);
            dshTitle.Font = new Font(Font.FontFamily, 9f, FontStyle.Bold);
            dshTitle.SetBounds(440, 194, 430, 20);
            dshTitle.Text = "在 DeepSeek Harness (DSH) 中配置（桌面版）";
            tabMcp.Controls.Add(dshTitle);

            Button bCopyDsh = new Button();
            bCopyDsh.Text = "复制 DSH 配置";
            bCopyDsh.SetBounds(870, 192, 122, 24);
            bCopyDsh.Click += delegate { CopyDshConfig(); };
            tabMcp.Controls.Add(bCopyDsh);

            lblDshSteps = new Label();
            lblDshSteps.ForeColor = Color.FromArgb(40, 60, 60);
            lblDshSteps.Font = new Font(Font.FontFamily, 7.5f);
            lblDshSteps.SetBounds(440, 216, 552, 126);
            lblDshSteps.Text = BuildDshHint("8766");
            tabMcp.Controls.Add(lblDshSteps);
            txtMcpPort.TextChanged += delegate { if (lblDshSteps != null) lblDshSteps.Text = BuildDshHint(txtMcpPort.Text.Trim()); };

            LoadOrCreateMcpToken();
            FormClosing += delegate { StopMcp(); };
        }

        static string BuildDshHint(string port)
        {
            if (string.IsNullOrEmpty(port)) port = "8766";
            return "1) 启用 MCP、复制令牌，再点上方「拉起空闲 tela serve」。\r\n"
                + "2) DSH → 设置 → MCP 服务器管理 → 新增服务器：\r\n"
                + "   tela-studio｜Streamable HTTP\r\n"
                + "   URL http://127.0.0.1:" + port + "/mcp/\r\n"
                + "   请求头 Authorization: Bearer <上方令牌>\r\n"
                + "3) 保存启用；工具出现 mcp__tela-studio__tela_health 等 8 个。\r\n"
                + "4) 新会话调用 tela_health；通了再生图/视频。\r\n"
                + "5) 连不上：核对 MCP/serve 已启动、URL/端口/令牌一致。";
        }

        void CopyDshConfig()
        {
            if (txtMcpPort == null || txtMcpToken == null) return;
            string port = txtMcpPort.Text.Trim();
            if (port.Length == 0) port = "8766";
            string url = "http://127.0.0.1:" + port + "/mcp/";
            string tok = txtMcpToken.Text.Trim();
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("DeepSeek Harness (DSH) → 设置 → MCP 服务器管理 → 新增服务器：");
            sb.AppendLine("名称/键: tela-studio");
            sb.AppendLine("传输: Streamable HTTP");
            sb.AppendLine("URL: " + url);
            sb.AppendLine("请求头: Authorization: Bearer " + tok);
            sb.AppendLine();
            sb.AppendLine("如果使用配置组合包（@deepseek-ai/dsh-mcp-client）：");
            sb.AppendLine("- id: mcp-tela-studio");
            sb.AppendLine("  name: '@deepseek-ai/dsh-mcp-client'");
            sb.AppendLine("  config:");
            sb.AppendLine("    serverName: tela-studio");
            sb.AppendLine("    transport: streamable-http");
            sb.AppendLine("    url: " + url);
            sb.AppendLine("    headers:");
            sb.AppendLine("      Authorization: 'Bearer " + tok + "'");
            try
            {
                Clipboard.SetText(sb.ToString());
                Log("DSH MCP 配置已复制（含令牌，别发到公开地方）");
            }
            catch (Exception ex) { MessageBox.Show(this, "复制失败：" + ex.Message, "提示"); }
        }

        // ---------------- 令牌 ----------------

        static string NewToken()
        {
            byte[] b = new byte[32];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider()) rng.GetBytes(b);
            StringBuilder sb = new StringBuilder(b.Length * 2);
            foreach (byte x in b) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }

        void LoadOrCreateMcpToken()
        {
            if (txtMcpToken == null) return;
            string tok = "";
            try
            {
                if (File.Exists(McpTokenPath)) tok = File.ReadAllText(McpTokenPath, Encoding.UTF8).Trim();
            }
            catch (Exception ex)
            {
                // 令牌文件在却读不出来（被占用/权限）：不能闷声换新令牌，agent 那边配好的旧令牌会突然失效
                Log("MCP 令牌文件读不出来（" + ex.Message + "），已换新令牌；DSH / agent 那边要重新填一次。");
            }
            if (tok.Length < 16)
            {
                tok = NewToken();
                SaveMcpToken(tok);
            }
            txtMcpToken.Text = tok;
        }

        void SaveMcpToken(string tok)
        {
            try
            {
                Directory.CreateDirectory(AppInfo.DataDir);
                File.WriteAllText(McpTokenPath, tok, new UTF8Encoding(false));
            }
            catch (Exception ex) { Log("MCP 令牌存盘失败（重启后会换新令牌）：" + ex.Message); }
        }

        void CopyMcpToken()
        {
            if (txtMcpToken == null || txtMcpToken.Text.Length == 0) return;
            try { Clipboard.SetText(txtMcpToken.Text); Log("MCP 令牌已复制到剪贴板（别发到公开地方）"); }
            catch (Exception ex) { MessageBox.Show(this, "复制失败：" + ex.Message, "提示"); }
        }

        void RegenerateMcpToken()
        {
            bool was = mcp != null && mcp.IsRunning;
            if (was) { StopMcp(); chkMcpOn.Checked = false; }
            string tok = NewToken();
            txtMcpToken.Text = tok;
            SaveMcpToken(tok);
            Log("已生成新的 MCP 令牌；旧令牌立即失效，agent 那边要重新配置。");
        }

        // ---------------- 起停 ----------------

        List<string> McpAllowedRoots()
        {
            List<string> list = new List<string>();
            string raw = txtMcpRoots == null ? "" : txtMcpRoots.Text;
            foreach (string part in raw.Split(';'))
            {
                string p = part.Trim();
                if (p.Length > 0) list.Add(p);
            }
            return list;
        }

        void ToggleMcp()
        {
            if (mcpRollingBack) { StopMcp(); return; }   // 启动失败自己拨回去的，不是用户改主意
            if (chkMcpOn.Checked) StartMcp();
            else
            {
                mcpKeepEnabledPref = false;   // 用户自己关掉：偏好就是关
                StopMcp();
            }
        }

        /// <summary>启动失败：把勾选框拨回去并说明原因。
        /// 拨回去时不能顺手把「上次开着 MCP」存成关闭——关窗时还会再自动存一次设置，
        /// 只挡住回滚那一下不够，所以另外用 mcpKeepEnabledPref 记住用户本来想开着。</summary>
        void FailMcpStart(bool quiet, string reason, string title)
        {
            mcpKeepEnabledPref = true;
            bool prev = suppressSettingsSave;
            suppressSettingsSave = true;
            mcpRollingBack = true;
            try { if (chkMcpOn != null && chkMcpOn.Checked) chkMcpOn.Checked = false; }
            finally { mcpRollingBack = false; suppressSettingsSave = prev; }
            if (lblMcpState != null)
            {
                lblMcpState.ForeColor = Color.FromArgb(180, 40, 40);
                lblMcpState.Text = "启动失败：" + reason;
            }
            Log("MCP 启动失败：" + reason);
            // 启动时按上次设置自动开：只写日志，不弹窗挡在开机前面
            if (!quiet) MessageBox.Show(this, reason, title);
        }

        void StartMcp()
        {
            bool quiet = mcpQuietStart;
            mcpQuietStart = false;
            int port;
            if (!int.TryParse(txtMcpPort.Text.Trim(), out port) || port < 1024 || port > 65535)
            {
                FailMcpStart(quiet, "端口要填 1024~65535 之间的数字（建议 8766，避开引擎的 " + AppInfo.DefaultPort + "）", "提示");
                return;
            }
            if (port.ToString() == AppInfo.DefaultPort)
            {
                FailMcpStart(quiet, "这个端口是 tela 引擎自己的，换一个（建议 8766）。", "提示");
                return;
            }
            string tok = txtMcpToken.Text.Trim();
            if (tok.Length < 16)
            {
                FailMcpStart(quiet, "令牌太短，点「重新生成」换一个。", "提示");
                return;
            }
            try
            {
                mcp = new McpServer(port, tok, "http://127.0.0.1:" + AppInfo.DefaultPort, McpOutDir, McpAllowedRoots());
                mcp.Log += delegate(string s) { Log("MCP｜" + s); };
                mcp.Start();
                lblMcpState.ForeColor = Color.FromArgb(20, 110, 60);
                lblMcpState.Text = "已启动：" + mcp.ListenUrl + "　（把地址和令牌填进 DSH / agent 的 MCP 配置；"
                    + "HTTP 头用 Authorization: Bearer <令牌> 或 x-api-key）";
                Log("MCP 服务已启动：" + mcp.ListenUrl);
                mcpKeepEnabledPref = false;   // 真的起来了，偏好就是「开」，不需要再额外记住
            }
            catch (Exception ex)
            {
                string msg = mcp != null && !string.IsNullOrEmpty(mcp.LastError) ? mcp.LastError : ex.Message;
                mcp = null;
                FailMcpStart(quiet, msg + "\r\n\r\n常见原因：端口被占；或者当前账户没有 HTTP.sys 监听权限（换端口再试）。", "MCP 启动失败");
            }
        }

        void StopMcp()
        {
            if (mcp == null) return;
            try { mcp.Stop(); Log("MCP 服务已停止"); }
            catch (Exception ex) { Log("MCP 停止时出错：" + ex.Message); }
            mcp = null;
            if (lblMcpState != null)
            {
                lblMcpState.ForeColor = Color.FromArgb(60, 80, 80);
                lblMcpState.Text = "未启动。";
            }
        }

        /// <summary>起一个不加载权重的 serve 给 MCP 用：第一次调用才加载，空闲自动释放显存。</summary>
        void StartIdleServe()
        {
            if (worker != null && worker.IsAlive) { Log("正在生成，先别动 serve"); return; }
            string exe = txtTela.Text.Trim();
            if (!File.Exists(exe)) { MessageBox.Show(this, "找不到 tela.exe，请先选程序", "提示"); return; }
            string md = txtModels.Text.Trim();
            if (!Directory.Exists(Path.Combine(md, "diffusion_models"))) { MessageBox.Show(this, "模型目录不对：缺 diffusion_models", "提示"); return; }
            if (serve.IsRunning) { Log("tela serve 已经在跑，不用再起"); return; }

            string ckpt = CurrentCheckpointForMode();
            serve.IdleUnloadSeconds = 600;
            serve.StartFree = true;
            serve.GpuLimit = 0;
            serve.VramBudget = "";
            serve.TextEncoder = "";
            serve.PlatoKey = "";
            try
            {
                serve.Start(exe, md, ckpt, new List<string>(), "", AppInfo.DefaultPort, Log);
                if (serve.WaitReady(120, Log))
                    Log("空闲 serve 已就绪：MCP 调用时才加载权重，空闲 10 分钟自动释放显存。");
                else
                    Log("serve 没在 120 秒内就绪（原因看上面 tela 原文）。");
            }
            catch (Exception ex) { Log("起空闲 serve 失败：" + ex.Message); }
        }
    }
}
