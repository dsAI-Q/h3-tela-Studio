// StudioShots.cs - tela 0.5.26 命令行原生多镜（tela render --shots）
// 为什么走命令行：0.5.26 的 HTTP POST /v1/videos 虽然收得下 shots，但引擎会忽略请求里的
// model / options:checkpoint=，回退到默认预设那个本机没有的权重，直接失败（实测）。
// 命令行 --shots 是引擎自己的多镜实现：一次加载权重、串行渲染、自己拼接。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace TelaStudio
{
    public partial class MainForm
    {
        /// <summary>把当前分镜写成引擎 --shots 认的 storyboard.json（空字段一律不写：引擎会把空值当成非法参数）。</summary>
        public static string WriteStoryboardJson(List<Shot> shots, string dir, out string err)
        {
            err = "";
            try
            {
                List<object> arr = new List<object>();
                foreach (Shot s in shots)
                {
                    Dictionary<string, object> o = new Dictionary<string, object>();
                    o["prompt"] = s.Prompt;
                    o["frames"] = s.Frames;
                    if (s.Refs != null && s.Refs.Count > 0) o["ref"] = s.Refs.ToArray();
                    if (!string.IsNullOrEmpty(s.FirstFrame)) o["first_frame"] = s.FirstFrame;
                    if (!string.IsNullOrEmpty(s.RefMod)) o["refmod"] = s.RefMod;
                    o["chain"] = s.Chain;
                    arr.Add(o);
                }
                Directory.CreateDirectory(dir);
                string path = Core.UniquePath(Path.Combine(dir, "storyboard.json"));
                File.WriteAllText(path, Core.ToJson(arr), new UTF8Encoding(false));
                return path;
            }
            catch (Exception ex)
            {
                err = ex.Message;
                return "";
            }
        }

        /// <summary>拼 tela render --shots 的命令行（抽出来是为了自检能覆盖）。</summary>
        public static string BuildNativeShotsArgs(string storyboardPath, string modelsDir, string checkpoint,
                                                 RenderJob job, string outPath, IList<string> loraSpecs,
                                                 string negPromptFile = null, string negPromptText = null)
        {
            string a = "render --shots \"@" + storyboardPath + "\"";
            a += " --models \"" + modelsDir + "\"";
            if (!string.IsNullOrEmpty(checkpoint)) a += " --checkpoint \"" + checkpoint + "\"";
            a += " --size " + job.Width + "x" + job.Height;
            a += " --steps " + job.Steps;
            a += " --sampler " + job.Sampler;
            a += " --cfg " + job.Cfg.ToString("0.00", CultureInfo.InvariantCulture);
            // CFG>1 时 tela 要求非空 --prompt-neg；中文写 @文件 传，避免命令行编码乱码
            if (!string.IsNullOrEmpty(negPromptFile))
                a += " --prompt-neg \"@" + negPromptFile + "\"";
            else if (!string.IsNullOrEmpty(negPromptText))
                a += " --prompt-neg \"" + negPromptText.Replace("\"", "\\\"") + "\"";
            a += " --crf " + job.Crf;
            if (job.Seed > 0) a += " --seed " + job.Seed;
            if (loraSpecs != null)
                foreach (string spec in loraSpecs)
                    if (!string.IsNullOrEmpty(spec)) a += " --lora \"" + spec + "\"";
            a += " -o \"" + outPath + "\"";
            return a;
        }

        /// <summary>分镜原生多镜：停 serve → 写 storyboard → 跑 tela render --shots → 等它自己出片。</summary>
        void RunNativeShots(string exe, string modelsDir, string checkpoint, RenderJob job)
        {
            if (serve.IsRunning)
            {
                Log("原生多镜走命令行，先停掉常驻 tela serve（它占着显存；下次出片会自动重启）");
                try { serve.Stop(); } catch { }
                Thread.Sleep(800);
            }

            string err;
            string negTempFile = "";
            string sbPath = WriteStoryboardJson(job.Shots, AppInfo.DataDir, out err);
            if (sbPath.Length == 0) { Finish(false, "写 storyboard.json 失败：" + err); return; }
            Log("已写分镜文件：" + sbPath + "（" + job.Shots.Count + " 个镜头）");

            List<string> loraSpecs = new List<string>();
            foreach (LoraPick pick in Core.ActiveLoras(job.Loras))
            {
                if (Core.IsDwdAdapter(pick.Name))
                {
                    Log("提醒：原生多镜这条路径没接 DWD 适配器（" + pick.Name + "），这一镜不会带上它。");
                    continue;
                }
                loraSpecs.Add(Core.LoraSpec(pick.Name, pick.Strength));
            }

            string outPath = Core.UniquePath(job.OutputPath);
            job.OutputPath = outPath;   // 生成记录要知道最终成片落在哪
            // 反向提示词：用户填了用用户的；CFG>1 没填则补默认反向词，保证引擎不报 400
            bool negAuto;
            string negText = Core.PromptNegForRequest(job.NegPrompt, job.Cfg, out negAuto);
            string negFile = "";
            if (negText.Length > 0)
            {
                if (negAuto) Log("反向提示词为空：CFG " + job.Cfg.ToString("0.0") + " 自动使用默认反向词（" + negText + "）");
                negFile = Path.Combine(Path.GetTempPath(), "tela_neg_" + Guid.NewGuid().ToString("N") + ".txt");
                try { File.WriteAllText(negFile, negText, new UTF8Encoding(false)); }
                catch { negFile = ""; }
            }
            string args = BuildNativeShotsArgs(sbPath, modelsDir, checkpoint, job, outPath, loraSpecs,
                                               negFile, negFile.Length == 0 ? negText : null);
            Log("命令：tela " + args);
            negTempFile = negFile;

            ProcessStartInfo si = new ProcessStartInfo(exe, args);
            si.UseShellExecute = false;
            si.CreateNoWindow = true;
            si.WorkingDirectory = Path.GetDirectoryName(exe);
            si.RedirectStandardOutput = true;
            si.RedirectStandardError = true;
            // 和 serve 一样把 ffmpeg / 模型根告诉引擎：0.5.21 起找不到 ffmpeg 会直接失败
            try
            {
                string ffDir = EnvFixer.FfmpegDirForPath();
                if (ffDir != null)
                    si.EnvironmentVariables["PATH"] = ffDir + ";" + (si.EnvironmentVariables["PATH"] ?? "");
                string ffExe = EnvFixer.FindFfmpeg();
                if (!string.IsNullOrEmpty(ffExe))
                {
                    si.EnvironmentVariables["TELA_FFMPEG"] = ffExe;
                    string probe = Path.Combine(Path.GetDirectoryName(ffExe), "ffprobe.exe");
                    if (File.Exists(probe)) si.EnvironmentVariables["TELA_FFPROBE"] = probe;
                }
                si.EnvironmentVariables["TELA_MODELS"] = modelsDir;
            }
            catch { }

            DateTime t0 = DateTime.Now;
            Process p = new Process();
            p.StartInfo = si;
            // 引擎的进度行直接进日志；用 DataReceived 而不是同步读，避免管道写满把子进程卡死
            p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
            {
                if (string.IsNullOrEmpty(e.Data)) return;
                Log("tela｜" + e.Data);
            };
            p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
            {
                if (string.IsNullOrEmpty(e.Data)) return;
                Log("tela｜" + e.Data);
            };

            try
            {
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                SetStatus("原生多镜渲染中…（引擎自己串行渲染并拼接）");
            }
            catch (Exception ex)
            {
                if (!string.IsNullOrEmpty(negTempFile))
                {
                    try { if (File.Exists(negTempFile)) File.Delete(negTempFile); } catch { }
                }
                Finish(false, "启动 tela render 失败：" + ex.Message);
                return;
            }

            try
            {
                while (!p.HasExited)
                {
                    if (cancelRequested)
                    {
                        try { p.Kill(); } catch { }
                        Finish(false, "已取消（tela render 已结束）");
                        return;
                    }
                    Thread.Sleep(500);
                    SetStatusQuiet("原生多镜渲染中　已用 " + ((int)(DateTime.Now - t0).TotalSeconds) + " 秒");
                }
                // 等异步读取收尾，否则最后几行日志会丢
                try { p.WaitForExit(3000); } catch { }

                bool ok = p.ExitCode == 0 && File.Exists(outPath) && new FileInfo(outPath).Length > 1024;
                if (!ok)
                {
                    Finish(false, "原生多镜失败（退出码 " + p.ExitCode + "）：原因看上面 tela 原文");
                    return;
                }
                double sec = (DateTime.Now - t0).TotalSeconds;
                Log("原生多镜完成：" + outPath + "（" + (new FileInfo(outPath).Length / 1024) + " KB，" + sec.ToString("0.0") + " 秒）");
                try { Process.Start("explorer.exe", "/select,\"" + outPath + "\""); } catch { }
                Finish(true, "完成 → " + outPath);
            }
            catch (Exception ex)
            {
                try { if (!p.HasExited) p.Kill(); } catch { }
                Finish(false, "原生多镜失败：" + ex.Message);
            }
            finally
            {
                try { p.Dispose(); } catch { }
                if (!string.IsNullOrEmpty(negTempFile))
                {
                    try { if (File.Exists(negTempFile)) File.Delete(negTempFile); } catch { }
                }
            }
        }
    }
}
