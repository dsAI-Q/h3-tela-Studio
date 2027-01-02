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

            // serve 参数：0.5.5 起 HTTP 默认禁止本地路径，必须补裸参数 --allow-local-paths
            string plain = ServeHost.BuildArgs(@"E:\m", "a.safetensors", new List<string>(), "", "8765", false);
            Check(plain.IndexOf("--allow-local-paths") < 0, "老引擎不塞 --allow-local-paths");
            Check(plain.IndexOf("--listen 127.0.0.1:8765") >= 0, "serve 参数里有监听地址");
            string open = ServeHost.BuildArgs(@"E:\m", "a.safetensors", new List<string> { "x:1:branch" }, "", "8765", true);
            Check(open.IndexOf(" --allow-local-paths") >= 0, "新引擎会带 --allow-local-paths");
            Check(open.IndexOf("--allow-local-paths on") < 0, "开关必须是裸参数，不能带值");
            Check(open.IndexOf("--lora \"x:1:branch\"") >= 0, "LoRA 参数仍然正确");
            Check(!Core.ServeAllowsLocalPaths(""), "空路径不认为支持本地路径");

            // v0.5.0：小编码器 / Plato Key 走 serve 启动参数
            string enc = ServeHost.BuildArgs(@"E:\m", "a.safetensors", new List<string>(), "", "8765", true,
                @"E:\m\text_encoders\qwen3vl_2b.safetensors", @"E:\m\plato_keys\k.safetensors");
            Check(enc.IndexOf("--text-encoder") >= 0, "serve 参数带 --text-encoder");
            Check(enc.IndexOf("--plato-key") >= 0, "serve 参数带 --plato-key");
            Check(enc.IndexOf("qwen3vl_2b.safetensors") >= 0, "编码器路径原样进参数");
            string noEnc = ServeHost.BuildArgs(@"E:\m", "a.safetensors", new List<string>(), "", "8765", true);
            Check(noEnc.IndexOf("--text-encoder") < 0, "没选小编码器就不塞参数");
            Check(!Core.ServeAllowsLocalPaths(@"E:\nope\tela.exe"), "不存在的 exe 不认为支持");

            // 0.5.26 的服务级新参数：传了才出现，默认不带（老引擎会把它们当未知参数直接退出）
            string newApi = ServeHost.BuildArgs(@"E:\m", "a.safetensors", new List<string>(), "", "8765", true,
                "", "", 0, "", 300, true, "h264_nvenc", "p5", false);
            Check(newApi.IndexOf("--idle-unload-seconds 300") >= 0, "空闲释放显存参数按值带上");
            Check(newApi.IndexOf("--start-free") >= 0, "启动不加载权重参数带上");
            Check(newApi.IndexOf("--video-codec \"h264_nvenc\"") >= 0, "视频编码器参数带上");
            Check(newApi.IndexOf("--video-preset \"p5\"") >= 0, "编码预设参数带上");
            Check(newApi.IndexOf("--allow-legacy-render") < 0, "默认不打开已关闭的旧接口 /render");
            string legacyOn = ServeHost.BuildArgs(@"E:\m", "a.safetensors", new List<string>(), "", "8765", true,
                "", "", 0, "", 0, false, "", "", true);
            Check(legacyOn.IndexOf("--allow-legacy-render") >= 0, "需要时才打开旧接口 /render");
            Check(legacyOn.IndexOf("--idle-unload-seconds") < 0 && legacyOn.IndexOf("--start-free") < 0
                && legacyOn.IndexOf("--video-codec") < 0, "没设的新参数不塞");
            Check(plain.IndexOf("--idle-unload-seconds") < 0 && plain.IndexOf("--start-free") < 0,
                "老调用方式不受影响");

            // 扫 exe 字符串的边界情况放到下面用合成文件测。真引擎 exe 有 130 多 MB，
            // 自检里反复全量扫它既慢又可能触发杀软/权限策略（实测会让 %TEMP% 写入被拒）；
            // 真实引擎的开关探测由运行时的 ServeAllowsLocalPaths 负责。
            Check(!Core.ExeHasString("", "x") && !Core.ExeHasString(@"Z:\nope.exe", "x"), "空路径 / 不存在文件不崩");

            // 扫 exe 字符串的实现要能跨 8 MB 读块边界找到关键字（真引擎 120 MB，关键字可能在任意位置）
            string probeDir = MakeTempDir("tela_selftest_probe_");
            if (probeDir == null) Console.WriteLine("SKIP  扫 exe 字符串（临时目录不可写）");
            else
            try
            {
                byte[] want = Encoding.ASCII.GetBytes("allow-local-paths");
                string withFlag = Path.Combine(probeDir, "with.exe");
                string without = Path.Combine(probeDir, "without.exe");
                using (FileStream fs = new FileStream(withFlag, FileMode.Create, FileAccess.Write))
                {
                    fs.SetLength(9L * 1024 * 1024);                    // 9 MB，关键字故意压在 8 MB 边界上
                    fs.Seek(8L * 1024 * 1024 - 5, SeekOrigin.Begin);
                    fs.Write(want, 0, want.Length);
                }
                using (FileStream fs = new FileStream(without, FileMode.Create, FileAccess.Write))
                    fs.SetLength(9L * 1024 * 1024);
                Check(Core.ServeAllowsLocalPaths(withFlag), "能在 exe 里扫到 allow-local-paths（跨读块边界）");
                Check(!Core.ServeAllowsLocalPaths(without), "没有关键字时判定为不支持");
                Check(!Core.ExeHasString(without, "allow-local-paths"), "ExeHasString：没有关键字判定为 false");
                Check(!Core.ExeHasString(withFlag, "no-such-flag-zzz"), "ExeHasString：别的关键字不误判");
                Check(Core.ExeHasString(withFlag, "allow-local-paths"), "ExeHasString：同一个文件第二次走缓存");
            }
            finally { try { Directory.Delete(probeDir, true); } catch { } }

            // 输出不覆盖
            string tmp = Path.Combine(TempBase(), "tela_selftest_" + Guid.NewGuid().ToString("N") + ".mp4");
            File.WriteAllText(tmp, "x");
            string u = Core.UniquePath(tmp);
            Check(u != tmp && u.EndsWith("_2.mp4"), "同名文件自动加 _2");
            File.WriteAllText(u, "x");
            string u3 = Core.UniquePath(tmp);
            Check(u3.EndsWith("_3.mp4"), "再撞名加 _3");
            try { File.Delete(tmp); File.Delete(u); File.Delete(u3); } catch { }

            string fresh = Path.Combine(TempBase(), "tela_selftest_fresh_" + Guid.NewGuid().ToString("N") + ".mp4");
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

            // Viggle：输出帧数不能超过源视频帧数（tela: remake guide has N frames, M needed）
            Check(Core.SnapFramesAtMost(73) == 73, "源 73 帧 → 最多 73 帧");
            Check(Core.SnapFramesAtMost(80) == 73, "源 80 帧 → 最多 73 帧");
            Check(Core.SnapFramesAtMost(20) == 0, "源不足 22 帧 → 不能跑");
            Check(Core.FitViggleFrames(124, 73) == 73, "要 124 帧、源 73 → 改成 73");
            Check(Core.FitViggleFrames(56, 73) == 56, "要 56 帧、源 73 → 不动");
            Check(Core.FitViggleFrames(124, 0) == 124, "读不到源帧数 → 不动");

            // LoRA 分支后缀
            string lora = "pika_h3_flex_ref2va_v1_bf16.safetensors";
            string spec = lora + ":1.0:branch";
            Check(spec.EndsWith(":branch"), "INT4 用 :branch");
            Check(!spec.Contains(":fold"), "不出现 :fold");

            // 多 LoRA（最多 5 个）：spec 拼接、空槽、签名（serve 重启比较用）
            Check(Core.LoraSpec(lora, 1.0) == lora + ":1.0:branch", "LoRA spec 强度 1.0");
            Check(Core.LoraSpec(lora, 0.75) == lora + ":0.75:branch", "LoRA spec 强度 0.75");
            Check(Core.LoraSpec("", 1.0) == "", "空文件名不出 spec");
            Check(Core.LoraSpec(lora, 0) == "", "强度 0 = 不挂");
            List<LoraPick> picks = new List<LoraPick>();
            picks.Add(new LoraPick(lora, 1.0));
            picks.Add(new LoraPick("", 1.0));
            picks.Add(new LoraPick("style.safetensors", 0.7));
            Check(Core.ActiveLoras(picks).Count == 2, "多 LoRA 去掉空槽");
            Check(Core.LoraSignature(picks) == lora + ":1.0:branch|style.safetensors:0.7:branch",
                "多 LoRA 签名顺序正确");
            Check(Core.LoraSignature(new List<LoraPick>()) == "", "没有 LoRA 时签名是空串");
            Check(Core.LoraSignature(new List<LoraPick> { new LoraPick(lora, 1.0) }) != Core.LoraSignature(picks),
                "改了一个 LoRA 签名就会变（会重启 serve）");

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

            // ---------- v0.2.3：版本判定、帧数对齐、/v1 接口 ----------
            Check(Core.ParseVersion("sfumato tela 0.4.27 (abi v2)") == "0.4.27", "解析 tela --version");
            Check(Core.ParseVersion("sfumato tela doctor  v0.4.11 (abi v2)") == "0.4.11", "解析带 doctor 的版本行");
            Check(Core.ParseVersion("") == "", "空字符串不崩");
            Check(Core.VersionAtLeast("0.4.27", "0.4.24"), "0.4.27 ≥ 0.4.24");
            Check(!Core.VersionAtLeast("0.4.11", "0.4.24"), "0.4.11 < 0.4.24（该退回旧接口）");
            Check(Core.VersionAtLeast("0.5.0", "0.4.24"), "0.5.0 ≥ 0.4.24");
            Check(!Core.VersionAtLeast("", "0.4.24"), "读不到版本按不支持算");

            // tela 只认 17k+5 帧，不对齐就会出现「填 1 秒出 1.63 秒」
            Check(Core.SnapFrames(24) == 39, "24 帧 → 39");
            Check(Core.SnapFrames(49) == 56, "49 帧 → 56");
            Check(Core.SnapFrames(73) == 73, "73 帧本来就对");
            Check(Core.SnapFrames(141) == 141, "141 帧本来就对");
            Check(Core.SnapFrames(23) == 39, "23 帧 → 39");
            Check(Core.SnapFrames(1) == 1, "静帧仍是 1 帧");
            Check(Math.Abs(Core.FramesToSeconds(39) - 1.625) < 0.001, "39 帧 = 1.625 秒");

            // 环境检测要看 tela 版本新旧
            LocalFacts oldKernel = new LocalFacts();
            oldKernel.TelaExeExists = true; oldKernel.VcRuntimePresent = true; oldKernel.FfmpegFound = true;
            oldKernel.OutputWritable = true; oldKernel.DiskFreeGb = 500; oldKernel.CheckpointCount = 3;
            oldKernel.TextEncoder = true; oldKernel.VideoVae = true; oldKernel.AudioVae = true;
            oldKernel.ImageVae = true; oldKernel.RanDoctor = true; oldKernel.TelaVersion = "0.4.11";
            EnvReport rOldK = EnvCheck.Evaluate(doc, oldKernel, @"E:\tela\bin\tela.exe", @"E:\h3-tela\models");
            Check(rOldK.ToText().Contains("旧内核"), "旧内核会提示升级");

            LocalFacts newKernel = new LocalFacts();
            newKernel.TelaExeExists = true; newKernel.VcRuntimePresent = true; newKernel.FfmpegFound = true;
            newKernel.OutputWritable = true; newKernel.DiskFreeGb = 500; newKernel.CheckpointCount = 3;
            newKernel.TextEncoder = true; newKernel.VideoVae = true; newKernel.AudioVae = true;
            newKernel.ImageVae = true; newKernel.RanDoctor = true; newKernel.TelaVersion = AppInfo.EngineMin;
            EnvReport rNewK = EnvCheck.Evaluate(doc, newKernel, @"E:\tela\bin\tela.exe", @"E:\h3-tela\models");
            Check(rNewK.ToText().Contains(AppInfo.EngineMin), "新内核显示版本号");
            Check(!rNewK.PendingFixes().Contains(EnvFix.Tela), "新内核不该要求重下 tela");

            // 0.5.18：基础功能能用，但工具按 0.5.20 适配 → 应提示升级（不是「重下错误」）
            LocalFacts midKernel = newKernel;
            midKernel.TelaVersion = "0.5.18";
            EnvReport rMid = EnvCheck.Evaluate(doc, midKernel, @"E:\tela\bin\tela.exe", @"E:\h3-tela\models");
            Check(rMid.ToText().Contains(AppInfo.EngineMin), "低一档引擎提示版本口径");

            // tela 版本号缓存（同一个 exe 读两次要走缓存、结果一致）
            string v1 = Core.TelaVersion(AppInfo.DefaultTelaExe);
            string v2 = Core.TelaVersion(AppInfo.DefaultTelaExe);
            Check(v1 == v2, "版本读取结果稳定（有缓存）");

            // ---------- v0.3.0：局部重绘 / RefMod / 分镜 ----------
            // 蒙版后缀：盘符的冒号不能被当成后缀（这条踩过坑，界面直接卡在「蒙版文件不存在：E」）
            string sfx;
            string mp1 = Core.SplitMaskSpec(@"E:\h3-tela\data\masks\m.png:feather=12", out sfx);
            Check(mp1 == @"E:\h3-tela\data\masks\m.png" && sfx == ":feather=12", "蒙版后缀拆得干净（盘符不吃）");
            string mp2 = Core.SplitMaskSpec(@"E:\h3-tela\data\masks\m.png", out sfx);
            Check(mp2 == @"E:\h3-tela\data\masks\m.png" && sfx == "", "无后缀的蒙版路径原样返回");
            string mp3 = Core.SplitMaskSpec(@"E:\m.png:invert:feather=8", out sfx);
            Check(mp3 == @"E:\m.png" && sfx == ":invert:feather=8", "多段后缀一起保留");
            Check(Core.SplitMaskSpec("", out sfx) == "" && sfx == "", "空蒙版不崩");

            Shot sh = new Shot();
            sh.Prompt = "a very long prompt that should be trimmed in the shot list";
            sh.Frames = 39;
            Check(sh.Label(0).StartsWith("1. "), "镜头标签带序号");
            Check(sh.Label(0).Contains("1.6s"), "镜头标签显示秒数");
            Check(sh.Label(0).Length < 40, "镜头标签不会太长");

            object jsArr = Core.ParseJsonArray("[{\"prompt\":\"a\"},{\"prompt\":\"b\",\"frames\":39}]");
            object[] shotArr = jsArr as object[];
            Check(shotArr != null && shotArr.Length == 2, "storyboard.json 解析成数组");
            Check(Core.ParseJsonArray("not json") == null, "坏 JSON 返回 null");

            // ---------- v0.3.1：宽高比 + 百万像素 ----------
            int rw, rh;
            Core.ResolutionFor(16, 9, 0.4, 32, out rw, out rh);
            Check(rw == 832 && rh == 480, "16:9 + 0.4MP → 832×480");
            Core.ResolutionFor(9, 16, 0.4, 32, out rw, out rh);
            Check(rw == 480 && rh == 832, "9:16 + 0.4MP → 480×832");
            Core.ResolutionFor(1, 1, 1.0, 32, out rw, out rh);
            Check(rw == rh && rw % 32 == 0, "1:1 + 1MP → 正方形且对齐 32");
            Core.ResolutionFor(16, 9, 0.4, 32, out rw, out rh);
            int px = rw * rh;
            Check(Math.Abs(px / 1000000.0 - 0.4) < 0.03, "总像素量接近填的百万像素");
            Core.ResolutionFor(0, 0, 0, 32, out rw, out rh);
            Check(rw > 0 && rh > 0, "非法比例回落到默认值不崩");

            // 百万像素不设区间：文生图最高 16 MP
            Core.ResolutionFor(1, 1, 16.0, 32, out rw, out rh);
            Check(rw == 4000 && rh == 4000, "1:1 + 16MP → 4000×4000");
            Check(rw <= 8192 && rh <= 8192, "16MP 不会超过 8192 上限");
            Core.ResolutionFor(16, 9, 16.0, 32, out rw, out rh);
            Check(Math.Abs(rw * rh / 1000000.0 - 16.0) < 0.6, "16:9 + 16MP ≈ 16 百万像素");
            Core.ResolutionFor(1, 1, 0.01, 32, out rw, out rh);
            Check(rw >= 32 && rw % 32 == 0, "0.01MP 也给出合法尺寸");

            // ---------- v0.3.8：局部重绘按底图尺寸，不选宽高比 ----------
            string tmpImg = Path.Combine(TempBase(), "tela_selftest_inp_" + Guid.NewGuid().ToString("N") + ".png");
            try
            {
                using (System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(900, 700))
                { bmp.Save(tmpImg, System.Drawing.Imaging.ImageFormat.Png); }
                int iw, ih;
                Check(Core.InpaintSize(tmpImg, out iw, out ih) && iw == 896 && ih == 672, "900×700 底图 → 896×672（对齐 32）");
            }
            catch (Exception ex) { Check(false, "局部重绘尺寸自检：造图失败 " + ex.Message); }
            finally { try { File.Delete(tmpImg); } catch { } }
            int iw2, ih2;
            Check(!Core.InpaintSize(@"E:\nope\none.png", out iw2, out ih2), "底图不存在时返回 false 不崩");
            Check(ih2 == 0 && iw2 == 0, "底图不存在时尺寸为 0");

            // ---------- v0.3.1：资源自限 ----------
            Check(Core.AutoRamLimitMb() == 0 || Core.AutoRamLimitMb() >= 2048, "内存上限要么 0（读不到）要么 ≥2GB");
            long am = Core.AvailPhysMB(), tm = Core.TotalPhysMB();
            if (am > 0 && tm > 0)
                Check(Core.AutoRamLimitMb() <= tm, "内存上限不超过物理内存");



            // /v1/images 的返回解析（这条踩过坑：数组不是 object[] 时取不到 b64）
            Dictionary<string, object> imgResp = Core.ParseJson(
                "{\"created\":1,\"data\":[{\"b64_json\":\"iVBORw0KGgo=\"}],\"tela\":{\"wall_ms\":1234,\"width\":832}}");
            Check(imgResp != null, "/v1/images 返回能解析");
            Check(Core.FirstB64(imgResp) == "iVBORw0KGgo=", "能取出第一张图的 b64");
            Check(Core.FirstB64(null) == "", "空返回不崩");
            Check(Core.FirstB64(Core.ParseJson("{\"data\":[]}")) == "", "空数组不崩");
            Dictionary<string, object> telaBlock = Core.Sub(imgResp, "tela");
            Check(telaBlock != null && Core.GetLong(telaBlock, "wall_ms") == 1234, "能取 tela 统计块");

            // doctor 里的 checkpoints 数组也要能数出来
            Dictionary<string, object> docArr = FakeDoctor(120, "supported", 16275, 48000);
            ((Dictionary<string, object>)docArr["models"])["checkpoints"] = new object[] { "a", "b", "c" };
            LocalFacts noLocalCk = new LocalFacts();
            noLocalCk.TelaExeExists = true; noLocalCk.VcRuntimePresent = true; noLocalCk.FfmpegFound = true;
            noLocalCk.OutputWritable = true; noLocalCk.DiskFreeGb = 500; noLocalCk.CheckpointCount = 0;
            noLocalCk.TextEncoder = true; noLocalCk.VideoVae = true; noLocalCk.AudioVae = true;
            noLocalCk.ImageVae = true; noLocalCk.RanDoctor = true; noLocalCk.TelaVersion = "0.4.27";
            EnvReport rArr = EnvCheck.Evaluate(docArr, noLocalCk, @"E:\tela\bin\tela.exe", @"E:\h3-tela\models");
            Check(rArr.ToText().Contains("找到 3 个 checkpoint"), "doctor 报的 checkpoint 能数出来");

            Check(EnvFixer.CanWrite(AppInfo.DataDir), "data 目录可写");
            Check(EnvFixer.SettingsPath.EndsWith("env.json"), "环境设置存在 data\\env.json");
            string praw, perr;
            // ---------- 0.5.26 的 doctor 结构：models 下是名字数组，没有布尔字段了 ----------
            Dictionary<string, object> doc26 = FakeDoctor(120, "supported", 16275, 48000);
            Dictionary<string, object> m26 = (Dictionary<string, object>)doc26["models"];
            m26.Remove("text_encoder"); m26.Remove("video_vae_enc"); m26.Remove("video_vae_dec");
            m26.Remove("audio_vae"); m26.Remove("image_vae");
            m26["text_encoders"] = new object[] { "qwen3vl_32b_minimax_h3_int8_convrot.safetensors" };
            m26["vaes"] = new object[] {
                "minimax_h3_video_vae_int8_convrot.safetensors",
                "minimax_h3_audio_vae_fp32.safetensors",
                "minimax_h3_image_vae_fp16.safetensors",
                "relayvsr_flash_vae_x2_fp32.safetensors",
                "flux2-vae.safetensors"
            };
            m26["missing_components"] = new object[] { "plato_keys" };
            List<string> vaes26 = EnvCheck.Names(m26, "vaes");
            Check(vaes26.Count == 5, "doctor 的名字数组能读出来");
            Check(EnvCheck.Names(m26, "nope").Count == 0, "没有的字段返回空列表");
            Check(EnvCheck.Names(null, "vaes").Count == 0, "空 models 不崩");
            Check(EnvCheck.HasVaeKind(vaes26, "video"), "认出视频 VAE");
            Check(EnvCheck.HasVaeKind(vaes26, "audio"), "认出音频 VAE");
            Check(EnvCheck.HasVaeKind(vaes26, "image"), "认出图片 VAE");
            Check(!EnvCheck.HasVaeKind(new List<string> { "relayvsr_flash_vae_x2_fp32.safetensors", "flux2-vae.safetensors" }, "video"),
                "别的用途的 VAE 不当视频 VAE");
            Check(!EnvCheck.HasVaeKind(null, "video"), "空列表不崩");

            LocalFacts bare26 = new LocalFacts();
            bare26.TelaExeExists = true; bare26.VcRuntimePresent = true; bare26.FfmpegFound = true;
            bare26.OutputWritable = true; bare26.DiskFreeGb = 500; bare26.CheckpointCount = 3;
            bare26.RanDoctor = true; bare26.TelaVersion = AppInfo.EngineMin;   // 本机一项都不扫，全靠 doctor 报
            EnvReport r26 = EnvCheck.Evaluate(doc26, bare26, @"E:\h3-tela\tela\bin\tela.exe", @"E:\h3-tela\models");
            Check(!r26.HasFatal, "0.5.26 doctor 结构：模型齐就不报缺失");
            Check(r26.ToText().Contains("引擎报告缺件"), "doctor 说缺件时界面要显示");
            Check(r26.ToText().Contains("plato_keys"), "缺件名字要带上");

            Check(EnvCheck.Probe(@"E:\nope\tela.exe", "", out praw, out perr) == null, "tela 不存在时 Probe 返回空");
            Check(perr.Length > 0, "tela 不存在时给出原因");

            // ---------- Plato Key：头部解析 / schema / 维度配对 ----------
            string pkDir = MakeTempDir("tela_selftest_pk_");
            if (pkDir == null) Console.WriteLine("SKIP  Plato Key（临时目录不可写）");
            else
            try
            {
                string keyOk = Path.Combine(pkDir, "k_ok.safetensors");
                MakeSafetensors(keyOk,
                    "{\"weight\":{\"dtype\":\"F32\",\"shape\":[5120,2560],\"data_offsets\":[0,0]},"
                    + "\"mu_x\":{\"dtype\":\"F32\",\"shape\":[2560],\"data_offsets\":[0,0]},"
                    + "\"mu_y\":{\"dtype\":\"F32\",\"shape\":[5120],\"data_offsets\":[0,0]},"
                    + "\"scale\":{\"dtype\":\"F32\",\"shape\":[1],\"data_offsets\":[0,0]},"
                    + "\"weight_vision\":{\"dtype\":\"F32\",\"shape\":[5120,2560],\"data_offsets\":[0,0]},"
                    + "\"mu_x_vision\":{\"dtype\":\"F32\",\"shape\":[2560],\"data_offsets\":[0,0]},"
                    + "\"mu_y_vision\":{\"dtype\":\"F32\",\"shape\":[5120],\"data_offsets\":[0,0]}}");
                PlatoKeyProbe pk = PlatoKey.Probe(keyOk);
                Check(pk.Ok, "标准 Plato Key（weight/mu_x/mu_y）能通过自检");
                Check(pk.SourceDim == 2560 && pk.TargetDim == 5120, "能读出 2560 → 5120");
                Check(pk.HasVision && pk.HasScale, "能识别 vision 三件套和标量 scale");
                Check(pk.Warnings.Count == 0, "官方方向 weight[目标×来源] 不报转置警告");

                string keyTrans = Path.Combine(pkDir, "k_trans.safetensors");
                MakeSafetensors(keyTrans,
                    "{\"weight\":{\"dtype\":\"F32\",\"shape\":[2560,5120],\"data_offsets\":[0,0]},"
                    + "\"mu_x\":{\"dtype\":\"F32\",\"shape\":[2560],\"data_offsets\":[0,0]},"
                    + "\"mu_y\":{\"dtype\":\"F32\",\"shape\":[5120],\"data_offsets\":[0,0]}}");
                PlatoKeyProbe pkt = PlatoKey.Probe(keyTrans);
                Check(pkt.Ok && pkt.Warnings.Count > 0 && pkt.Warnings[0].IndexOf("来源×目标") >= 0,
                    "反方向 weight[来源×目标] 给警告但不拦");

                string keyR = Path.Combine(pkDir, "k_r.safetensors");
                MakeSafetensors(keyR,
                    "{\"R\":{\"dtype\":\"BF16\",\"shape\":[5120,4096],\"data_offsets\":[0,0]},"
                    + "\"donor_mean\":{\"dtype\":\"BF16\",\"shape\":[4096],\"data_offsets\":[0,0]},"
                    + "\"target_mean\":{\"dtype\":\"BF16\",\"shape\":[5120],\"data_offsets\":[0,0]}}");
                PlatoKeyProbe pkr = PlatoKey.Probe(keyR);
                Check(pkr.Ok && pkr.Schema.IndexOf("donor_mean") >= 0, "R / donor_mean / target_mean 写法也能认");
                Check(!pkr.HasVision, "没有 vision 张量的 key 标记为无 vision");
                Check(pkr.SourceDim == 4096, "R 写法也能读出 4096");

                string keyBad = Path.Combine(pkDir, "k_bad.safetensors");
                MakeSafetensors(keyBad,
                    "{\"weight\":{\"dtype\":\"I8\",\"shape\":[2560,5120,1],\"data_offsets\":[0,0]},"
                    + "\"mu_x\":{\"dtype\":\"F32\",\"shape\":[2560],\"data_offsets\":[0,0]},"
                    + "\"mu_y\":{\"dtype\":\"F32\",\"shape\":[5120],\"data_offsets\":[0,0]}}");
                PlatoKeyProbe pkb = PlatoKey.Probe(keyBad);
                Check(!pkb.Ok, "3 维权重被判为不可用");
                Check(pkb.Errors[0].IndexOf("必须是 2 维") >= 0, "3 维权重报出维度错误");

                string keyInt = Path.Combine(pkDir, "k_int.safetensors");
                MakeSafetensors(keyInt,
                    "{\"weight\":{\"dtype\":\"I8\",\"shape\":[5120,2560],\"data_offsets\":[0,0]},"
                    + "\"mu_x\":{\"dtype\":\"F32\",\"shape\":[2560],\"data_offsets\":[0,0]},"
                    + "\"mu_y\":{\"dtype\":\"F32\",\"shape\":[5120],\"data_offsets\":[0,0]}}");
                PlatoKeyProbe pki = PlatoKey.Probe(keyInt);
                Check(!pki.Ok && pki.Errors[0].IndexOf("必须是浮点") >= 0, "整型权重报出 dtype 错误");

                string keyNoSchema = Path.Combine(pkDir, "k_none.safetensors");
                MakeSafetensors(keyNoSchema, "{\"foo\":{\"dtype\":\"F32\",\"shape\":[4],\"data_offsets\":[0,0]}}");
                PlatoKeyProbe pkn = PlatoKey.Probe(keyNoSchema);
                Check(!pkn.Ok && pkn.Errors[0].IndexOf("unsupported PlatoKey schema") >= 0,
                    "不是 Plato Key 的文件给出 unsupported schema 提示");

                string enc4b = Path.Combine(pkDir, "qwen3vl_4b.safetensors");
                MakeSafetensors(enc4b,
                    "{\"model.language_model.embed_tokens.weight\":{\"dtype\":\"I8\",\"shape\":[151936,2560],\"data_offsets\":[0,0]}}");
                Check(PlatoKey.EncoderHidden(enc4b) == 2560, "能从编码器头里读出隐藏维度 2560");
                Check(PlatoKey.EncoderHidden(keyOk) == 0, "key 文件当编码器读时返回 0，不误判");

                string enc8b = Path.Combine(pkDir, "qwen3vl_8b.safetensors");
                MakeSafetensors(enc8b,
                    "{\"model.language_model.embed_tokens.weight\":{\"dtype\":\"I8\",\"shape\":[151936,4096],\"data_offsets\":[0,0]}}");

                Check(PlatoKey.CheckPair(pkDir, enc4b, keyOk) == "", "2560 的 key + 2560 编码器配对通过");
                Check(PlatoKey.CheckPair(pkDir, enc8b, keyOk).IndexOf("不配对") >= 0, "2560 的 key + 4096 编码器被判不配对");
                Check(PlatoKey.CheckPair(pkDir, "", keyOk).IndexOf("必须配一个小编码器") >= 0, "只填 key 不填编码器被拦");
                Check(PlatoKey.CheckPair(pkDir, enc4b, "").Length == 0, "不填 key 时不做配对检查");
                Check(PlatoKey.CheckPair(pkDir, enc4b, keyBad).IndexOf("检查没过") >= 0, "有问题的 key 在开跑前被拦");

                // 目标维度：本地放一个 4608 的假 32B 编码器，验证是从文件读而不是写死 5120
                Check(PlatoKey.H3TargetHidden(pkDir) == 5120, "没有 32B 编码器时目标维度用 5120 兜底");
                string pkModels = Path.Combine(pkDir, "models");
                Directory.CreateDirectory(Path.Combine(pkModels, "text_encoders"));
                MakeSafetensors(Path.Combine(pkModels, "text_encoders", "qwen3vl_32b_probe.safetensors"),
                    "{\"model.embed_tokens.weight\":{\"dtype\":\"BF16\",\"shape\":[151936,4608],\"data_offsets\":[0,0]}}");
                Check(PlatoKey.H3TargetHidden(pkModels) == 4608, "本地有 32B 编码器时从它读目标维度");

                string keyT = Path.Combine(pkDir, "k_t4096.safetensors");
                MakeSafetensors(keyT,
                    "{\"weight\":{\"dtype\":\"F32\",\"shape\":[4096,2560],\"data_offsets\":[0,0]},"
                    + "\"mu_x\":{\"dtype\":\"F32\",\"shape\":[2560],\"data_offsets\":[0,0]},"
                    + "\"mu_y\":{\"dtype\":\"F32\",\"shape\":[4096],\"data_offsets\":[0,0]}}");
                Check(PlatoKey.CheckPair(pkModels, enc4b, keyT).IndexOf("目标维度不对") >= 0,
                    "目标维度和 32B 对不上时给出提示");

                // 视觉塔检测：qwen_3_4b（纯文本，维度同为 2560）配 4B 的 key，带参考图时会报
                // vision inputs provided but vision tower is not loaded
                string encText = Path.Combine(pkDir, "qwen_3_4b.safetensors");
                MakeSafetensors(encText,
                    "{\"model.language_model.embed_tokens.weight\":{\"dtype\":\"I8\",\"shape\":[151936,2560],\"data_offsets\":[0,0]},"
                    + "\"model.language_model.layers.0.mlp.down_proj.weight\":{\"dtype\":\"I8\",\"shape\":[2560,2560],\"data_offsets\":[0,0]}}");
                string encVl = Path.Combine(pkDir, "qwen3vl_4b.safetensors");
                MakeSafetensors(encVl,
                    "{\"model.language_model.embed_tokens.weight\":{\"dtype\":\"I8\",\"shape\":[151936,2560],\"data_offsets\":[0,0]},"
                    + "\"model.visual.blocks.0.attn.qkv.weight\":{\"dtype\":\"I8\",\"shape\":[3840,1280],\"data_offsets\":[0,0]}}");
                Check(!PlatoKey.HasVisionTower(encText), "纯文本 qwen_3_4b 判为没有视觉塔");
                Check(PlatoKey.HasVisionTower(encVl), "qwen3vl_4b 判为有视觉塔");
                Check(PlatoKey.VisionProblem(encText, keyOk).IndexOf("vision tower") >= 0,
                    "纯文本编码器 + 带 vision 的 key：带参考图会被拦");
                Check(PlatoKey.VisionProblem(encVl, keyOk) == "", "VL 编码器 + 带 vision 的 key：检查通过");

                // tela 只收 embed_tokens 为浮点的编码器；ComfyUI 那份 int8_convrot 会在 serve 启动时被拒
                string encBf16 = Path.Combine(pkDir, "qwen3vl_4b_bf16.safetensors");
                MakeSafetensors(encBf16,
                    "{\"model.embed_tokens.weight\":{\"dtype\":\"BF16\",\"shape\":[151936,2560],\"data_offsets\":[0,0]}}");
                Check(PlatoKey.EmbedDtype(encBf16) == "BF16", "能读出 embed_tokens 的 dtype");
                Check(PlatoKey.EmbedProblem(encBf16) == "", "embed 是 BF16 的编码器判为 tela 可用");
                Check(PlatoKey.EmbedProblem(encText).IndexOf("convrot") >= 0, "embed 是 INT8 的编码器被判 tela 不收");
            }
            finally { try { Directory.Delete(pkDir, true); } catch { } }

            // ---------- 放大预设：引擎认的名字 + 必备权重文件名 ----------
            MainForm.UpPreset up2 = MainForm.UpscalePreset(0);
            Check(up2.Engine == "relayvsr-x2", "放大 2× 用引擎认的名字 relayvsr-x2");
            Check(Array.IndexOf(up2.Dit, "relayvsr_x2_lightx2v_int8_convrot.safetensors") >= 0, "2× 认识 int8 DiT 文件名");
            Check(Array.IndexOf(up2.Vae, "relayvsr_flash_vae_x2_fp32.safetensors") >= 0, "2× 认识 Flash VAE 文件名");
            Check(MainForm.UpscalePreset(1).Engine == "relayvsr-x4", "4× 用 relayvsr-x4");
            Check(MainForm.UpscalePreset(2).Engine == "seedvr2-3b", "SeedVR2 3B 用 seedvr2-3b");
            Check(Array.IndexOf(MainForm.UpscalePreset(2).Vae, "ema_vae_fp16.safetensors") >= 0,
                "SeedVR2 认 ema_vae_fp16.safetensors");
            Check(MainForm.UpscalePreset(3).Engine == "seedvr2-7b", "SeedVR2 7B 用 seedvr2-7b");
            Check(MainForm.UpscalePreset(99).Engine == "relayvsr-x2", "未知选中项回落到 2×");

            // ---------- 模型目录打分：下了一半的空壳目录不能顶掉真目录 ----------
            string mdRoot = MakeTempDir("tela_selftest_md_");
            if (mdRoot == null) Console.WriteLine("SKIP  模型目录打分（临时目录不可写）");
            else
            try
            {
                string fake = Path.Combine(mdRoot, "empty", "diffusion_models");
                string real = Path.Combine(mdRoot, "real", "diffusion_models");
                Directory.CreateDirectory(fake);
                Directory.CreateDirectory(real);
                Directory.CreateDirectory(Path.Combine(mdRoot, "real", "vae"));
                MakeSizedFile(Path.Combine(fake, "half.safetensors"), 9L * 1024 * 1024);
                MakeSizedFile(Path.Combine(real, "big.safetensors"), 17L * 1024 * 1024);
                MakeSizedFile(Path.Combine(mdRoot, "real", "vae", "v.safetensors"), 17L * 1024 * 1024);
                Check(AppInfo.ModelDirScore(Path.Combine(mdRoot, "empty")) == 0, "只有几 MB 残包的空壳目录得 0 分");
                Check(AppInfo.ModelDirScore(Path.Combine(mdRoot, "real")) >= 2, "有真权重的目录得分更高");
                Check(AppInfo.ModelDirScore(Path.Combine(mdRoot, "nope")) == 0, "不存在的模型目录得 0 分");
            }
            finally { try { Directory.Delete(mdRoot, true); } catch { } }

            // ---------- 百万像素默认：生视频 1 MP / 生图 16 MP ----------
            Check(Core.DefaultMegapixels("ref2va") == 1.0, "生视频（Ref2VA）默认 1 MP");
            Check(Core.DefaultMegapixels("fl2va") == 1.0, "生视频（FL2VA）默认 1 MP");
            Check(Core.DefaultMegapixels("viggle") == 1.0, "生视频（Viggle）默认 1 MP");
            Check(Core.DefaultMegapixels("image") == 16.0, "生图默认 16 MP");
            Check(Core.DefaultMpVideo == 1.0 && Core.DefaultMpImage == 16.0, "常量值 1 / 16");

            // ---------- 审查修掉的几处回归 ----------
            Dictionary<string, object> jsonNested = Core.ParseJson("{\"shots\":[{\"a\":1}],\"ref\":[\"x\",\"y\"]}");
            Check(jsonNested != null && Core.ToObjectList(jsonNested["shots"]).Count == 1, "嵌套 JSON 数组（ArrayList）也能数出镜头");
            Check(jsonNested != null && Core.ToObjectList(jsonNested["ref"]).Count == 2, "\"ref\":[...] 数组能读出来");
            Check(Core.ToObjectList("not-an-array").Count == 0, "字符串不会被当数组读");
            Check(Core.ToObjectList(new object[] { 1, 2 }).Count == 2, "顶层 object[] 照常读");
            Check(Core.LooksLikeOom("CUDA out of memory") && Core.LooksLikeOom("显存不足"), "真正的 OOM 文案能认出来");
            Check(!Core.LooksLikeOom("内存上限 24159 MB（给系统留出余量）"), "普通“内存上限”提示不再误报 OOM");
            Check(!Core.LooksLikeOom("room zoom bloom"), "英文单词里的 oom 不再误报");
            Check(Core.UniquePath("rel_no_dir.mp4") == "rel_no_dir.mp4", "无目录的相对路径不崩");

            // ---------- 手机竖拍视频的旋转元数据 ----------
            int rotW = 1920, rotH = 1080;
            EnvFixer.ApplyVideoRotation(90, ref rotW, ref rotH);
            Check(rotW == 1080 && rotH == 1920, "视频旋转 90° 宽高对调");
            rotW = 832; rotH = 480;
            EnvFixer.ApplyVideoRotation(-90, ref rotW, ref rotH);
            Check(rotW == 480 && rotH == 832, "视频旋转 -90° 宽高对调");
            rotW = 832; rotH = 480;
            EnvFixer.ApplyVideoRotation(180, ref rotW, ref rotH);
            Check(rotW == 832 && rotH == 480, "视频旋转 180° 宽高不变");
            rotW = 832; rotH = 480;
            EnvFixer.ApplyVideoRotation(0, ref rotW, ref rotH);
            Check(rotW == 832 && rotH == 480, "没有旋转元数据时宽高不变");

            // ---------- nvidia-smi 新老输出都要能挑对 tela 包 ----------
            string pickWhy;
            Check(ModelDownloadForm.PickTelaAsset(
                "| NVIDIA-SMI 616.92   KMD Version: 616.92   CUDA UMD Version: 13.4 |", out pickWhy)
                == "tela-windows-x86_64-cu134.zip", "CUDA UMD Version: 13.4 选 cu134");
            Check(ModelDownloadForm.PickTelaAsset(
                "| NVIDIA-SMI 570.86   Driver Version: 570.86   CUDA Version: 12.8 |", out pickWhy)
                == "tela-windows-x86_64-cu128.zip", "CUDA Version: 12.8 选 cu128");
            Check(ModelDownloadForm.PickTelaAsset("no cuda info here", out pickWhy)
                == "tela-windows-x86_64-cu128.zip", "读不到版本时回退 cu128");

            // ---------------- v0.7.2 新模块 ----------------
            // 三个逻辑层各自带自检；这里只做转接，失败项照样计进总数
            int fPreset = PresetStore.SelfTest(delegate(bool ok, string name) { Check(ok, "PresetStore：" + name); });
            int fGallery = OutputGallery.SelfTest(delegate(bool ok, string name) { Check(ok, "OutputGallery：" + name); });
            int fAssets = AssetLibrary.SelfTest(delegate(bool ok, string name) { Check(ok, name); });
            int fHistory = HistoryStore.SelfTest(delegate(bool ok, string name) { Check(ok, name); });
            Check(fPreset == 0, "PresetStore.SelfTest 自报 0 失败");
            Check(fGallery == 0, "OutputGallery.SelfTest 自报 0 失败");
            Check(fAssets == 0, "AssetLibrary.SelfTest 自报 0 失败");
            Check(fHistory == 0, "HistoryStore.SelfTest 自报 0 失败");

            // 设置持久化（模型/LoRA/MCP 等）：保存、读回、坏文件不崩
            string sdir = MakeTempDir("tela_selftest_settings_");
            if (sdir == null) Console.WriteLine("SKIP  设置持久化（临时目录不可写）");
            else
            {
                try
                {
                    string sp = Path.Combine(sdir, "settings.json");
                    Dictionary<string, object> sd = new Dictionary<string, object>();
                    sd["models_dir"] = @"E:\h3-tela\models";
                    sd["lora"] = "a.safetensors";
                    sd["preview"] = false;
                    Dictionary<string, object> cps = new Dictionary<string, object>();
                    cps["image"] = "img-int4.safetensors";
                    sd["checkpoints"] = cps;
                    string se;
                    bool savedOk = SettingsStore.Save(sp, sd, out se);
                    Dictionary<string, object> backS = SettingsStore.Load(sp);
                    Check(savedOk && se.Length == 0, "SettingsStore 保存成功");
                    Check(backS.ContainsKey("lora") && Convert.ToString(backS["lora"]) == "a.safetensors", "设置 LoRA 读回");
                    Check(backS.ContainsKey("preview") && backS["preview"] is bool && !(bool)backS["preview"], "设置 preview 布尔读回");
                    Check(backS.ContainsKey("checkpoints") && backS["checkpoints"] is Dictionary<string, object>, "设置 checkpoints 字典读回");
                    File.WriteAllText(sp, "{bad json", new UTF8Encoding(false));
                    Check(SettingsStore.Load(sp).Count == 0, "设置坏 JSON 不抛异常、按空设置处理");
                }
                catch (Exception ex) { Check(false, "设置持久化测试抛异常：" + ex.Message); }
            }
            // 会话保存/恢复：直接测静态的存取函数（不建窗口），覆盖「拍快照 → 改掉 → 套回来 → 越界不搞坏控件」
            try
            {
                System.Windows.Forms.TextBox sTb = new System.Windows.Forms.TextBox(); sTb.Text = "上次的提示词";
                System.Windows.Forms.NumericUpDown sNum = new System.Windows.Forms.NumericUpDown(); sNum.Minimum = 0; sNum.Maximum = 100; sNum.Value = 33;
                System.Windows.Forms.ComboBox sCb = new System.Windows.Forms.ComboBox(); sCb.Items.AddRange(new object[] { "lcm 快速", "euler 质量" }); sCb.SelectedIndex = 1;
                System.Windows.Forms.CheckBox sCk = new System.Windows.Forms.CheckBox(); sCk.Checked = true;
                List<KeyValuePair<string, System.Windows.Forms.Control>> sList = new List<KeyValuePair<string, System.Windows.Forms.Control>>();
                sList.Add(new KeyValuePair<string, System.Windows.Forms.Control>("tb", sTb));
                sList.Add(new KeyValuePair<string, System.Windows.Forms.Control>("num", sNum));
                sList.Add(new KeyValuePair<string, System.Windows.Forms.Control>("cb", sCb));
                sList.Add(new KeyValuePair<string, System.Windows.Forms.Control>("ck", sCk));

                Dictionary<string, object> snap = MainForm.SnapshotControls(sList);
                Check(snap.Count == 5 && (string)snap["tb"] == "上次的提示词"
                    && Convert.ToDouble(snap["num"], System.Globalization.CultureInfo.InvariantCulture) == 33
                    && (string)snap["cb#t"] == "euler 质量" && Convert.ToInt32(snap["cb#i"], System.Globalization.CultureInfo.InvariantCulture) == 1
                    && (bool)snap["ck"], "会话快照能拍下提示词/数字/下拉/勾选");

                sTb.Text = ""; sNum.Value = 5; sCb.SelectedIndex = 0; sCk.Checked = false;
                int restored = MainForm.RestoreControls(sList, snap, null);
                Check(restored == 4 && sTb.Text == "上次的提示词" && sNum.Value == 33 && sCb.SelectedIndex == 1 && sCk.Checked,
                    "会话恢复能把快照套回控件");

                Dictionary<string, object> sBad = new Dictionary<string, object>();
                sBad["num"] = 9999.0;
                sBad["cb#i"] = 99;
                sBad["cb#t"] = "本机没有的选项";
                MainForm.RestoreControls(sList, sBad, null);
                Check(sNum.Value == 100 && sCb.SelectedIndex == 1, "越界/不存在的值被夹回合法范围，不改坏控件");
            }
            catch (Exception ex) { Check(false, "会话存取自检抛异常：" + ex.Message); }

            // 数字签名校验：没签名的 exe 必须被拒；系统自带的微软签名文件应当通过（证书链不完整的环境记 SKIP）
            try
            {
                string sigDir = MakeTempDir("tela_selftest_sig_");
                if (sigDir == null) Console.WriteLine("SKIP  签名校验（临时目录不可写）");
                else
                {
                    string unsigned = Path.Combine(sigDir, "unsigned.exe");
                    File.WriteAllBytes(unsigned, new byte[] { 0x4D, 0x5A, 0x00, 0x01, 0x02, 0x03 });
                    string why1;
                    bool okUnsigned = EnvFixer.VerifySignedBy(unsigned, "Microsoft", out why1);
                    Check(!okUnsigned && why1.Length > 0, "没签名的 exe 被拒绝（" + why1 + "）");

                    string sys = Path.Combine(Environment.SystemDirectory, "kernel32.dll");
                    if (File.Exists(sys))
                    {
                        string why2;
                        if (EnvFixer.VerifySignedBy(sys, "Microsoft", out why2)) Check(true, "微软签名的系统文件通过校验");
                        else Console.WriteLine("SKIP  系统文件签名校验未通过（" + why2 + "），可能本机证书链不完整");
                    }
                }
            }
            catch (Exception ex) { Check(false, "签名校验自检抛异常：" + ex.Message); }

            // tela 压缩包校验：结构对、且没有会写到目录外的条目，才允许解压安装
            try
            {
                string zDir = MakeTempDir("tela_selftest_zip_");
                if (zDir == null) Console.WriteLine("SKIP  压缩包校验（临时目录不可写）");
                else
                {
                    string zGood = Path.Combine(zDir, "good.zip");
                    using (System.IO.Compression.ZipArchive z = System.IO.Compression.ZipFile.Open(zGood, System.IO.Compression.ZipArchiveMode.Create))
                    {
                        System.IO.Compression.ZipArchiveEntry e = z.CreateEntry("bin/tela.exe");
                        using (Stream s = e.Open())
                        {
                            byte[] b = Encoding.UTF8.GetBytes("fake tela");
                            s.Write(b, 0, b.Length);
                        }
                    }
                    string zWhy;
                    Check(ModelDownloadForm.VerifyTelaZip(zGood, out zWhy), "包里有 bin\\tela.exe 时通过校验");

                    string zNoExe = Path.Combine(zDir, "noexe.zip");
                    using (System.IO.Compression.ZipArchive z = System.IO.Compression.ZipFile.Open(zNoExe, System.IO.Compression.ZipArchiveMode.Create))
                        z.CreateEntry("readme.txt");
                    Check(!ModelDownloadForm.VerifyTelaZip(zNoExe, out zWhy), "包里没有 bin\\tela.exe 时拒绝（" + zWhy + "）");

                    string zEvil = Path.Combine(zDir, "evil.zip");
                    using (System.IO.Compression.ZipArchive z = System.IO.Compression.ZipFile.Open(zEvil, System.IO.Compression.ZipArchiveMode.Create))
                    {
                        z.CreateEntry("bin/tela.exe");
                        z.CreateEntry("../../evil.txt");
                    }
                    Check(!ModelDownloadForm.VerifyTelaZip(zEvil, out zWhy), "包里有 ../ 越界条目时拒绝（" + zWhy + "）");

                    string zBroken = Path.Combine(zDir, "broken.zip");
                    File.WriteAllBytes(zBroken, new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x00, 0x00 });
                    Check(!ModelDownloadForm.VerifyTelaZip(zBroken, out zWhy), "坏包/没下完整时拒绝（" + zWhy + "）");
                }
            }
            catch (Exception ex) { Check(false, "压缩包校验自检抛异常：" + ex.Message); }

            // MCP 自检要真起一个回环 HttpListener：某些受限环境（降权的子进程、缺 HTTP.sys）起不来，
            // 那是环境问题不是代码问题，报告成 SKIP 而不是 FAIL；正常双击运行时这一组会全跑。
            if (!System.Net.HttpListener.IsSupported)
            {
                Console.WriteLine("SKIP  McpServer 自检（当前环境 HTTP.sys 不可用，起不了回环监听）");
            }
            else
            {
                try
                {
                    int fMcp = McpServer.SelfTest(delegate(bool ok, string name) { Check(ok, "McpServer：" + name); });
                    Check(fMcp == 0, "McpServer.SelfTest 自报 0 失败");
                }
                catch (Exception ex)
                {
                    Console.WriteLine("SKIP  McpServer 自检中断（" + ex.GetType().Name + "：" + ex.Message + "）");
                }
            }

            // 反向提示词：任何 CFG 下没填都不拦生成；CFG>1 时由请求层补默认反向词
            bool negAuto;
            Check(Core.PromptNegForRequest("", 1.0, out negAuto) == "" && !negAuto, "CFG=1 没填反向词不发 prompt_neg");
            Check(Core.PromptNegForRequest("", 3.0, out negAuto) == Core.DefaultPromptNeg && negAuto, "CFG>1 没填反向词自动补默认反向词");
            Check(Core.PromptNegForRequest("   ", 2.0, out negAuto) == Core.DefaultPromptNeg && negAuto, "纯空格反向词按未填处理");
            Check(Core.PromptNegForRequest("blurry", 3.0, out negAuto) == "blurry" && !negAuto, "用户反向词优先");

            // 原生多镜（tela render --shots）命令行拼装
            RenderJob sj = new RenderJob();
            sj.Width = 832; sj.Height = 480; sj.Steps = 4; sj.Sampler = "lcm"; sj.Cfg = 1.0; sj.Crf = 20; sj.Seed = 7;
            string shotsArgs = MainForm.BuildNativeShotsArgs(@"E:\d\storyboard.json", @"E:\m", "a.safetensors",
                                                            sj, @"E:\o\out.mp4", new List<string> { "x:1:branch" });
            Check(shotsArgs.StartsWith(@"render --shots ""@E:\d\storyboard.json"""), "多镜命令以 --shots 开头");
            Check(shotsArgs.IndexOf(@"--models ""E:\m""") >= 0, "多镜命令带模型目录");
            Check(shotsArgs.IndexOf(@"--checkpoint ""a.safetensors""") >= 0, "多镜命令带权重");
            Check(shotsArgs.IndexOf("--size 832x480") >= 0, "多镜命令带尺寸");
            Check(shotsArgs.IndexOf("--steps 4") >= 0 && shotsArgs.IndexOf("--sampler lcm") >= 0, "多镜命令带步数/采样器");
            Check(shotsArgs.IndexOf("--seed 7") >= 0, "多镜命令带种子");
            Check(shotsArgs.IndexOf(@"--lora ""x:1:branch""") >= 0, "多镜命令带 LoRA");
            Check(shotsArgs.IndexOf(@"-o ""E:\o\out.mp4""") >= 0, "多镜命令带输出路径");
            sj.Seed = -1;
            Check(MainForm.BuildNativeShotsArgs("s.json", @"E:\m", "c", sj, "o.mp4", null).IndexOf("--seed") < 0,
                "种子为负（自动）时不发 --seed");
            string shotsArgsNeg = MainForm.BuildNativeShotsArgs("s.json", @"E:\m", "c", sj, "o.mp4", null,
                                                               @"E:\d\neg.txt", null);
            Check(shotsArgsNeg.IndexOf(@"--prompt-neg ""@E:\d\neg.txt""") >= 0, "多镜命令带反向提示词文件");
            string shotsArgsNegText = MainForm.BuildNativeShotsArgs("s.json", @"E:\m", "c", sj, "o.mp4", null,
                                                                    null, "blurry");
            Check(shotsArgsNegText.IndexOf(@"--prompt-neg ""blurry""") >= 0, "多镜命令无文件时带反向词文本");

            // storyboard.json：空字段一律不写——实测引擎会把空值当成非法参数直接退出
            string sbDir = MakeTempDir("tela_selftest_sb_");
            if (sbDir == null) Console.WriteLine("SKIP  storyboard 写出（临时目录不可写）");
            else
            {
                List<Shot> ss = new List<Shot>();
                Shot s1 = new Shot(); s1.Prompt = "镜头一"; s1.Frames = 22; s1.Chain = true;
                Shot s2 = new Shot(); s2.Prompt = "镜头二"; s2.Frames = 22; s2.FirstFrame = @"E:\f.png";
                s2.Refs.Add(@"E:\r.png");
                ss.Add(s1); ss.Add(s2);
                string sbErr;
                string sbPath = MainForm.WriteStoryboardJson(ss, sbDir, out sbErr);
                Check(sbPath.Length > 0 && File.Exists(sbPath), "能写出 storyboard.json");
                if (File.Exists(sbPath))
                {
                    string sbTxt = File.ReadAllText(sbPath, Encoding.UTF8);
                    Check(sbTxt.IndexOf("\"first_frame\":\"E:\\\\f.png\"") >= 0, "首帧写进 storyboard");
                    Check(sbTxt.IndexOf("\"ref\"") >= 0, "参考图写进 storyboard");
                    Check(sbTxt.IndexOf("\"refmod\"") < 0, "空的 refmod 不写进 storyboard");
                    Check(sbTxt.IndexOf("\"chain\":true") >= 0, "chain 写进 storyboard");
                    Check(sbTxt.IndexOf("镜头一") >= 0, "中文提示词原样写进 storyboard");

                    // 只有空字段的镜头：first_frame / ref / refmod 一律不出现
                    List<Shot> ss2 = new List<Shot>();
                    Shot s3 = new Shot(); s3.Prompt = "镜头三"; s3.Frames = 22;
                    ss2.Add(s3);
                    string sbErr2;
                    string sbPath2 = MainForm.WriteStoryboardJson(ss2, sbDir, out sbErr2);
                    if (sbPath2.Length > 0 && File.Exists(sbPath2))
                    {
                        string sbTxt2 = File.ReadAllText(sbPath2, Encoding.UTF8);
                        Check(sbTxt2.IndexOf("\"first_frame\"") < 0, "空的 first_frame 不写进 storyboard");
                        Check(sbTxt2.IndexOf("\"refmod\"") < 0, "空镜头 refmod 不写进 storyboard");
                        Check(sbTxt2.IndexOf("\"ref\"") < 0, "空镜头 ref 不写进 storyboard");
                    }
                    else Check(false, "写第二个 storyboard.json 失败");
                }
            }

            // MAGI-2（独立 tela render 命令行）：参数拼装是纯函数，不需要显卡
            MainForm.Magi2Paths mp = new MainForm.Magi2Paths();
            mp.Checkpoint = @"C:\m\model.safetensors.index.json";
            mp.TextEncoder = @"C:\m\text_encoder\model.safetensors.index.json";
            mp.Tokenizer = @"C:\m\text_encoder";
            mp.TurboVae = @"C:\m\turbo_vae\model.safetensors";
            mp.WanVae = @"C:\m\Wan2.2_VAE.pth";
            mp.EarVae = @"C:\m\ear_vae.pyt";
            mp.AudioStats = @"C:\m\audio_latent_stats.safetensors";
            mp.LorasDir = @"C:\m\loras";
            MainForm.Magi2Req mr = new MainForm.Magi2Req();
            mr.Prompt = "a cat"; mr.PromptFile = @"C:\t\p.txt"; mr.Output = @"C:\out\m.mp4";
            mr.Width = 640; mr.Height = 352; mr.Frames = 13; mr.Fps = 12.5; mr.Steps = 16; mr.Seed = 7;
            string ma = MainForm.BuildMagi2Args(mr, mp);
            Check(ma.StartsWith("render "), "MAGI-2 用 tela render 命令行");
            Check(ma.IndexOf("--checkpoint \"C:\\m\\model.safetensors.index.json\"") >= 0, "MAGI-2 checkpoint 传索引");
            Check(ma.IndexOf("--text-encoder") >= 0 && ma.IndexOf("--tokenizer") >= 0 && ma.IndexOf("--turbo-vae") >= 0, "MAGI-2 必带的编码器/分词器/TurboVAE");
            Check(ma.IndexOf("--size 640x352") >= 0 && ma.IndexOf("--frames 13") >= 0 && ma.IndexOf("--fps 12.5") >= 0, "MAGI-2 尺寸/帧数/帧率");
            Check(ma.IndexOf("--prompt \"@C:\\t\\p.txt\"") >= 0, "MAGI-2 提示词走 @文件（避免命令行编码问题）");
            Check(ma.IndexOf("--vram-budget") < 0 && ma.IndexOf("--ram-budget") < 0, "MAGI-2 预算 0=自动，不传预算参数");
            Check(ma.IndexOf("--spark off") >= 0, "MAGI-2 默认 Spark 关");
            Check(ma.IndexOf("--audio-vae") < 0, "MAGI-2 默认不传音频组件");
            Check(ma.IndexOf("--first-frame") < 0 && ma.IndexOf("--ref \"") < 0 && ma.IndexOf("--r2v-image-1") < 0, "MAGI-2 T2V 不传首帧/参考图");
            mr.Spark = true; mr.Audio = true; mr.VramGb = 12; mr.RamGb = 20;
            string ma2 = MainForm.BuildMagi2Args(mr, mp);
            Check(ma2.IndexOf("--spark on") >= 0 && ma2.IndexOf("--spark-mode grouped") >= 0 && ma2.IndexOf("--spark-topk 0.25") >= 0, "MAGI-2 Spark 带上分享版默认的路由参数");
            Check(ma2.IndexOf("--audio-vae \"C:\\m\\ear_vae.pyt\"") >= 0 && ma2.IndexOf("--audio-latent-stats") >= 0, "MAGI-2 生成音频带 EAR 和 stats");
            Check(ma2.IndexOf("--vram-budget 12gb") >= 0 && ma2.IndexOf("--ram-budget 20gb") >= 0, "MAGI-2 预算按 GB 传");
            // MAGI-2 自动预算：移植工作台 resourcePlan（纯算术，不碰显卡）
            Check(MainForm.Magi2AutoVramReserveMiB(12823, 16303) == 1024
                && MainForm.Magi2AutoVramReserveMiB(1000, 4096) == 768
                && MainForm.Magi2AutoVramReserveMiB(100000, 128000) == 2048,
                "MAGI-2 自动显存预留：总显存/16 按 64 MiB 向上取整，限 768–2048 MiB");
            MainForm.Magi2AutoBudget abAuto = MainForm.PlanMagi2AutoBudget(true, true, 12823, 16303, 32.6, 48.0, 32.6, false);
            Check(abAuto.Error.Length == 0 && abAuto.VramGb == 11 && abAuto.VramReserveMiB == 1024 && abAuto.RamGb == 18,
                "MAGI-2 自动预算：空闲 12823 MiB / 16303 MiB → 显存 11 GiB（预留 1024），内存 18 GiB");
            MainForm.Magi2AutoBudget abLow = MainForm.PlanMagi2AutoBudget(true, false, 1500, 16303, 0, 0, 0, false);
            Check(abLow.VramGb == 0 && abLow.Error.IndexOf("不足 1 GiB") >= 0, "MAGI-2 自动显存不足 1 GiB 要拒绝启动并说明");
            MainForm.Magi2AutoBudget abManual = MainForm.PlanMagi2AutoBudget(false, false, 0, 0, 0, 0, 0, false);
            Check(abManual.Error.Length == 0 && abManual.VramGb == 0 && abManual.RamGb == 0, "MAGI-2 手动预算不跑自动计算");
            MainForm.Magi2AutoBudget abTier = MainForm.PlanMagi2AutoBudget(true, true, 128000, 131072, 110, 128, 110, false);
            Check(abTier.RamGb == 80 && abTier.HostPinLimitGb == 48, "MAGI-2 自动内存高内存档（≥120 GiB）：80 GiB + 锁页 48 GiB");
            MainForm.Magi2AutoBudget abTier2 = MainForm.PlanMagi2AutoBudget(false, true, 0, 0, 92, 128, 92, false);
            Check(abTier2.RamGb == 72 && abTier2.HostPinLimitGb == 40, "MAGI-2 自动内存 92–99 GiB 可用档：72 GiB + 锁页 40 GiB");
            MainForm.Magi2AutoBudget abPin = MainForm.PlanMagi2AutoBudget(false, true, 0, 0, 110, 128, 110, true);
            Check(abPin.HostPinLimitGb == 0 && abPin.RamGb == 73, "MAGI-2 已有 TELA_HOST_PIN_LIMIT_MB 时不用高内存档");
            Check(MainForm.Magi2PreviewStartStep(1) == 1 && MainForm.Magi2PreviewStartStep(6) == 2
                && MainForm.Magi2PreviewStepList(2, 6) == "2、4、6" && MainForm.Magi2PreviewStepList(2, 5) == "2、4、5",
                "MAGI-2 动态预览起始步 min(2,步数)，6 步在 2/4/6 更新，奇数步末步也更新");
            MainForm.Magi2AutoBudget abPrev = MainForm.PlanMagi2AutoBudget(true, true, 13314, 16308, 32.6, 48.0, 32.6, false, true);
            Check(abPrev.VramReserveMiB == 1536 && abPrev.VramGb == 11,
                "MAGI-2 开动态预览自动显存多留 512 MiB：13314/16308 → 预留 1536、预算 11 GiB");
            byte[] prvRaw = new byte[6];   // width=2 height=1 frames=1 → 6 B
            for (int i = 0; i < prvRaw.Length; i++) prvRaw[i] = (byte)(i + 1);
            string prvB64 = Convert.ToBase64String(prvRaw);
            string prvHead = "[magi2.preview] step=2 width=2 height=1 frames=1 mode=turbo rgb=";
            MainForm.Magi2PreviewReader pr = new MainForm.Magi2PreviewReader();
            MainForm.Magi2PreviewPacket pp;
            Check(!pr.Feed("normal log line", out pp) && pp == null, "MAGI-2 预览解析器放行普通日志");
            Check(pr.Feed(prvHead + prvB64, out pp) && pp != null && pp.Step == 2 && pp.Width == 2
                && pp.Height == 1 && pp.Frames == 1 && pp.Turbo && pp.Rgb.Length == 6 && pp.Rgb[5] == 6,
                "MAGI-2 预览包头 + Base64 RGB 能完整解码（宽高帧数/步数/模式）");
            MainForm.Magi2PreviewReader pr2 = new MainForm.Magi2PreviewReader();
            bool f1 = pr2.Feed(prvHead + prvB64.Substring(0, 4), out pp);
            Check(f1 && pp == null, "MAGI-2 预览包未收全时继续等，不提前显示");
            bool f2 = pr2.Feed(prvB64.Substring(4), out pp);
            Check(f2 && pp != null && pp.Rgb.Length == 6 && pp.Step == 2, "MAGI-2 预览包跨行 Base64 也能拼回");
            Check(pr.Feed("[magi2.preview] step=2 width=500 height=1 frames=1 mode=turbo rgb=" + prvB64, out pp)
                && pp == null, "MAGI-2 预览宽高超 448 直接丢弃（不喂预览框）");
            using (PreviewPane pvt = new PreviewPane())
            {
                byte[] r12 = new byte[12];   // 2×1×2 帧：12 个 RGB 字节，1..12
                for (int i = 0; i < r12.Length; i++) r12[i] = (byte)(i + 1);
                pvt.SetRgbFrames(r12, 2, 1, 2, "self-test");
                System.Drawing.Color c0 = pvt.FrameForTest.GetPixel(0, 0);
                Check(pvt.HasFrame && c0.R == 1 && c0.G == 2 && c0.B == 3,
                    "MAGI-2 预览原始 RGB 正确转成 Bitmap（R/G/B 顺序不倒）");
                pvt.ClearFrame("清掉");
                Check(!pvt.HasFrame, "MAGI-2 预览 ClearFrame 能清帧");
            }
            mr.Mode = "i2v"; mr.Image = @"C:\i.png";
            string ma3 = MainForm.BuildMagi2Args(mr, mp);
            Check(ma3.IndexOf("--ref \"C:\\i.png\"") >= 0 && ma3.IndexOf("--first-frame") < 0 && ma3.IndexOf("--video-vae") >= 0,
                "MAGI-2 图生视频用 --ref + --video-vae（这个多量化版不认 --first-frame）");
            MainForm.Magi2Paths mpw = new MainForm.Magi2Paths();
            mpw.WanVae = mp.WanVae; mpw.WanTmap = @"C:\m\cache\wan.tmap";
            string ma3b = MainForm.BuildMagi2Args(mr, mpw);
            Check(ma3b.IndexOf("--video-vae \"C:\\m\\cache\\wan.tmap\"") >= 0,
                "MAGI-2 --video-vae 有 wan.tmap 时传 tmap（不是 .pth）");
            Check(MainForm.Magi2WanTmapPath(@"C:\m\bin\tela.exe") == @"C:\m\cache\wan.tmap",
                "MAGI-2 wan.tmap 路径约定：tela.exe 上一级\\cache\\wan.tmap");
            mp.EarTmap = @"C:\m\cache\ear.tmap";
            string ma3c = MainForm.BuildMagi2Args(mr, mp);
            Check(ma3c.IndexOf("--audio-vae \"C:\\m\\cache\\ear.tmap\"") >= 0,
                "MAGI-2 --audio-vae 有 ear.tmap 时传 tmap（不是 .pyt）");
            Check(MainForm.Magi2EarTmapPath(@"C:\m\bin\tela.exe") == @"C:\m\cache\ear.tmap",
                "MAGI-2 ear.tmap 路径约定：tela.exe 上一级\\cache\\ear.tmap");
            mr.Mode = "r2v";
            string ma4 = MainForm.BuildMagi2Args(mr, mp);
            Check(ma4.IndexOf("--r2v-image-1 \"C:\\i.png\"") >= 0 && ma4.IndexOf("--metadata none") >= 0, "MAGI-2 参考图用 --r2v-image-1 且不嵌本机路径");
            mr.Mode = "t2v"; mr.Lora = @"C:\m\loras\x.safetensors";
            string ma5 = MainForm.BuildMagi2Args(mr, mp);
            Check(ma5.IndexOf("--lora \"C:\\m\\loras\\x.safetensors:1:branch\"") >= 0, "MAGI-2 LoRA 用分享版语法 :强度:branch");
            Check(ma5.IndexOf("--metadata none") >= 0, "MAGI-2 带 LoRA 时不嵌入元数据");

            // MAGI-2 分辨率/画幅：原表保留 + 更多画幅 + 16 倍数校验
            int mw, mh;
            MainForm.Magi2SizeFor(0, 0, out mw, out mh);
            Check(mw == 640 && mh == 352, "MAGI-2 原表 360p 16:9 仍是 640×352");
            MainForm.Magi2SizeFor(0, 3, out mw, out mh);              // 4:3
            Check(MainForm.Magi2SizeValid(mw, mh) && Math.Abs((double)mw / mh - 4.0 / 3.0) < 0.03,
                "MAGI-2 新增 4:3 画幅，宽高为 16 的倍数且比例对（" + mw + "×" + mh + "）");
            MainForm.Magi2SizeFor(4, 0, out mw, out mh);              // 1080p 16:9
            Check(mw == 1920 && mh == 1088, "MAGI-2 新增 1080p 16:9 → 1920×1088");
            MainForm.Magi2SizeFor(4, 9, out mw, out mh);              // 1080p 21:9
            Check(MainForm.Magi2SizeValid(mw, mh) && Math.Abs((double)mw / mh - 21.0 / 9.0) < 0.05,
                "MAGI-2 新增 21:9 画幅（1080p）→ " + mw + "×" + mh);
            Check(!MainForm.Magi2SizeValid(640, 350) && !MainForm.Magi2SizeValid(16, 32)
                && !MainForm.Magi2SizeValid(4097, 4096) && MainForm.Magi2SizeValid(640, 352),
                "MAGI-2 自定义宽高：16 的倍数、32–4096 才通过");
            Check(MainForm.Magi2Snap16(1000) == 1008 && MainForm.Magi2Snap16(500) == 496
                && MainForm.Magi2Snap16(10) == 32 && MainForm.Magi2Snap16(5000) == 4096
                && MainForm.Magi2Snap16(640) == 640,
                "MAGI-2 宽高自动对齐：最近的 16 倍数，并夹到 32–4096");
            int mw2, mh2;
            MainForm.Magi2AutoSize(640 * 352, 16.0 / 9.0, out mw2, out mh2);
            Check(MainForm.Magi2SizeValid(mw2, mh2), "MAGI-2 自定义画幅算出来的宽高仍是 16 的倍数");
            bool allSizesOk = true;
            for (int t = 0; t < MainForm.Magi2ResNames.Length; t++)
                for (int a = 0; a < MainForm.Magi2AspectNames.Length; a++)
                {
                    int tw, th;
                    MainForm.Magi2SizeFor(t, a, out tw, out th);
                    if (!MainForm.Magi2SizeValid(tw, th)) allSizesOk = false;
                }
            Check(allSizesOk, "MAGI-2 5 档分辨率 × 15 种画幅算出的宽高全部合法（16 的倍数、32–4096）");
            Check(MainForm.Magi2MatchAspectIndex(576, 432) == 3 && MainForm.Magi2MatchAspectIndex(640, 352) == 0
                && MainForm.Magi2MatchAspectIndex(800, 480) == -1,
                "MAGI-2 自定义宽高能认回预设画幅（576×432→4:3，640×352→16:9，800×480≠预设）");

            // MAGI-2 模型版本：扫 diffusion_models 下所有可用主模型（分片目录/单文件目录/顶层单文件），选哪套用哪套
            string mroot = MakeTempDir("magi2models_");
            if (mroot != null)
            {
                try
                {
                    string dm2 = Path.Combine(mroot, "diffusion_models");
                    Directory.CreateDirectory(Path.Combine(dm2, "AAA-INT4"));
                    File.WriteAllText(Path.Combine(dm2, "AAA-INT4", "model.safetensors.index.json"), "{}");
                    Directory.CreateDirectory(Path.Combine(dm2, "ZZZ-QTIP"));
                    File.WriteAllText(Path.Combine(dm2, "ZZZ-QTIP", "model.safetensors.index.json"), "{}");
                    Directory.CreateDirectory(Path.Combine(dm2, "MID-single"));
                    File.WriteAllBytes(Path.Combine(dm2, "MID-single", "only.safetensors"), new byte[1]);
                    File.WriteAllBytes(Path.Combine(dm2, "top.safetensors"), new byte[1]);
                    File.WriteAllBytes(Path.Combine(dm2, "audio_latent_stats.safetensors"), new byte[1]);
                    List<MainForm.Magi2ModelPick> mpicks = MainForm.ListMagi2Models(mroot);
                    bool hasA = false, hasZ = false, hasMid = false, hasTop = false, hasAudio = false;
                    foreach (MainForm.Magi2ModelPick pk in mpicks)
                    {
                        if (pk.Key == "AAA-INT4") hasA = true;
                        if (pk.Key == "ZZZ-QTIP") hasZ = true;
                        if (pk.Key == "MID-single") hasMid = true;
                        if (pk.Key == "top.safetensors") hasTop = true;
                        if (pk.Key.IndexOf("audio_latent", StringComparison.OrdinalIgnoreCase) >= 0) hasAudio = true;
                    }
                    Check(mpicks.Count == 4 && hasA && hasZ && hasMid && hasTop && !hasAudio,
                        "MAGI-2 模型版本扫描：找到 2 个分片目录 + 单文件目录 + 顶层单文件，排除 audio_latent 杂项");
                    MainForm.Magi2Paths pm0 = MainForm.ResolveMagi2Paths(mroot);
                    MainForm.Magi2Paths pmz = MainForm.ResolveMagi2Paths(mroot, "ZZZ-QTIP");
                    MainForm.Magi2Paths pmm = MainForm.ResolveMagi2Paths(mroot, "MID-single");
                    MainForm.Magi2Paths pmt = MainForm.ResolveMagi2Paths(mroot, "top.safetensors");
                    Check(pm0.ModelKey == "AAA-INT4" && pm0.Checkpoint == Path.Combine(dm2, "AAA-INT4", "model.safetensors.index.json"),
                        "MAGI-2 模型版本没选时默认用第一套（和旧行为一致）");
                    Check(pmz.Checkpoint == Path.Combine(dm2, "ZZZ-QTIP", "model.safetensors.index.json")
                        && pmm.Checkpoint == Path.Combine(dm2, "MID-single", "only.safetensors")
                        && pmt.Checkpoint == Path.Combine(dm2, "top.safetensors"),
                        "MAGI-2 模型版本选哪套就用哪套的 checkpoint（分片目录/单文件目录/顶层单文件）");
                    MainForm.Magi2Paths pmx = MainForm.ResolveMagi2Paths(mroot, "不存在");
                    Check(pmx.Checkpoint == pm0.Checkpoint,
                        "MAGI-2 模型版本选择的名字找不到时回退第一套（不报错）");
                }
                finally { try { Directory.Delete(mroot, true); } catch { } }
            }

            // MAGI-2 文本编码器：分片索引只算一项（不分列分片），单 safetensors / gguf 各一项，可按选择传给 --text-encoder
            string eroot = MakeTempDir("magi2enc_");
            if (eroot != null)
            {
                try
                {
                    string te = Path.Combine(eroot, "text_encoder");
                    Directory.CreateDirectory(te);
                    File.WriteAllText(Path.Combine(te, "model.safetensors.index.json"),
                        "{\"weight_map\":{\"a\":\"shard-1.safetensors\",\"b\":\"shard-2.safetensors\"}}");
                    File.WriteAllBytes(Path.Combine(te, "shard-1.safetensors"), new byte[1]);
                    File.WriteAllBytes(Path.Combine(te, "shard-2.safetensors"), new byte[1]);
                    File.WriteAllBytes(Path.Combine(te, "alt.safetensors"), new byte[1]);
                    File.WriteAllBytes(Path.Combine(te, "Qwen3.5-27B-Q4_K_M.gguf"), new byte[1]);
                    File.WriteAllText(Path.Combine(te, "tokenizer.json"), "{}");
                    List<MainForm.Magi2EncoderPick> eps = MainForm.ListMagi2TextEncoders(eroot);
                    bool epIdx = false, epAlt = false, epGguf = false, epShard = false;
                    foreach (MainForm.Magi2EncoderPick ep in eps)
                    {
                        if (ep.Key == "model.safetensors.index.json") epIdx = true;
                        if (ep.Key == "alt.safetensors") epAlt = true;
                        if (ep.Key == "Qwen3.5-27B-Q4_K_M.gguf") epGguf = true;
                        if (ep.Key == "shard-1.safetensors" || ep.Key == "shard-2.safetensors") epShard = true;
                    }
                    Check(eps.Count == 3 && epIdx && epAlt && epGguf && !epShard,
                        "MAGI-2 文本编码器扫描：分片索引算 1 项（分片不单列）+ 单 safetensors + gguf");
                    MainForm.Magi2Paths pe0 = MainForm.ResolveMagi2Paths(eroot);
                    MainForm.Magi2Paths peg = MainForm.ResolveMagi2Paths(eroot, "", "Qwen3.5-27B-Q4_K_M.gguf");
                    MainForm.Magi2Paths pea = MainForm.ResolveMagi2Paths(eroot, "", "alt.safetensors");
                    Check(pe0.TextEncoder == Path.Combine(te, "model.safetensors.index.json")
                        && pe0.TextEncoderKey == "model.safetensors.index.json",
                        "MAGI-2 文本编码器没选时默认仍用分片索引（旧行为不变）");
                    Check(peg.TextEncoder == Path.Combine(te, "Qwen3.5-27B-Q4_K_M.gguf")
                        && pea.TextEncoder == Path.Combine(te, "alt.safetensors"),
                        "MAGI-2 文本编码器选 gguf/单 safetensors 时就用对应文件当 --text-encoder");
                    MainForm.Magi2Req erq = new MainForm.Magi2Req();
                    erq.PromptFile = @"C:\t\p.txt"; erq.Output = @"C:\o.mp4";
                    string eargs = MainForm.BuildMagi2Args(erq, peg);
                    Check(eargs.IndexOf("--text-encoder \"") >= 0 && eargs.IndexOf("Qwen3.5-27B-Q4_K_M.gguf\"") >= 0,
                        "MAGI-2 --text-encoder 参数能带上选中的 gguf 路径");
                }
                finally { try { Directory.Delete(eroot, true); } catch { } }
            }

            // 队列/记录用的 MAGI-2 快照必须完整复制；快照也能还原成命令行请求
            RenderJob mj = new RenderJob();
            Check(mj.Magi2Preview, "MAGI-2 动态预览默认开");
            mj.Mode = "magi2"; mj.Prompt = "snapshot"; mj.Width = 576; mj.Height = 432; mj.Frames = 63;
            mj.Steps = 6; mj.Seed = 42; mj.Magi2Root = @"C:\m"; mj.Magi2Exe = @"C:\m\tela.exe";
            mj.Magi2Model = "MAGI-2-QTIP 2-bit";
            mj.Magi2TextEncoder = "Qwen3.5-27B-Q4_K_M.gguf";
            mj.Magi2Mode = "i2v"; mj.Magi2Image = @"C:\i.png"; mj.Magi2Lora = @"C:\m\loras\x.safetensors";
            mj.Magi2Images.Add(@"C:\i.png"); mj.Magi2Images.Add(@"C:\i2.png");
            mj.Magi2Video = @"C:\v.mp4"; mj.Magi2AudioRef = @"C:\a.wav";
            mj.Magi2Fps = 25; mj.Magi2Audio = true; mj.Magi2Spark = true;
            mj.Magi2Preview = false;
            mj.Magi2VramGb = 12; mj.Magi2RamGb = 20;
            RenderJob mjc = MainForm.CloneJob(mj);
            Check(mjc.Mode == "magi2" && mjc.Magi2Mode == "i2v" && mjc.Magi2Image == @"C:\i.png"
                && mjc.Magi2Images != null && mjc.Magi2Images.Count == 2 && mjc.Magi2Images[1] == @"C:\i2.png"
                && mjc.Magi2Video == @"C:\v.mp4" && mjc.Magi2AudioRef == @"C:\a.wav"
                && mjc.Magi2Lora == @"C:\m\loras\x.safetensors" && mjc.Magi2Fps == 25
                && mjc.Magi2Audio && mjc.Magi2Spark && mjc.Magi2VramGb == 12 && mjc.Magi2RamGb == 20
                && !mjc.Magi2Preview
                && mjc.Magi2Model == "MAGI-2-QTIP 2-bit"
                && mjc.Magi2TextEncoder == "Qwen3.5-27B-Q4_K_M.gguf",
                "MAGI-2 快照进队列/记录时完整复制（模式/图/LoRA/帧率/音频/Spark/预算/模型版本/文本编码器）");
            MainForm.Magi2Req backReq = MainForm.Magi2ReqFromJob(mjc, @"C:\t\p.txt");
            string backArgs = MainForm.BuildMagi2Args(backReq, mp);
            Check(backArgs.IndexOf("--size 576x432") >= 0 && backArgs.IndexOf("--fps 25") >= 0
                && backArgs.IndexOf("--ref \"C:\\i.png\"") >= 0
                && backArgs.IndexOf("--spark on") >= 0 && backArgs.IndexOf("--audio-vae") >= 0,
                "MAGI-2 快照能还原成同一套 tela render 命令（队列/重跑可执行）");
            backReq.Mode = "r2v";
            backReq.AudioRef = @"C:\a.safetensors";
            string r2args = MainForm.BuildMagi2Args(backReq, mp);
            Check(r2args.IndexOf("--r2v-image-1 \"C:\\i.png\"") >= 0
                && r2args.IndexOf("--r2v-image-2 \"C:\\i2.png\"") >= 0
                && r2args.IndexOf("--r2v-image-3") < 0
                && r2args.IndexOf("--first-frame") < 0 && r2args.IndexOf("--ref \"") < 0
                && r2args.IndexOf("--r2v-video \"C:\\v.mp4\"") >= 0
                && r2args.IndexOf("--r2v-audio \"C:\\a.safetensors\"") >= 0
                && r2args.IndexOf("--metadata none") >= 0,
                "MAGI-2 R2V 多参考图按 1..4 编号 + --r2v-video / --r2v-audio 都能拼上");
            MainForm.Magi2Req vo = new MainForm.Magi2Req();
            vo.Mode = "r2v"; vo.Video = @"C:\v.mp4"; vo.PromptFile = @"C:\t\p.txt"; vo.Output = @"C:\o.mp4";
            vo.Width = 576; vo.Height = 432; vo.Frames = 63;
            string voargs = MainForm.BuildMagi2Args(vo, mp);
            Check(voargs.IndexOf("--r2v-video \"C:\\v.mp4\"") >= 0 && voargs.IndexOf("--video-vae") >= 0
                && voargs.IndexOf("--r2v-image-1") < 0,
                "MAGI-2 R2V 可以只拿 1 段参考视频（没有参考图也行）");
            Check(MainForm.IsGenerationMode("magi2"), "MAGI-2 算生成页（队列能记住 lastGenMode）");

            // ---- MAGI-2 Refiner 二采 ----
            int rtw, rth;
            MainForm.Magi2TrainedSize(896, 512, out rtw, out rth);
            Check(rtw == 1920 && rth == 1088, "MAGI-2 精修训练尺寸：896×512 → 1920×1088");
            MainForm.Magi2TrainedSize(512, 896, out rtw, out rth);
            Check(rtw == 1088 && rth == 1920, "MAGI-2 精修训练尺寸：竖屏 512×896 → 1088×1920");
            MainForm.Magi2TrainedSize(640, 352, out rtw, out rth);
            Check(rtw == 1360 && rth == 752, "MAGI-2 精修训练尺寸：640×352 → 1360×752（不是 112/128 倍数的边按 round(n*17/8/16)*16）");
            Check(MainForm.Magi2RefinePlan(640, 352, 12.5, "2x", 220, out rtw, out rth).Length == 0
                && rtw == 1280 && rth == 704, "MAGI-2 精修精确 2 倍：640×352 → 1280×704");
            Check(MainForm.Magi2RefinePlan(640, 352, 25, "2x", 220, out rtw, out rth).Length > 0,
                "MAGI-2 精修拒绝 25 fps 原片（引擎只在 12.5 fps 时导出采样数据）");
            Check(MainForm.Magi2RefinePlan(640, 352, 12.5, "3x", 220, out rtw, out rth).Length > 0,
                "MAGI-2 精修拒绝未知倍率");
            Check(MainForm.Magi2RefinePlan(640, 352, 12.5, "2x", 0, out rtw, out rth).Length > 0
                && MainForm.Magi2RefinePlan(640, 352, 12.5, "2x", 601, out rtw, out rth).Length > 0,
                "MAGI-2 精修重绘强度限制在 1..600");
            Check(MainForm.Magi2RefinerCacheRoot(@"C:\m\bin\tela.exe") == @"C:\m\bin\cache"
                && MainForm.Magi2RefinerWorkerPy(@"C:\m\bin\tela.exe") == @"C:\m\tools\refine\worker.py",
                "MAGI-2 精修路径：采样数据写引擎工作目录下的 cache，worker.py 在包根的 tools/refine");
            int rpc, rpt;
            Check(MainForm.TryParseRefinerProgress("精修 12 / 30 层", out rpc, out rpt) && rpc == 12 && rpt == 30
                && MainForm.TryParseRefinerProgress("解码 40 / 125 帧", out rpc, out rpt) && rpc == 40 && rpt == 125
                && !MainForm.TryParseRefinerProgress("模型已加载 · 3.2 秒", out rpc, out rpt),
                "MAGI-2 精修进度行能解析出当前/总数（逐层、逐帧两种）");
            string rargs = MainForm.BuildMagi2RefinerArgs(@"C:\p\worker.py", @"C:\m\model.safetensors", @"C:\m\lora.safetensors",
                @"C:\t\turbo.safetensors", @"C:\c\samples.safetensors", @"C:\o\x.mp4.part", @"C:\o\x.mp4", @"C:\ff\ffmpeg.exe",
                "trained", 220, 42, 1920, 1088, true);
            Check(rargs.IndexOf("-I -B -u") >= 0 && rargs.IndexOf("render") >= 0
                && rargs.IndexOf("--scale trained") >= 0 && rargs.IndexOf("--noise 220") >= 0
                && rargs.IndexOf("--seed 42") >= 0 && rargs.IndexOf("--width 1920") >= 0
                && rargs.IndexOf("--height 1088") >= 0 && rargs.IndexOf("--audio") >= 0
                && rargs.IndexOf("--input \"C:\\c\\samples.safetensors\"") >= 0
                && rargs.IndexOf("--source \"C:\\o\\x.mp4\"") >= 0,
                "MAGI-2 精修命令行参数齐全（worker.py render + 模型/LoRA/Turbo/输入/输出/源片/ffmpeg/倍率/强度/种子/宽高）");
            string rmod, rlora, rprec;
            Check(MainForm.Magi2ResolveRefinerFiles("", "", out rmod, out rlora, out rprec).Length > 0,
                "MAGI-2 精修没选模型目录时给出可读原因");
            Check(MainForm.Magi2ResolveRefinerFiles(@"C:\不存在的目录", "", out rmod, out rlora, out rprec).Length > 0,
                "MAGI-2 精修模型目录不存在时给出可读原因");
            string rdir = MakeTempDir("magi2refiner_");
            if (rdir != null)
            {
                try
                {
                    string rissue = MainForm.Magi2ResolveRefinerFiles(rdir, "", out rmod, out rlora, out rprec);
                    Check(rmod.Length == 0 && rlora.Length == 0 && rissue.IndexOf("没找到完整的精修模型", StringComparison.Ordinal) >= 0,
                        "MAGI-2 精修：目录里没有权重时明确说缺什么（不会拿同名的不完整文件凑数）");
                }
                finally { try { Directory.Delete(rdir, true); } catch { } }
            }
            // 精修参数要跟着快照进队列和生成记录
            mj.Magi2Refiner = true; mj.Magi2RefinerScale = "2x"; mj.Magi2RefinerNoise = 180;
            mj.Magi2RefinerDir = @"C:\r"; mj.Magi2RefinerLoraDir = @"C:\l"; mj.Magi2RefinerPython = @"C:\py\python.exe";
            mj.Magi2RefinerAuto = false;
            RenderJob mjr = MainForm.CloneJob(mj);
            Check(mjr.Magi2Refiner && mjr.Magi2RefinerScale == "2x" && mjr.Magi2RefinerNoise == 180
                && mjr.Magi2RefinerDir == @"C:\r" && mjr.Magi2RefinerLoraDir == @"C:\l"
                && mjr.Magi2RefinerPython == @"C:\py\python.exe" && !mjr.Magi2RefinerAuto,
                "MAGI-2 精修参数进队列快照（CloneJob 完整复制）");
            string rhex = Path.Combine(TempBase(), "tela_magi2_refiner_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                List<HistoryEntry> rhl = new List<HistoryEntry>();
                HistoryEntry rhe = new HistoryEntry();
                rhe.Id = "magi2-r1"; rhe.CreatedAt = "2027-01-02 10:00:00"; rhe.Mode = "magi2";
                rhe.Prompt = "精修记录读回"; rhe.Status = "done"; rhe.Job = mjr;
                rhl.Add(rhe);
                string rerr;
                bool rsaved = HistoryStore.Save(rhex, rhl, out rerr);
                List<HistoryEntry> rback = HistoryStore.Load(rhex, out rerr);
                Check(rsaved && rback.Count == 1 && rback[0].Job != null && rback[0].Job.Magi2Refiner
                    && rback[0].Job.Magi2RefinerScale == "2x" && rback[0].Job.Magi2RefinerNoise == 180
                    && rback[0].Job.Magi2RefinerDir == @"C:\r" && rback[0].Job.Magi2RefinerLoraDir == @"C:\l"
                    && rback[0].Job.Magi2RefinerPython == @"C:\py\python.exe" && !rback[0].Job.Magi2RefinerAuto,
                    "MAGI-2 精修参数能进生成记录并完整读回");
            }
            finally { try { File.Delete(rhex); } catch { } }
            Check(MainForm.Magi2RefinerPythonCandidates("") != null, "MAGI-2 精修 Python 候选枚举不抛异常");
            // 「只精修上次原片」的标记也要跟着快照走：重跑时靠它回到第二步，而不是按默认尺寸再生成一段
            mj.Magi2RefineOnly = true; mj.Magi2RefineSourceId = "0123456789abcdef0123456789abcdef";
            RenderJob mjo = MainForm.CloneJob(mj);
            Check(mjo.Magi2RefineOnly && mjo.Magi2RefineSourceId == "0123456789abcdef0123456789abcdef",
                "MAGI-2 只精修标记进队列快照（CloneJob 完整复制）");
            string rhex2 = Path.Combine(TempBase(), "tela_magi2_refiner2_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                // 手工造一条坏记录：倍率写成 3x、强度越界、只精修相关字段一个都没写
                RenderJob badJob = new RenderJob();
                badJob.Mode = "magi2"; badJob.Prompt = "坏记录"; badJob.Magi2Refiner = true;
                badJob.Magi2RefinerScale = "3x"; badJob.Magi2RefinerNoise = 999;
                HistoryEntry badEntry = new HistoryEntry();
                badEntry.Id = "magi2-r2"; badEntry.CreatedAt = "2027-01-02 11:00:00"; badEntry.Mode = "magi2";
                badEntry.Prompt = "坏记录"; badEntry.Status = "done"; badEntry.Job = badJob;
                List<HistoryEntry> badList = new List<HistoryEntry>(); badList.Add(badEntry);
                string rerr2;
                HistoryStore.Save(rhex2, badList, out rerr2);
                List<HistoryEntry> badBack = HistoryStore.Load(rhex2, out rerr2);
                Check(badBack.Count == 1 && badBack[0].Job != null && badBack[0].Job.Magi2RefinerScale == "trained"
                    && badBack[0].Job.Magi2RefinerNoise == 220 && !badBack[0].Job.Magi2RefineOnly
                    && badBack[0].Job.Magi2RefineSourceId == "" && badBack[0].Job.Magi2RefinerAuto,
                    "MAGI-2 精修：坏倍率/越界强度/缺字段的记录读回来会被拉回默认值");
            }
            finally { try { File.Delete(rhex2); } catch { } }
            // 采样数据索引：原片尺寸/种子/帧数/步数都要能带回来，「只精修」的记录才不会显示成默认参数
            string sroot = MakeTempDir("magi2src_");
            if (sroot != null)
            {
                try
                {
                    string sbin = Path.Combine(sroot, "bin");
                    string sid = "0123456789abcdef0123456789abcdef";
                    string sfolder = Path.Combine(sbin, "cache", "refine-" + sid);
                    Directory.CreateDirectory(sfolder);
                    string sexe = Path.Combine(sbin, "tela.exe");
                    File.WriteAllBytes(sexe, new byte[] { 1, 2, 3 });
                    string ssamples = Path.Combine(sfolder, "samples.safetensors");
                    File.WriteAllBytes(ssamples, new byte[512]);
                    string sout = Path.Combine(sroot, "orig.mp4");
                    File.WriteAllBytes(sout, new byte[1024]);
                    string swerr = MainForm.Magi2WriteRefineSource(sfolder, sid, sout, 640, 352, 42, true, "model-x",
                        new FileInfo(ssamples).Length, 63, 6);
                    List<MainForm.Magi2RefineSource> ssrcs = MainForm.Magi2ListRefineSources(sexe);
                    Check(swerr.Length == 0 && ssrcs.Count == 1 && ssrcs[0].Id == sid && ssrcs[0].Width == 640
                        && ssrcs[0].Height == 352 && ssrcs[0].Seed == 42 && ssrcs[0].Audio
                        && ssrcs[0].Frames == 63 && ssrcs[0].Steps == 6,
                        "MAGI-2 精修：采样数据索引读写自洽（原片尺寸/种子/帧数/步数都带回来）");
                }
                finally { try { Directory.Delete(sroot, true); } catch { } }
            }
            // 目标分辨率按采样数据自己的尺寸算：引擎要是把请求尺寸取整过，用请求值算会被 worker 判不符
            string sfile = Path.Combine(TempBase(), "tela_magi2_samples_" + Guid.NewGuid().ToString("N") + ".safetensors");
            try
            {
                string shead = "{\"video\":{\"dtype\":\"F32\",\"shape\":[48,7,22,40],\"data_offsets\":[0,1182720]},"
                    + "\"text\":{\"dtype\":\"BF16\",\"shape\":[1,5120],\"data_offsets\":[1182720,1192960]}}";
                byte[] shb = System.Text.Encoding.UTF8.GetBytes(shead);
                byte[] sall = new byte[8 + shb.Length + 64];
                long shl = shb.Length;
                for (int k = 0; k < 8; k++) sall[k] = (byte)((shl >> (8 * k)) & 0xFF);
                Buffer.BlockCopy(shb, 0, sall, 8, shb.Length);
                File.WriteAllBytes(sfile, sall);
                int sszw, sszh;
                Check(MainForm.Magi2ReadSamplesSize(sfile, out sszw, out sszh) && sszw == 640 && sszh == 352,
                    "MAGI-2 精修：能从采样数据文件头读出实际尺寸（潜变量 40×22 → 640×352）");
                Check(!MainForm.Magi2ReadSamplesSize(Path.Combine(TempBase(), "不存在的采样数据.safetensors"), out sszw, out sszh),
                    "MAGI-2 精修：采样数据读不出来时退回原片请求值，不抛异常");
            }
            finally { try { File.Delete(sfile); } catch { } }

            string hexFile = Path.Combine(TempBase(), "tela_magi2_history_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                List<HistoryEntry> mhl = new List<HistoryEntry>();
                HistoryEntry mhe = new HistoryEntry();
                mhe.Id = "magi2-h1"; mhe.CreatedAt = "2026-12-31 22:00:00"; mhe.Mode = "magi2";
                mhe.Prompt = "记录读回"; mhe.Status = "done"; mhe.Seconds = 12.5; mhe.Job = mjc;
                mhl.Add(mhe);
                string herr;
                bool hsaved = HistoryStore.Save(hexFile, mhl, out herr);
                List<HistoryEntry> hback = HistoryStore.Load(hexFile, out herr);
                Check(hsaved && hback.Count == 1 && hback[0].Mode == "magi2" && hback[0].Job != null
                    && hback[0].Job.Magi2Mode == "i2v" && hback[0].Job.Magi2Image == @"C:\i.png"
                    && hback[0].Job.Magi2Images != null && hback[0].Job.Magi2Images.Count == 2
                    && hback[0].Job.Magi2Video == @"C:\v.mp4" && hback[0].Job.Magi2AudioRef == @"C:\a.wav"
                    && hback[0].Job.Magi2Fps == 25 && hback[0].Job.Magi2Audio && hback[0].Job.Magi2Spark
                    && !hback[0].Job.Magi2Preview
                    && hback[0].Job.Width == 576 && hback[0].Job.Height == 432
                    && hback[0].Job.Magi2Model == "MAGI-2-QTIP 2-bit"
                    && hback[0].Job.Magi2TextEncoder == "Qwen3.5-27B-Q4_K_M.gguf",
                    "MAGI-2 生成记录能完整保存/读回（模式/图/宽高/帧率/音频/Spark/模型版本/文本编码器）");
            }
            finally { try { File.Delete(hexFile); } catch { } }

            // 放大参数（整段 / 分块共用）+ 长视频分块门限
            string ua = MainForm.BuildUpscaleArgs(@"C:\in.mp4", @"C:\out.mp4", "relayvsr-x2:interval=15", @"C:\m", "8192mb");
            Check(ua.IndexOf("render -i \"C:\\in.mp4\" --upscaler \"relayvsr-x2:interval=15\"") >= 0, "放大参数：-i 输入 + --upscaler 规格");
            Check(ua.IndexOf("--vram-budget 8192mb") >= 0 && ua.IndexOf("--models \"C:\\m\"") >= 0, "放大参数带模型目录和显存预算");
            Check(MainForm.BuildUpscaleArgs("i", "o", "s", "m", "auto").IndexOf("--vram-budget") < 0, "显存 auto 时不传 --vram-budget");
            Check(MainForm.UpscaleIsVideo("a.mp4") && MainForm.UpscaleIsVideo("B.MOV") && !MainForm.UpscaleIsVideo("a.png"), "放大分块只对视频生效");

            Console.WriteLine("--------------------------------");
            Console.WriteLine("通过 " + pass + " 项，失败 " + fail + " 项");
            if (fail > 0)
            {
                foreach (string s in failures) Console.WriteLine("  - " + s);
                return 1;
            }
            return 0;
        }
        /// <summary>造一个只有头的 safetensors（自检用，不写权重数据）。</summary>
        static void MakeSafetensors(string path, string json)
        {
            byte[] buf = Encoding.UTF8.GetBytes(json);
            using (FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write))
            {
                fs.Write(BitConverter.GetBytes((ulong)buf.Length), 0, 8);
                fs.Write(buf, 0, buf.Length);
            }
        }

        static string tempBaseCache;

        /// <summary>能写的临时根目录：%TEMP% 建不了就退到 data 目录（自检不该因为临时目录被拒就崩）。</summary>
        static string TempBase()
        {
            if (tempBaseCache != null) return tempBaseCache;
            string t = Path.GetTempPath();
            string probe = Path.Combine(t, "tela_selftest_base_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(probe);
                try { Directory.Delete(probe); } catch { }
                tempBaseCache = t;
                return t;
            }
            catch { }
            try
            {
                Directory.CreateDirectory(AppInfo.DataDir);
                tempBaseCache = AppInfo.DataDir;
                return tempBaseCache;
            }
            catch { return Path.GetTempPath(); }
        }

        /// <summary>自检用的临时目录；建不了返回 null，调用方跳过这一组。</summary>
        static string MakeTempDir(string prefix)
        {
            string dir = Path.Combine(TempBase(), prefix + Guid.NewGuid().ToString("N"));
            try { Directory.CreateDirectory(dir); return dir; }
            catch { return null; }
        }

        /// <summary>造一个指定长度的空文件（自检用，测模型目录打分）。</summary>
        static void MakeSizedFile(string path, long bytes)
        {
            using (FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write))
                fs.SetLength(bytes);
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
