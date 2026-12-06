// H3Tela.cs - 核心：tela 进程管理、HTTP 调用、路径与资源工具
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace TelaStudio
{
    public static class AppInfo
    {
        public const string Version = "0.2.1";
        public const string Title = "大圣Ai · tela-Studio";
        public const string DefaultPort = "8765";

        /// <summary>
        /// tela.exe 默认位置：先找程序目录下的 tela/bin/tela.exe（便携布局），
        /// 再找上一级的 tela/bin，最后回退到作者机器上的常见位置；都没有就留空让用户选。
        /// </summary>
        public static string DefaultTelaExe
        {
            get
            {
                try
                {
                    string[] cands = new string[]
                    {
                        Path.Combine(AppDir, "tela", "bin", "tela.exe"),
                        Path.Combine(AppDir, "tela.exe"),
                        Path.Combine(AppDir, "..", "tela", "bin", "tela.exe"),
                        @"E:\h3-tela\tela\bin\tela.exe",
                        @"C:\tela\bin\tela.exe",
                    };
                    foreach (string c in cands)
                    {
                        string f = Path.GetFullPath(c);
                        if (File.Exists(f)) return f;
                    }
                }
                catch { }
                return "";
            }
        }

        /// <summary>模型根目录：程序目录\models 优先，其次上一级，最后作者机器路径。</summary>
        public static string DefaultModels
        {
            get
            {
                try
                {
                    string[] cands = new string[]
                    {
                        Path.Combine(AppDir, "models"),
                        Path.Combine(AppDir, "..", "models"),
                        @"E:\h3-tela\models",
                    };
                    foreach (string c in cands)
                    {
                        string d = Path.GetFullPath(c);
                        if (Directory.Exists(Path.Combine(d, "diffusion_models"))) return d;
                    }
                }
                catch { }
                return Path.Combine(AppDir, "models");
            }
        }

        public static string AppDir
        {
            get
            {
                try { return Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location); }
                catch { return Environment.CurrentDirectory; }
            }
        }

        /// <summary>工作目录：程序目录\data（设置、日志、临时参考图）。</summary>
        public static string DataDir
        {
            get
            {
                string d = Path.Combine(AppDir, "data");
                try { Directory.CreateDirectory(d); } catch { }
                return d;
            }
        }

        public static string RefsDir
        {
            get
            {
                string d = Path.Combine(DataDir, "refs");
                try { Directory.CreateDirectory(d); } catch { }
                return d;
            }
        }
    }

    /// <summary>一条渲染请求。</summary>
    public class RenderJob
    {
        public string Mode = "ref2va";          // ref2va | fl2va | image
        public string Prompt = "";
        public List<string> Refs = new List<string>();      // Ref2VA 参考图（最多 9）
        public List<string> RefVideos = new List<string>(); // 参考视频（最多 3，含音频轨）
        public List<string> RefAudios = new List<string>(); // 参考音频（最多 3）
        public string FirstFrame = "";          // FL2VA 首帧
        public string LastFrame = "";           // FL2VA 尾帧（可空）
        public int Width = 832, Height = 480;
        public int Frames = 49;
        public int Steps = 5;
        public int Seed = -1;
        public string Lora = "";                // 文件名（不含目录）
        public string Sampler = "lcm";          // lcm | euler | piflow
        public double Cfg = 1.0;
        public int Crf = 16;

        // Viggle 重制
        public string VigSrc = "";              // 源视频
        public string VigPins = "";             // 锁定帧，如 "12,184"
        public bool VigEdit = false;            // true=视频剪辑，false=角色互换
        public List<string> VigRefs = new List<string>();

        public string OutputPath = "";
        public string Checkpoint = "";          // 空 = 按模式默认
        public string VramBudget = "";          // 空 = auto
    }

    public static class Core
    {
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };

        // ---------------- HTTP ----------------

        public static string HttpGet(string url, int timeoutSec = 5)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = timeoutSec * 1000;
            req.Proxy = null;
            using (WebResponse r = req.GetResponse())
            using (Stream s = r.GetResponseStream())
            using (StreamReader sr = new StreamReader(s, Encoding.UTF8))
                return sr.ReadToEnd();
        }

        /// <summary>POST JSON，返回响应原文。超时按秒算，默认 30 分钟。失败时抛出带响应体的异常。</summary>
        public static string HttpPostJson(string url, string json, int timeoutSec = 1800)
        {
            byte[] buf = Encoding.UTF8.GetBytes(json);
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = "application/json; charset=utf-8";
            req.ContentLength = buf.Length;
            req.Timeout = timeoutSec * 1000;
            req.ReadWriteTimeout = timeoutSec * 1000;
            req.Proxy = null;
            try
            {
                using (Stream s = req.GetRequestStream()) s.Write(buf, 0, buf.Length);
                using (WebResponse r = req.GetResponse())
                using (Stream s = r.GetResponseStream())
                using (StreamReader sr = new StreamReader(s, Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch (WebException we)
            {
                // 400/500 时把 tela 返回的错误原文带出来，不然用户只看到「错误的请求」
                string body = "";
                try
                {
                    if (we.Response != null)
                    {
                        using (Stream es = we.Response.GetResponseStream())
                        using (StreamReader er = new StreamReader(es, Encoding.UTF8))
                            body = er.ReadToEnd();
                    }
                }
                catch { }
                HttpWebResponse hr = we.Response as HttpWebResponse;
                string code = hr != null ? ((int)hr.StatusCode).ToString() + " " + hr.StatusDescription : we.Status.ToString();
                throw new Exception("HTTP " + code + (body.Length > 0 ? "：\r\n" + body : ""), we);
            }
        }

        public static Dictionary<string, object> ParseJson(string text)
        {
            try { return Json.Deserialize<Dictionary<string, object>>(text); }
            catch { return null; }
        }

        public static string ToJson(object o) { return Json.Serialize(o); }

        /// <summary>读 health；不通返回 null。</summary>
        public static Dictionary<string, object> Health(string port)
        {
            try { return ParseJson(HttpGet("http://127.0.0.1:" + port + "/health", 3)); }
            catch { return null; }
        }

        public static bool IsReady(Dictionary<string, object> h)
        {
            return h != null && h.ContainsKey("ready") && h["ready"] is bool && (bool)h["ready"];
        }

        public static long GetLong(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return 0;
            try { return Convert.ToInt64(d[key], CultureInfo.InvariantCulture); }
            catch { return 0; }
        }

        public static string GetStr(Dictionary<string, object> d, string key, string def = "")
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return def;
            return Convert.ToString(d[key], CultureInfo.InvariantCulture);
        }

        // ---------------- 路径 ----------------

        public static bool HasNonAscii(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (char c in s) if (c > 127) return true;
            return false;
        }

        /// <summary>
        /// tela 走 ANSI 读文件，中文路径会被破坏。
        /// 路径含非 ASCII 时复制一份到 data\refs（ASCII 名）再交出去，原文件不动。
        /// </summary>
        public static string SafePath(string path, out string note)
        {
            note = "";
            if (string.IsNullOrEmpty(path)) return path;
            if (!HasNonAscii(path)) return path;
            try
            {
                string ext = Path.GetExtension(path);
                string name = "r" + DateTime.Now.ToString("HHmmssfff") + "_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ext;
                string dst = Path.Combine(AppInfo.RefsDir, name);
                File.Copy(path, dst, true);
                note = "中文路径已转存：" + Path.GetFileName(path) + " → data\\refs\\" + name;
                return dst;
            }
            catch (Exception ex)
            {
                note = "中文路径转存失败：" + ex.Message;
                return path;
            }
        }

        /// <summary>输出文件已存在时加 _2、_3，绝不覆盖。</summary>
        public static string UniquePath(string path)
        {
            if (!File.Exists(path)) return path;
            string dir = Path.GetDirectoryName(path);
            string stem = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            for (int i = 2; i < 10000; i++)
            {
                string p = Path.Combine(dir, stem + "_" + i + ext);
                if (!File.Exists(p)) return p;
            }
            return path;
        }

        public static string MakeDefaultOutput(string mode, string ext)
        {
            string root = Path.Combine(AppInfo.AppDir, "output");
            try { Directory.CreateDirectory(root); } catch { }
            string day = Path.Combine(root, DateTime.Now.ToString("yyyyMMdd"));
            try { Directory.CreateDirectory(day); } catch { }
            string name = "tela_" + mode + "_" + DateTime.Now.ToString("HHmmss") + ext;
            return UniquePath(Path.Combine(day, name));
        }

        // ---------------- 资源 ----------------

        public static long AvailPhysMB()
        {
            try
            {
                Native.MEMORYSTATUSEX m = new Native.MEMORYSTATUSEX();
                m.dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf(m);
                if (!Native.GlobalMemoryStatusEx(ref m)) return -1;
                return (long)(m.ullAvailPhys / (1024 * 1024));
            }
            catch { return -1; }
        }

        public static long TotalPhysMB()
        {
            try
            {
                Native.MEMORYSTATUSEX m = new Native.MEMORYSTATUSEX();
                m.dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf(m);
                if (!Native.GlobalMemoryStatusEx(ref m)) return -1;
                return (long)(m.ullTotalPhys / (1024 * 1024));
            }
            catch { return -1; }
        }

        /// <summary>用 nvidia-smi 读显存，返回 (freeMB, totalMB)；失败 (-1,-1)。</summary>
        public static void GpuMemory(out long freeMb, out long totalMb)
        {
            freeMb = -1; totalMb = -1;
            try
            {
                ProcessStartInfo si = new ProcessStartInfo("nvidia-smi",
                    "--query-gpu=memory.free,memory.total --format=csv,noheader,nounits");
                si.UseShellExecute = false;
                si.RedirectStandardOutput = true;
                si.CreateNoWindow = true;
                using (Process p = Process.Start(si))
                {
                    string line = p.StandardOutput.ReadLine();
                    p.WaitForExit(3000);
                    if (string.IsNullOrEmpty(line)) return;
                    string[] parts = line.Split(',');
                    if (parts.Length >= 2)
                    {
                        long f, t;
                        if (long.TryParse(parts[0].Trim(), out f) && long.TryParse(parts[1].Trim(), out t))
                        { freeMb = f; totalMb = t; }
                    }
                }
            }
            catch { }
        }
    }

    /// <summary>Windows API。</summary>
    internal static class Native
    {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        public struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
    }
}
