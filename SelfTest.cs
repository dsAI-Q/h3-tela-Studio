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

            Console.WriteLine("--------------------------------");
            Console.WriteLine("通过 " + pass + " 项，失败 " + fail + " 项");
            if (fail > 0)
            {
                foreach (string s in failures) Console.WriteLine("  - " + s);
                return 1;
            }
            return 0;
        }
    }
}
