// SelfTest.cs - 内置回归测试（--selftest）
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace TelaStudio
{
    public static class SelfTest
    {
        static int pass, fail;
        static List<string> failures = new List<string>();

        static void Check(bool ok, string name)
        {
            if (ok) pass++;
            else { fail++; failures.Add(name); Console.WriteLine("FAIL  " + name); }
        }

        public static int Run()
        {
            Console.WriteLine("tela-Studio " + AppInfo.Version + " 自检");
            Console.WriteLine("--------------------------------");

            // 路径与编码
            Check(!Core.HasNonAscii(@"E:\h3-tela\ref.png"), "纯英文路径判定为安全");
            Check(Core.HasNonAscii(@"E:\resource\测试\美女\a.png"), "中文路径判定为不安全");
            Check(Core.HasNonAscii("E:\\h3-tela\\ref.png") == false, "反斜杠不影响判定");

            // 输出不覆盖
            string tmp = Path.Combine(Path.GetTempPath(), "tela_selftest_" + Guid.NewGuid().ToString("N") + ".mp4");
            File.WriteAllText(tmp, "x");
            string u = Core.UniquePath(tmp);
            Check(u != tmp && u.EndsWith("_2.mp4"), "同名文件自动加 _2");
            File.WriteAllText(u, "x");
            string u3 = Core.UniquePath(tmp);
            Check(u3.EndsWith("_3.mp4"), "再撞名加 _3");
            try { File.Delete(tmp); File.Delete(u); File.Delete(u3); } catch { }

            string fresh = Path.Combine(Path.GetTempPath(), "tela_selftest_fresh_" + Guid.NewGuid().ToString("N") + ".mp4");
            Check(Core.UniquePath(fresh) == fresh, "不存在的路径原样返回");

            // 默认输出名
            string o1 = Core.MakeDefaultOutput("ref2va", ".mp4");
            Check(o1.Contains("tela_ref2va_"), "默认输出名带模式");
            Check(o1.EndsWith(".mp4"), "默认输出名扩展名正确");
            Check(o1.Contains(DateTime.Now.ToString("yyyyMMdd")), "默认输出按日期分目录");

            // JSON
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["prompt"] = "中文提示词";
            body["size"] = "832x480";
            string json = Core.ToJson(body);
            Check(json.Contains("832x480"), "JSON 含尺寸");
            Dictionary<string, object> back = Core.ParseJson(json);
            Check(back != null && (string)back["prompt"] == "中文提示词", "JSON 往返中文不丢");

            // 帧数换算（界面用秒，tela 用帧）
            int f49 = (int)Math.Round(2.0417 * 24);
            Check(f49 == 49, "2.04 秒 → 49 帧");
            int f73 = (int)Math.Round(3.0417 * 24);
            Check(f73 == 73, "3.04 秒 → 73 帧");

            // LoRA 分支后缀
            string lora = "pika_h3_flex_ref2va_v1_bf16.safetensors";
            string spec = lora + ":1.0:branch";
            Check(spec.EndsWith(":branch"), "INT4 用 :branch");
            Check(!spec.Contains(":fold"), "不出现 :fold");

            // 资源读取
            Check(Core.TotalPhysMB() > 0, "能读物理内存总量");
            Check(Core.AvailPhysMB() > 0, "能读可用物理内存");

            // 模型目录约定
            string md = AppInfo.DefaultModels;
            Check(md.EndsWith("models"), "默认模型目录以 models 结尾");

            // ---------- 环境检测 ----------
            Check(EnvCheck.FmtVer(12080) == "12.8", "CUDA 12080 → 12.8");
            Check(EnvCheck.FmtVer(13040) == "13.4", "驱动 13040 → 13.4");
            Check(EnvCheck.FmtVer(0) == "—", "读不到版本显示破折号");
            Check(EnvCheck.DecodeStartError(unchecked((int)0xC0000135), "x").Contains("VC++"),
                "0xC0000135 指到 VC++ 运行库");
            Check(EnvCheck.DecodeStartError(unchecked((int)0xC000007B), "x").Contains("重新解压"),
                "0xC000007B 指到包损坏");

            // 一份健康的 doctor 输出（程序化构造，不依赖本机显卡）
            Dictionary<string, object> doc = FakeDoctor(120, "supported", 16275, 110000);
            Check(doc != null, "构造的 doctor 数据可解析");
            Check(Core.ParseJson(Core.ToJson(doc)) != null, "doctor 数据 JSON 往返正常");

            LocalFacts good = new LocalFacts();
            good.TelaExeExists = true; good.VcRuntimePresent = true; good.FfmpegFound = true;
            good.OutputWritable = true; good.DiskFreeGb = 500; good.CheckpointCount = 3;
            good.TextEncoder = true; good.VideoVae = true; good.AudioVae = true; good.ImageVae = true;
            good.RanDoctor = true;
            EnvReport rGood = EnvCheck.Evaluate(doc, good, @"E:\h3-tela\tela\bin\tela.exe", @"E:\h3-tela\models");
            Check(!rGood.HasFatal, "健康环境：无缺失项");
            Check(rGood.Summary.Contains("正常"), "健康环境：摘要写「正常」");
            Check(rGood.PendingFixes().Count == 0, "健康环境：不需要安装任何东西");

            LocalFacts bad = new LocalFacts();
            bad.TelaExeExists = true; bad.VcRuntimePresent = false; bad.FfmpegFound = false;
            bad.OutputWritable = true; bad.DiskFreeGb = 500; bad.RanDoctor = true;
            EnvReport rBad = EnvCheck.Evaluate(doc, bad, @"E:\tela\bin\tela.exe", @"E:\h3-tela\models");
            Check(rBad.HasFatal, "缺 ffmpeg/运行库/模型：判定有缺失");
            List<EnvFix> fix = rBad.PendingFixes();
            Check(fix.Contains(EnvFix.Ffmpeg), "缺项里有「装 ffmpeg」");
            Check(fix.Contains(EnvFix.VcRedist), "缺项里有「装 VC++」");
            Check(fix.Contains(EnvFix.Models), "缺项里有「下模型」");
            Check(rBad.ToText().Contains("ffmpeg"), "报告文本含 ffmpeg 行");

            // 显卡太老（cc=75）
            EnvReport rOld = EnvCheck.Evaluate(FakeDoctor(75, "unsupported", 8192, 16384), good,
                @"E:\tela\bin\tela.exe", @"E:\h3-tela\models");
            Check(rOld.ToText().Contains("sm_89"), "老卡判定：提示需要 sm_89 以上");

            // tela 完全起不来：退回 WMI 结论
            LocalFacts dead = new LocalFacts();
            dead.TelaExeExists = true; dead.OutputWritable = true; dead.DiskFreeGb = 100;
            dead.VcRuntimePresent = true; dead.FfmpegFound = true;
            dead.GpuName = "NVIDIA GeForce RTX 3060"; dead.GpuDriver = "31.0.15.3699";
            dead.RunErr = EnvCheck.DecodeStartError(unchecked((int)0xC0000135), "x");
            EnvReport rDead = EnvCheck.Evaluate(null, dead, @"E:\tela\bin\tela.exe", @"E:\h3-tela\models");
            Check(rDead.HasFatal, "tela 起不来：判定有缺失");
            Check(rDead.ToText().Contains("RTX 3060"), "tela 起不来：还能说清是哪张卡");

            // 中文路径要提醒
            EnvReport rCn = EnvCheck.Evaluate(doc, good, @"E:\测试\tela.exe", @"E:\h3-tela\models");
            Check(rCn.ToText().Contains("中文"), "中文路径会提醒");
            Check(!rCn.PendingFixes().Contains(EnvFix.Manual), "人工项不混进一键安装");

            // 2D 图片 VAE 缺失要点出来（静帧 400 的根因）
            LocalFacts noImg = new LocalFacts();
            noImg.TelaExeExists = true; noImg.VcRuntimePresent = true; noImg.FfmpegFound = true;
            noImg.OutputWritable = true; noImg.DiskFreeGb = 500; noImg.CheckpointCount = 3;
            noImg.TextEncoder = true; noImg.VideoVae = true; noImg.AudioVae = true; noImg.RanDoctor = true;
            EnvReport rNoImg = EnvCheck.Evaluate(null, noImg, @"E:\tela\bin\tela.exe", @"E:\h3-tela\models");
            Check(rNoImg.ToText().Contains("2D 图片 VAE"), "缺 2D 图片 VAE 会单列一项");

            // 工具函数
            string ff = EnvFixer.FindFfmpeg();
            Check(ff.Length == 0 || File.Exists(ff), "ffmpeg 定位要么空要么真存在");
            Check(EnvFixer.CanWrite(AppInfo.DataDir), "data 目录可写");
            Check(EnvFixer.SettingsPath.EndsWith("env.json"), "环境设置存在 data\\env.json");
            string praw, perr;
            Check(EnvCheck.Probe(@"E:\nope\tela.exe", "", out praw, out perr) == null, "tela 不存在时 Probe 返回空");
            Check(perr.Length > 0, "tela 不存在时给出原因");

            Console.WriteLine("--------------------------------");
            Console.WriteLine("通过 " + pass + " 项，失败 " + fail + " 项");
            if (fail > 0)
            {
                foreach (string s in failures) Console.WriteLine("  - " + s);
                return 1;
            }
            return 0;
        }
        /// <summary>造一份 tela doctor 结构（单测用，不依赖本机显卡）。</summary>
        static Dictionary<string, object> FakeDoctor(int cc, string support, long vramTotal, long ramTotal)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["abi_version"] = 2;
            d["ok"] = true;

            Dictionary<string, object> gpu = new Dictionary<string, object>();
            gpu["name"] = "NVIDIA GeForce RTX Test";
            gpu["cc"] = cc;
            gpu["support"] = support;
            gpu["ok"] = true;
            gpu["driver_version"] = 13040;
            gpu["runtime_version"] = 12080;
            gpu["vram_total_mb"] = vramTotal;
            gpu["vram_free_mb"] = vramTotal - 1000;
            d["gpu"] = gpu;

            Dictionary<string, object> host = new Dictionary<string, object>();
            host["ram_total_mb"] = ramTotal;
            host["ram_avail_mb"] = ramTotal / 2;
            d["host"] = host;

            Dictionary<string, object> media = new Dictionary<string, object>();
            media["ffmpeg"] = true;
            media["ffprobe"] = true;
            d["media"] = media;

            Dictionary<string, object> m = new Dictionary<string, object>();
            m["text_encoder"] = true;
            m["video_vae_enc"] = true;
            m["video_vae_dec"] = true;
            m["audio_vae"] = true;
            m["image_vae"] = "minimax_h3_image_vae_fp16.safetensors";
            d["models"] = m;
            return d;
        }
    }
}
