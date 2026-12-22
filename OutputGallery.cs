// OutputGallery.cs - 输出画廊的逻辑层（扫描成品 / 抽缩略图 / 读内嵌参数 / 移到回收站）
// 只做逻辑，不碰界面：界面层拿 GalleryItem 列表和缩略图路径自己排版。
// 依赖：System.* + System.Web.Extensions（JavaScriptSerializer）+ ffmpeg/ffprobe 外部进程。
// 约定：
//   成品目录结构为 <output>\<yyyyMMdd>\tela_<模式>_<HHmmss>.mp4|.png；
//   引擎 tela 0.5.21 起把 RenderSpec JSON 内嵌进成品：PNG 放 tEXt 块（关键字 tela），MP4 放容器 comment 标签；
//   删除一律走同目录 .trash 子目录（可恢复），这里不提供任何永久删除。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace TelaStudio
{
    /// <summary>画廊里的一条成品记录。字段都是公开字段，方便界面层直接绑定。</summary>
    public class GalleryItem
    {
        public string Path = "";                      // 成品绝对路径
        public string Name = "";                      // 文件名（含扩展名，例如 tela_ref2va_141318.mp4）
        public string Kind = "";                      // "video" / "image"
        public long Bytes;
        public DateTime Modified;
        public string ThumbPath = "";                 // 缩略图路径（没生成就为空）
        public Dictionary<string, object> Meta;       // 内嵌参数（读不到为 null）
    }

    /// <summary>输出画廊的纯逻辑实现：扫描、缩略图、读参数、回收站、摘要、自测。</summary>
    public static class OutputGallery
    {
        /// <summary>ffmpeg / ffprobe 单次调用的超时（毫秒）。超过就杀掉进程，绝不把界面线程拖死。</summary>
        public const int ProcessTimeoutMs = 20000;

        /// <summary>PNG 最多只读前 64 MB：成品不可能这么大，超过就是畸形或别的文件。</summary>
        const long MaxPngReadBytes = 64L * 1024 * 1024;

        /// <summary>回收站子目录名（和成品同目录，可恢复）。</summary>
        const string TrashDirName = ".trash";

        /// <summary>缩略图宽度（像素），高度按比例自动算，保证 jpg 需要的偶数。</summary>
        const int ThumbWidth = 320;

        static readonly string[] VideoExts = new string[] { ".mp4", ".mov", ".mkv", ".webm", ".avi", ".m4v" };
        static readonly string[] ImageExts = new string[] { ".png", ".jpg", ".jpeg", ".webp", ".bmp" };

        // ---------------- 扫描 ----------------

        /// <summary>
        /// 扫描成品目录（本层 + 一层 yyyyMMdd 日期子目录），按修改时间倒序返回。
        /// 跳过 .part/.tmp/以点开头的文件/隐藏与系统属性文件；单个坏目录或坏文件不拖垮整次扫描。
        /// 目录不存在或路径无效时返回空列表，并在 err 里给中文原因。
        /// </summary>
        public static List<GalleryItem> Scan(string dir, out string err)
        {
            err = "";
            List<GalleryItem> list = new List<GalleryItem>();
            if (string.IsNullOrEmpty(dir))
            {
                err = "没有指定要扫描的目录";
                return list;
            }
            string root;
            try { root = System.IO.Path.GetFullPath(dir); }
            catch (Exception ex) { err = "目录路径无效：" + ex.Message; return list; }
            if (!Directory.Exists(root))
            {
                err = "目录不存在：" + root;
                return list;
            }

            AddFromDir(root, list);

            // 只往下一层日期子目录找：成品按 <output>\<yyyyMMdd>\ 存放，再深就不是成品目录了
            // （也顺便跳过了 .trash 这种非日期目录）。
            try
            {
                foreach (string sub in Directory.GetDirectories(root))
                {
                    if (!IsDateDir(System.IO.Path.GetFileName(sub))) continue;
                    AddFromDir(sub, list);
                }
            }
            catch (Exception ex)
            {
                err = "读取日期子目录失败：" + ex.Message;
            }

            list.Sort(delegate(GalleryItem a, GalleryItem b)
            {
                int c = b.Modified.CompareTo(a.Modified);
                if (c != 0) return c;
                return string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        /// <summary>只收当前目录这一层（不递归）的成品文件。</summary>
        static void AddFromDir(string dir, List<GalleryItem> list)
        {
            string[] files;
            try { files = Directory.GetFiles(dir); }
            catch { return; }  // 单个目录没权限/被占用时跳过，不影响其它日期目录
            foreach (string f in files)
            {
                try
                {
                    string name = System.IO.Path.GetFileName(f);
                    if (name.Length == 0 || name[0] == '.') continue;   // 隐藏/临时/回收站里的文件统一不认
                    string ext = System.IO.Path.GetExtension(f).ToLowerInvariant();
                    if (ext == ".part" || ext == ".tmp") continue;      // 正在渲染或下载的半成品
                    string kind = KindOf(ext);
                    if (kind.Length == 0) continue;
                    FileInfo fi = new FileInfo(f);
                    if (!fi.Exists) continue;
                    FileAttributes attr = fi.Attributes;
                    if ((attr & FileAttributes.Hidden) != 0) continue;
                    if ((attr & FileAttributes.System) != 0) continue;

                    GalleryItem it = new GalleryItem();
                    it.Path = fi.FullName;
                    it.Name = fi.Name;
                    it.Kind = kind;
                    it.Bytes = fi.Length;
                    it.Modified = fi.LastWriteTime;
                    list.Add(it);
                }
                catch { }  // 单个坏文件（被删/无权限）跳过
            }
        }

        /// <summary>日期子目录：8 位纯数字 yyyyMMdd。</summary>
        static bool IsDateDir(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length != 8) return false;
            for (int i = 0; i < name.Length; i++)
                if (name[i] < '0' || name[i] > '9') return false;
            return true;
        }

        /// <summary>扩展名 → "video" / "image"；不认识的返回空串。</summary>
        static string KindOf(string extLower)
        {
            for (int i = 0; i < VideoExts.Length; i++) if (extLower == VideoExts[i]) return "video";
            for (int i = 0; i < ImageExts.Length; i++) if (extLower == ImageExts[i]) return "image";
            return "";
        }

        // ---------------- 缩略图 ----------------

        /// <summary>
        /// 用 ffmpeg 抽一帧缩略图到 cacheDir，文件名是成品路径的 SHA1（避免不同日期目录重名）。
        /// 命中未过期的缓存时直接返回（不启动 ffmpeg）；成功返回缩略图绝对路径，失败返回空串并在 err 里说明。
        /// 先写临时文件、成功后再改名，避免半张损坏的 jpg 留在缓存里被界面加载。
        /// </summary>
        public static string MakeThumb(GalleryItem item, string ffmpegPath, string cacheDir, out string err)
        {
            err = "";
            if (item == null || string.IsNullOrEmpty(item.Path))
            {
                err = "条目为空，没法生成缩略图";
                return "";
            }
            string src = item.Path;
            if (!File.Exists(src))
            {
                err = "成品文件不存在：" + src;
                return "";
            }
            if (string.IsNullOrEmpty(cacheDir))
            {
                err = "没有指定缩略图缓存目录";
                return "";
            }

            string cacheFull;
            string thumb;
            try
            {
                cacheFull = System.IO.Path.GetFullPath(cacheDir);
                Directory.CreateDirectory(cacheFull);
                thumb = System.IO.Path.Combine(cacheFull, PathHash(src) + ".jpg");
                // 缓存复用：成品文件名带时间戳、不会原地改写；缩略图不比成品旧就够用了。
                // 先查缓存再找 ffmpeg：缓存命中时连 ffmpeg 都不用启动。
                FileInfo ti = new FileInfo(thumb);
                if (ti.Exists && ti.Length > 0 && ti.LastWriteTimeUtc >= File.GetLastWriteTimeUtc(src))
                    return thumb;
            }
            catch (Exception ex)
            {
                err = "准备缩略图缓存目录失败：" + ex.Message;
                return "";
            }

            string ff = ResolveTool(ffmpegPath, "ffmpeg.exe");
            if (ff.Length == 0)
            {
                err = "没找到 ffmpeg（先做一次环境检测，或把 ffmpeg.exe 的完整路径传进来）";
                return "";
            }

            string kind = item.Kind;
            if (string.IsNullOrEmpty(kind)) kind = KindOf(System.IO.Path.GetExtension(src).ToLowerInvariant());

            string tmp = thumb + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp.jpg";
            string vf = "scale=" + ThumbWidth + ":-2:flags=lanczos";
            string output;
            int code;
            try
            {
                if (kind == "video")
                {
                    // 取 0.5 秒处的帧（比首帧更有代表性）；片子短于 0.5 秒会抽不到，再退回首帧重试一次
                    string args = "-hide_banner -loglevel error -y -ss 0.5 -i " + Q(src)
                        + " -frames:v 1 -an -vf " + Q(vf) + " -q:v 4 " + Q(tmp);
                    code = RunTool(ff, args, ProcessTimeoutMs, out output);
                    if (code != 0 || !(File.Exists(tmp) && new FileInfo(tmp).Length > 0))
                    {
                        TryDeleteFile(tmp);
                        args = "-hide_banner -loglevel error -y -i " + Q(src)
                            + " -frames:v 1 -an -vf " + Q(vf) + " -q:v 4 " + Q(tmp);
                        code = RunTool(ff, args, ProcessTimeoutMs, out output);
                    }
                }
                else
                {
                    // 图片同样走 ffmpeg 缩放成统一尺寸的 jpg：界面层不用区分 PNG/JPG/WebP
                    string args = "-hide_banner -loglevel error -y -i " + Q(src)
                        + " -frames:v 1 -vf " + Q(vf) + " -q:v 4 " + Q(tmp);
                    code = RunTool(ff, args, ProcessTimeoutMs, out output);
                }
            }
            catch (Exception ex)
            {
                TryDeleteFile(tmp);
                err = "抽缩略图失败：" + ex.Message;
                return "";
            }

            try
            {
                if (code == -2)
                {
                    err = "ffmpeg 超过 " + (ProcessTimeoutMs / 1000) + " 秒没返回（成品可能损坏或被占用）";
                    return "";
                }
                if (code != 0 || !File.Exists(tmp) || new FileInfo(tmp).Length == 0)
                {
                    err = "ffmpeg 没能抽出缩略图：" + (FirstLine(output).Length > 0
                        ? FirstLine(output)
                        : "退出码 " + code + "（文件可能不是有效视频/图片）");
                    return "";
                }
                if (File.Exists(thumb)) File.Delete(thumb);  // 只删缓存目录里的旧缩略图，不碰用户成品
                File.Move(tmp, thumb);
                return thumb;
            }
            catch (Exception ex)
            {
                err = "保存缩略图失败：" + ex.Message;
                return "";
            }
            finally
            {
                TryDeleteFile(tmp);  // 移动成功后 tmp 已不存在；失败时清掉半成品
            }
        }

        /// <summary>成品路径 → SHA1 十六进制串。统一用小写全路径，盘符大小写不同也命中同一份缓存。</summary>
        static string PathHash(string path)
        {
            string norm;
            try { norm = System.IO.Path.GetFullPath(path).ToLowerInvariant(); }
            catch { norm = (path ?? "").ToLowerInvariant(); }
            using (SHA1 sha = SHA1.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(norm));
                StringBuilder sb = new StringBuilder(h.Length * 2);
                for (int i = 0; i < h.Length; i++) sb.Append(h[i].ToString("x2"));
                return sb.ToString();
            }
        }

        // ---------------- 读内嵌参数 ----------------

        /// <summary>
        /// 读内嵌的 RenderSpec 参数：PNG 自己解析 tEXt 块（关键字 tela）；视频用 ffprobe 读 format.tags.comment。
        /// 读不到返回 null，并在 err 里给出中文原因（旧版引擎没内嵌 / 文件损坏 / 找不到工具 等）。
        /// </summary>
        public static Dictionary<string, object> ReadMeta(GalleryItem item, string ffprobePath, out string err)
        {
            err = "";
            if (item == null || string.IsNullOrEmpty(item.Path))
            {
                err = "条目为空，没法读取内嵌参数";
                return null;
            }
            string path = item.Path;
            if (!File.Exists(path))
            {
                err = "成品文件不存在：" + path;
                return null;
            }
            string kind = item.Kind;
            if (string.IsNullOrEmpty(kind)) kind = KindOf(System.IO.Path.GetExtension(path).ToLowerInvariant());

            if (kind == "image")
            {
                string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
                if (ext != ".png")
                {
                    err = "目前只支持从 PNG 的 tEXt 块读内嵌参数，" + ext + " 图片读不了";
                    return null;
                }
                return ReadPngMeta(path, out err);
            }
            if (kind == "video") return ReadVideoMeta(path, ffprobePath, out err);

            err = "不认识的成品类型，读不了内嵌参数";
            return null;
        }

        /// <summary>
        /// 解析 PNG 的 tEXt 块。只顺序读文件头，IDAT 等大块直接 seek 跳过，绝不整文件读进内存；
        /// 并且总读取范围限制在前 64 MB 内，chunk 声明长度越界就当场判损坏。
        /// </summary>
        static Dictionary<string, object> ReadPngMeta(string path, out string err)
        {
            err = "";
            string rawText = null;
            long totalLen = 0;
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (BinaryReader br = new BinaryReader(fs, Encoding.ASCII))
                {
                    totalLen = fs.Length;
                    long limit = Math.Min(totalLen, MaxPngReadBytes);
                    if (limit < 8)
                    {
                        err = "PNG 文件太小，不是有效图片（文件可能损坏或被截断）";
                        return null;
                    }
                    byte[] sig = br.ReadBytes(8);
                    byte[] pngSig = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
                    bool sigOk = sig.Length == 8;
                    for (int i = 0; sigOk && i < 8; i++) if (sig[i] != pngSig[i]) sigOk = false;
                    if (!sigOk)
                    {
                        err = "不是有效的 PNG 文件（文件头魔数不对）";
                        return null;
                    }

                    long pos = 8;
                    bool sawIhdr = false;
                    while (pos + 12 <= limit)
                    {
                        fs.Position = pos;
                        byte[] lenBytes = br.ReadBytes(4);
                        if (lenBytes.Length < 4) break;
                        uint len = ((uint)lenBytes[0] << 24) | ((uint)lenBytes[1] << 16) | ((uint)lenBytes[2] << 8) | lenBytes[3];
                        byte[] typeBytes = br.ReadBytes(4);
                        if (typeBytes.Length < 4) break;
                        string type = Encoding.ASCII.GetString(typeBytes);
                        long dataStart = pos + 8;

                        // 畸形文件可能声明 4 GB 的 chunk：先看数据 + 4 字节 CRC 是否落在 64 MB 读取上限内，
                        // 越界直接判损坏，绝不去分配/读取它。
                        if ((long)len > limit - dataStart - 4)
                        {
                            err = "PNG 数据块长度越界或超过 " + (MaxPngReadBytes / (1024 * 1024)) + " MB 读取上限（文件可能损坏）";
                            return null;
                        }

                        if (type == "tEXt")
                        {
                            byte[] data = br.ReadBytes((int)len);
                            if (data.Length < (int)len)
                            {
                                err = "PNG 文件被截断（tEXt 块读不完整）";
                                return null;
                            }
                            int z = Array.IndexOf<byte>(data, 0);
                            if (z > 0)
                            {
                                string keyword = Encoding.ASCII.GetString(data, 0, z);
                                if (keyword == "tela")
                                {
                                    // PNG 规范的 tEXt 是 Latin-1，但引擎写的是 JSON（可能含中文），按 UTF-8 解码
                                    rawText = Encoding.UTF8.GetString(data, z + 1, data.Length - z - 1);
                                    break;
                                }
                            }
                        }
                        else if (type == "IEND")
                        {
                            break;
                        }
                        else if (type == "IHDR")
                        {
                            sawIhdr = true;
                        }
                        pos = dataStart + (long)len + 4;  // 其余大块（如 IDAT）不读内容，靠 seek 跳过
                    }
                    if (rawText == null && !sawIhdr)
                    {
                        err = "PNG 缺少 IHDR 头块（文件可能损坏）";
                        return null;
                    }
                }
            }
            catch (Exception ex)
            {
                err = "读取 PNG 失败：" + ex.Message;
                return null;
            }

            if (rawText == null)
            {
                if (totalLen > MaxPngReadBytes)
                    err = "PNG 超过 " + (MaxPngReadBytes / (1024 * 1024)) + " MB 读取上限，前 " + (MaxPngReadBytes / (1024 * 1024)) + " MB 里没找到 tela 参数";
                else
                    err = "PNG 里没有 tela 参数（可能是旧版引擎生成的成品，或引擎没开 --metadata）";
                return null;
            }
            return ParseMetaJson(rawText, out err);
        }

        /// <summary>视频成品：用 ffprobe 读容器 comment 标签（引擎把 RenderSpec JSON 写在这里）。</summary>
        static Dictionary<string, object> ReadVideoMeta(string path, string ffprobePath, out string err)
        {
            err = "";
            string fp = ResolveTool(ffprobePath, "ffprobe.exe");
            if (fp.Length == 0)
            {
                err = "没找到 ffprobe（先做一次环境检测，或把 ffprobe.exe 的完整路径传进来）";
                return null;
            }
            string args = "-v error -show_entries format_tags=comment -of json " + Q(path);
            string output;
            int code = RunTool(fp, args, ProcessTimeoutMs, out output);
            if (code == -2)
            {
                err = "ffprobe 超过 " + (ProcessTimeoutMs / 1000) + " 秒没返回（文件可能损坏或正被占用）";
                return null;
            }
            if (code != 0)
            {
                err = "ffprobe 读取失败：" + FirstLine(output);
                return null;
            }

            string raw = null;
            try
            {
                object o = NewSerializer().DeserializeObject(output);
                Dictionary<string, object> root = o as Dictionary<string, object>;
                if (root != null && root.ContainsKey("format") && root["format"] is Dictionary<string, object>)
                {
                    Dictionary<string, object> fmt = (Dictionary<string, object>)root["format"];
                    object tagsObj;
                    if (fmt.TryGetValue("tags", out tagsObj) && tagsObj is Dictionary<string, object>)
                    {
                        foreach (KeyValuePair<string, object> kv in (Dictionary<string, object>)tagsObj)
                        {
                            // ffprobe 的标签大小写取决于封装器，统一按不区分大小写匹配
                            if (string.Equals(kv.Key, "comment", StringComparison.OrdinalIgnoreCase))
                            {
                                raw = kv.Value as string;
                                break;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                err = "ffprobe 输出解析失败：" + ex.Message;
                return null;
            }

            if (raw == null)
            {
                err = "MP4 里没有 comment 标签（可能是旧版引擎生成的成品，或引擎没开 --metadata）";
                return null;
            }
            return ParseMetaJson(raw, out err);
        }

        /// <summary>内嵌参数 JSON → 字典。不是合法 JSON 对象（被截断/是数组/空串）返回 null + 中文原因。</summary>
        static Dictionary<string, object> ParseMetaJson(string text, out string err)
        {
            err = "";
            string t = (text ?? "").Trim();
            t = t.Trim('\0', '\uFEFF').Trim();  // 个别引擎会用 NUL 补齐，顺手去掉
            if (t.Length == 0)
            {
                err = "内嵌参数是空的";
                return null;
            }
            try
            {
                object o = NewSerializer().DeserializeObject(t);
                Dictionary<string, object> d = o as Dictionary<string, object>;
                if (d == null)
                {
                    // 个别封装会在 JSON 前后带说明文字：退一步只取最外层的 { ... }
                    int a = t.IndexOf('{'), b = t.LastIndexOf('}');
                    if (a >= 0 && b > a)
                    {
                        try
                        {
                            o = NewSerializer().DeserializeObject(t.Substring(a, b - a + 1));
                            d = o as Dictionary<string, object>;
                        }
                        catch { d = null; }
                    }
                }
                if (d == null)
                {
                    err = "内嵌参数不是有效的 JSON 对象（可能被截断）";
                    return null;
                }
                return d;
            }
            catch (Exception ex)
            {
                err = "内嵌参数 JSON 解析失败：" + ex.Message;
                return null;
            }
        }

        /// <summary>JSON 序列化器：放宽长度上限，避免带长提示词的参数被默认 2 MB 上限拒绝。</summary>
        static JavaScriptSerializer NewSerializer()
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = 16 * 1024 * 1024;
            return js;
        }

        // ---------------- 回收站 ----------------

        /// <summary>
        /// 删除 = 移到成品同目录下的 .trash 子目录（可恢复），返回移动后的路径；绝不做永久删除。
        /// 回收站里已有同名文件时自动加时间戳 + 序号，不覆盖（覆盖等于永久删除）。
        /// </summary>
        public static string MoveToTrash(GalleryItem item, out string err)
        {
            err = "";
            if (item == null || string.IsNullOrEmpty(item.Path))
            {
                err = "条目为空，没法移到回收站";
                return "";
            }
            string src;
            try { src = System.IO.Path.GetFullPath(item.Path); }
            catch (Exception ex) { err = "路径无效：" + ex.Message; return ""; }
            if (!File.Exists(src))
            {
                err = "文件不存在，可能已经被移走：" + src;
                return "";
            }
            try
            {
                string dir = System.IO.Path.GetDirectoryName(src);
                if (string.IsNullOrEmpty(dir)) { err = "找不到成品所在目录：" + src; return ""; }
                string trash = System.IO.Path.Combine(dir, TrashDirName);
                Directory.CreateDirectory(trash);

                string name = System.IO.Path.GetFileName(src);
                string dst = System.IO.Path.Combine(trash, name);
                if (File.Exists(dst))
                {
                    string stem = System.IO.Path.GetFileNameWithoutExtension(name);
                    string ext = System.IO.Path.GetExtension(name);
                    string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                    dst = System.IO.Path.Combine(trash, stem + "_" + stamp + ext);
                    int n = 2;
                    while (File.Exists(dst))
                    {
                        dst = System.IO.Path.Combine(trash, stem + "_" + stamp + "_" + n + ext);
                        n++;
                    }
                }
                // 同盘移动只是改目录项，不复制数据；原路径随即消失
                File.Move(src, dst);
                return dst;
            }
            catch (Exception ex)
            {
                err = "移到 .trash 失败（文件可能正被播放器或其他程序占用）：" + ex.Message;
                return "";
            }
        }

        // ---------------- 人读摘要 ----------------

        /// <summary>
        /// 人读摘要：类型 / 文件大小 / 尺寸 / 时长 / 帧数 / 步数 / 采样器 / 种子。
        /// 每一项都是「有就写，没有就省略」，不输出空占位；item 为 null 返回空串。
        /// </summary>
        public static string Describe(GalleryItem item)
        {
            if (item == null) return "";
            List<string> parts = new List<string>();
            if (item.Kind == "video") parts.Add("视频");
            else if (item.Kind == "image") parts.Add("图片");
            else parts.Add("成品");
            if (item.Bytes > 0) parts.Add(HumanSize(item.Bytes));

            Dictionary<string, object> m = item.Meta;
            if (m != null)
            {
                double w = Num(m, "width", "w");
                double h = Num(m, "height", "h");
                if (w > 0 && h > 0)
                    parts.Add(((long)Math.Round(w)).ToString(CultureInfo.InvariantCulture) + "×" + ((long)Math.Round(h)).ToString(CultureInfo.InvariantCulture));

                double dur = Num(m, "duration", "duration_s", "duration_sec", "seconds");
                double frames = Num(m, "frames", "num_frames");
                double fps = Num(m, "fps", "frame_rate");
                if (dur <= 0 && frames > 0)
                {
                    // 没写时长就按时长 = 帧数 / 帧率 推算；引擎的帧率固定 24（见 Core.FramesToSeconds）
                    if (fps > 0) dur = frames / fps;
                    else if (item.Kind == "video") dur = frames / 24.0;
                }
                if (dur > 0) parts.Add(dur.ToString("0.##", CultureInfo.InvariantCulture) + " 秒");
                if (frames > 0) parts.Add(((long)Math.Round(frames)).ToString(CultureInfo.InvariantCulture) + " 帧");

                double steps = Num(m, "steps", "num_steps", "inference_steps");
                if (steps > 0) parts.Add(((long)Math.Round(steps)).ToString(CultureInfo.InvariantCulture) + " 步");

                string sampler = Str(m, "sampler", "sampler_name");
                if (sampler.Length > 0) parts.Add(sampler);

                string seed = SeedText(m);
                if (seed.Length > 0) parts.Add("种子 " + seed);
            }
            return string.Join(" · ", parts.ToArray());
        }

        static string HumanSize(long b)
        {
            if (b < 0) b = 0;
            if (b < 1024) return b.ToString(CultureInfo.InvariantCulture) + " B";
            double kb = b / 1024.0;
            if (kb < 1024) return kb.ToString("0.#", CultureInfo.InvariantCulture) + " KB";
            double mb = kb / 1024.0;
            if (mb < 1024) return mb.ToString("0.##", CultureInfo.InvariantCulture) + " MB";
            return (mb / 1024.0).ToString("0.##", CultureInfo.InvariantCulture) + " GB";
        }

        /// <summary>按候选键名取值（不区分大小写）；没有返回 null。</summary>
        static object FindValue(Dictionary<string, object> m, string[] keys)
        {
            foreach (string k in keys)
            {
                if (m.ContainsKey(k)) return m[k];
                foreach (KeyValuePair<string, object> kv in m)
                    if (string.Equals(kv.Key, k, StringComparison.OrdinalIgnoreCase)) return kv.Value;
            }
            return null;
        }

        static bool IsNumber(object v)
        {
            return v is int || v is long || v is short || v is byte || v is sbyte
                || v is uint || v is ulong || v is ushort || v is float || v is double || v is decimal;
        }

        /// <summary>读数值字段；类型不对或解析不了就当没有（0），绝不抛异常。</summary>
        static double Num(Dictionary<string, object> m, params string[] keys)
        {
            object v = FindValue(m, keys);
            if (v == null || v is bool) return 0;
            if (IsNumber(v))
            {
                try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); }
                catch { return 0; }
            }
            string s = v as string;
            double d;
            if (s != null && double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
            return 0;
        }

        static string Str(Dictionary<string, object> m, params string[] keys)
        {
            object v = FindValue(m, keys);
            if (v == null) return "";
            string s = v as string;
            if (s != null) return s.Trim();
            if (IsNumber(v))
            {
                try { return Convert.ToString(v, CultureInfo.InvariantCulture); }
                catch { return ""; }
            }
            return "";
        }

        /// <summary>种子单独处理：可能是 0 或负数，也可能是很大的整数，不能当成「没有」。</summary>
        static string SeedText(Dictionary<string, object> m)
        {
            object v = FindValue(m, new string[] { "seed" });
            if (v == null || v is bool) return "";
            if (v is string) return ((string)v).Trim();
            if (v is long || v is int || v is ulong || v is uint || v is short) return Convert.ToString(v, CultureInfo.InvariantCulture);
            if (IsNumber(v))
            {
                try { return Convert.ToDouble(v, CultureInfo.InvariantCulture).ToString("0", CultureInfo.InvariantCulture); }
                catch { return ""; }
            }
            return "";
        }

        // ---------------- 外部进程与工具 ----------------

        /// <summary>
        /// 同步跑一个外部程序并收集 stdout+stderr，带超时。返回退出码；-2 = 超时已杀掉，-1 = 启动失败。
        /// 截断说明：-2/-1 是内部约定的哨兵值，ffmpeg/ffprobe 正常不会返回它们。
        /// </summary>
        static int RunTool(string exe, string args, int timeoutMs, out string output)
        {
            output = "";
            try
            {
                ProcessStartInfo si = new ProcessStartInfo(exe, args);
                si.UseShellExecute = false;
                si.CreateNoWindow = true;
                si.RedirectStandardOutput = true;
                si.RedirectStandardError = true;
                try { si.StandardOutputEncoding = Encoding.UTF8; si.StandardErrorEncoding = Encoding.UTF8; } catch { }
                StringBuilder sb = new StringBuilder();
                object gate = new object();
                using (Process p = new Process())
                {
                    p.StartInfo = si;
                    p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
                    { if (e.Data != null) { lock (gate) sb.AppendLine(e.Data); } };
                    p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                    { if (e.Data != null) { lock (gate) sb.AppendLine(e.Data); } };
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch { }
                        lock (gate) output = sb.ToString();
                        return -2;
                    }
                    p.WaitForExit();  // 等异步读取收尾，否则刚退出时可能拿不到最后几行错误
                    lock (gate) output = sb.ToString();
                    return p.ExitCode;
                }
            }
            catch (Exception ex)
            {
                output = ex.Message;
                return -1;
            }
        }

        /// <summary>
        /// 按 Windows 命令行规则给参数加引号：路径含空格/中文原样保留；双引号转义为 \"，
        /// 引号前的反斜杠成对加倍（JSON 元数据当参数传时也走这里，不然内层引号会被吞掉）。
        /// </summary>
        static string Q(string s)
        {
            if (s == null) s = "";
            StringBuilder sb = new StringBuilder();
            sb.Append('"');
            int bs = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\') { bs++; continue; }
                if (c == '"')
                {
                    sb.Append('\\', bs * 2 + 1);
                    sb.Append('"');
                    bs = 0;
                    continue;
                }
                if (bs > 0) { sb.Append('\\', bs); bs = 0; }
                sb.Append(c);
            }
            if (bs > 0) sb.Append('\\', bs * 2);
            sb.Append('"');
            return sb.ToString();
        }

        /// <summary>
        /// 定位 ffmpeg/ffprobe：优先用调用方给的路径（也接受只给目录），其次按 PATH 找。
        /// 找不到返回空串，由调用方给出提示（界面层应传 EnvFixer.FindFfmpeg()/FindFfprobe() 的结果）。
        /// </summary>
        static string ResolveTool(string given, string exeName)
        {
            try
            {
                if (!string.IsNullOrEmpty(given))
                {
                    string g = given.Trim().Trim('"');
                    if (File.Exists(g)) return g;
                    try
                    {
                        string inDir = System.IO.Path.Combine(g, exeName);
                        if (File.Exists(inDir)) return inDir;
                    }
                    catch { }
                }
                string env = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (string raw in env.Split(';'))
                {
                    string d = raw.Trim().Trim('"');
                    if (d.Length == 0) continue;
                    try
                    {
                        string p = System.IO.Path.Combine(d, exeName);
                        if (File.Exists(p)) return p;
                    }
                    catch { }
                }
            }
            catch { }
            return "";
        }

        static string FirstLine(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            foreach (string raw in s.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string t = raw.Trim();
                if (t.Length == 0) continue;
                return t.Length > 200 ? t.Substring(0, 200) : t;
            }
            return "";
        }

        /// <summary>只清我们自己生成的临时/缓存文件，吞掉一切异常。</summary>
        static void TryDeleteFile(string path)
        {
            try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); }
            catch { }
        }

        // ---------------- 自测 ----------------

        /// <summary>
        /// 自测（--selftest 用）。在系统临时目录建一个一次性测试目录，跑完删掉；返回失败条数。
        /// 覆盖：扫描排序与跳过临时文件、PNG 元数据读取与畸形输入、缩略图、MP4 元数据、回收站往返、摘要。
        /// 没找到 ffmpeg/ffprobe 时，相关项记为「跳过」而不是失败。
        /// </summary>
        public static int SelfTest(Action<bool, string> check)
        {
            if (check == null) check = delegate(bool ok, string name) { };
            int fails = 0;
            Action<bool, string> ck = delegate(bool ok, string name)
            {
                if (!ok) fails++;
                check(ok, name);
            };

            // 受限环境（沙箱 / 权限收紧）里系统临时目录可能不可写：先挑一个真能写的目录再开跑
            string root = PickSelfTestDir();
            try
            {
                if (root.Length == 0)
                    root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tela-gallery-selftest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(root);
                string ffmpeg = FindToolForTest("ffmpeg.exe", @"D:\ProgramData\ffmpeg-9.0.1-full_build\bin\ffmpeg.exe");
                string ffprobe = "";
                if (ffmpeg.Length > 0)
                {
                    string p = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(ffmpeg), "ffprobe.exe");
                    if (File.Exists(p)) ffprobe = p;
                }
                if (ffprobe.Length == 0) ffprobe = FindToolForTest("ffprobe.exe", @"D:\ProgramData\ffmpeg-9.0.1-full_build\bin\ffprobe.exe");

                SelfTestScan(root, ck);
                SelfTestPng(root, ck);
                SelfTestTrashAndDescribe(root, ck);
                SelfTestMedia(root, ck, ffmpeg, ffprobe);
                SelfTestBadInputs(root, ck);
            }
            catch (Exception ex)
            {
                ck(false, "自测过程抛了异常：" + ex.Message);
            }
            finally
            {
                try { if (root.Length > 0 && Directory.Exists(root)) Directory.Delete(root, true); } catch { }
            }
            return fails;
        }

        /// <summary>
        /// 给自测挑一个可写的临时目录：优先系统临时目录；受限环境里临时目录可能不可写，
        /// 依次退回 LOCALAPPDATA\tela-Studio、程序所在目录、当前目录。每个候选都实际写一个探针文件验证。
        /// </summary>
        static string PickSelfTestDir()
        {
            string tag = "tela-gallery-selftest-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            List<string> bases = new List<string>();
            try { bases.Add(System.IO.Path.GetTempPath()); } catch { }
            try { bases.Add(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "tela-Studio")); } catch { }
            try { bases.Add(AppDomain.CurrentDomain.BaseDirectory); } catch { }
            try { bases.Add(Environment.CurrentDirectory); } catch { }
            foreach (string b in bases)
            {
                if (string.IsNullOrEmpty(b)) continue;
                try
                {
                    string d = System.IO.Path.Combine(b, tag);
                    Directory.CreateDirectory(d);
                    string probe = System.IO.Path.Combine(d, "probe.tmp");
                    File.WriteAllText(probe, "ok");
                    File.Delete(probe);   // 只删自测目录里的探针，不是用户文件
                    return d;
                }
                catch { }
            }
            return "";
        }

        static string FindToolForTest(string exeName, string candidate)
        {
            string p = ResolveTool("", exeName);
            if (p.Length > 0) return p;
            try { if (File.Exists(candidate)) return candidate; } catch { }
            return "";
        }

        static GalleryItem MakeItem(string path, string kind)
        {
            GalleryItem it = new GalleryItem();
            it.Path = path;
            it.Name = System.IO.Path.GetFileName(path);
            it.Kind = kind;
            try
            {
                FileInfo fi = new FileInfo(path);
                if (fi.Exists) { it.Bytes = fi.Length; it.Modified = fi.LastWriteTime; }
            }
            catch { }
            return it;
        }

        static void SelfTestScan(string root, Action<bool, string> ck)
        {
            string err;
            string d1 = System.IO.Path.Combine(root, "20261220");
            string d2 = System.IO.Path.Combine(root, "20261221");
            Directory.CreateDirectory(d1);
            Directory.CreateDirectory(d2);
            Directory.CreateDirectory(System.IO.Path.Combine(d2, "sub"));
            Directory.CreateDirectory(System.IO.Path.Combine(root, "notadate"));
            Directory.CreateDirectory(System.IO.Path.Combine(root, ".trash"));

            DateTime now = DateTime.Now;
            string fA = System.IO.Path.Combine(d1, "tela_ref2va_100000.mp4");
            string fB = System.IO.Path.Combine(d1, "tela_image_100500.png");
            string fC = System.IO.Path.Combine(d2, "tela_fl2va_101000.mp4");
            string fCn = System.IO.Path.Combine(d2, "中文 成品.png");  // 中文 + 空格文件名
            string fTop = System.IO.Path.Combine(root, "top.png");
            File.WriteAllBytes(fA, new byte[100]);
            File.WriteAllBytes(fB, new byte[200]);
            File.WriteAllBytes(fC, new byte[300]);
            File.WriteAllBytes(fCn, new byte[400]);
            File.WriteAllBytes(fTop, new byte[500]);
            File.SetLastWriteTime(fA, now.AddMinutes(-40));
            File.SetLastWriteTime(fB, now.AddMinutes(-35));
            File.SetLastWriteTime(fC, now.AddMinutes(-30));
            File.SetLastWriteTime(fCn, now.AddMinutes(-25));
            File.SetLastWriteTime(fTop, now.AddMinutes(-20));

            // 不该出现在结果里的文件
            File.WriteAllBytes(System.IO.Path.Combine(d2, "wip.mp4.part"), new byte[10]);
            File.WriteAllBytes(System.IO.Path.Combine(d2, "wip2.tmp"), new byte[10]);
            File.WriteAllBytes(System.IO.Path.Combine(d2, ".hidden.mp4"), new byte[10]);
            string hiddenAttr = System.IO.Path.Combine(d2, "hidden_attr.png");
            File.WriteAllBytes(hiddenAttr, new byte[10]);
            File.SetAttributes(hiddenAttr, FileAttributes.Hidden);
            File.WriteAllBytes(System.IO.Path.Combine(d2, "notes.txt"), new byte[10]);
            File.WriteAllBytes(System.IO.Path.Combine(d2, "sub", "deep.mp4"), new byte[10]);
            File.WriteAllBytes(System.IO.Path.Combine(root, "notadate", "x.mp4"), new byte[10]);
            File.WriteAllBytes(System.IO.Path.Combine(root, ".trash", "old.mp4"), new byte[10]);
            File.WriteAllBytes(System.IO.Path.Combine(root, "wip3.mp4.part"), new byte[10]);

            List<GalleryItem> list = Scan(root, out err);
            ck(err.Length == 0, "扫描：不存在的错误应为空");
            ck(list.Count == 5, "扫描：只收成品（跳过 .part/.tmp/隐藏/非日期子目录/.trash/更深层），实际 " + list.Count + " 条");
            if (list.Count >= 5)
            {
                ck(list[0].Name == "top.png" && list[1].Name == "中文 成品.png"
                    && list[2].Name == "tela_fl2va_101000.mp4" && list[3].Name == "tela_image_100500.png"
                    && list[4].Name == "tela_ref2va_100000.mp4",
                    "扫描：按修改时间倒序（含中文/空格文件名）");
                ck(list[0].Kind == "image" && list[2].Kind == "video" && list[4].Kind == "video", "扫描：Kind 判定正确");
                ck(list[0].Bytes == 500 && list[0].Path.EndsWith("top.png"), "扫描：Bytes/Path 正确");
            }

            string e2;
            List<GalleryItem> none = Scan(System.IO.Path.Combine(root, "不存在的目录"), out e2);
            ck(none.Count == 0 && e2.Length > 0, "扫描：不存在的目录返回空列表 + 中文原因");
            none = Scan("", out e2);
            ck(none.Count == 0 && e2.Length > 0, "扫描：空路径返回空列表 + 中文原因");
        }

        static void SelfTestPng(string root, Action<bool, string> ck)
        {
            string err;
            string json = "{\"width\":832,\"height\":480,\"frames\":73,\"fps\":24,\"steps\":5,\"sampler\":\"piflow\",\"seed\":123456,\"cfg\":5,\"prompt\":\"一只猫\"}";
            string pOk = System.IO.Path.Combine(root, "meta_ok.png");
            File.WriteAllBytes(pOk, BuildTestPng(64, 48, json));
            GalleryItem it = MakeItem(pOk, "image");
            Dictionary<string, object> m = ReadMeta(it, "", out err);
            ck(m != null && err.Length == 0, "PNG：读到 tela tEXt 内嵌参数" + (m == null ? "（" + err + "）" : ""));
            ck(m != null && Num(m, "width") == 832 && Num(m, "height") == 480, "PNG：宽高正确");
            ck(m != null && Convert.ToString(m["sampler"]) == "piflow" && Num(m, "frames") == 73 && Num(m, "seed") == 123456,
                "PNG：采样器/帧数/种子正确");
            it.Meta = m;
            string desc = Describe(it);
            ck(desc.Contains("832×480") && desc.Contains("3.04 秒") && desc.Contains("73 帧")
                && desc.Contains("5 步") && desc.Contains("piflow") && desc.Contains("种子 123456"),
                "Describe：图片/视频摘要含尺寸/时长/帧数/步数/采样器/种子（实际：" + desc + "）");

            // 没有 tela 块的正常 PNG
            string pNone = System.IO.Path.Combine(root, "meta_none.png");
            File.WriteAllBytes(pNone, BuildTestPng(16, 16, null));
            m = ReadMeta(MakeItem(pNone, "image"), "", out err);
            ck(m == null && err.Contains("tela"), "PNG：没有 tela 块返回 null + 中文原因");

            // 坏 JSON
            string pBadJson = System.IO.Path.Combine(root, "meta_badjson.png");
            File.WriteAllBytes(pBadJson, BuildTestPng(16, 16, "{not json"));
            m = ReadMeta(MakeItem(pBadJson, "image"), "", out err);
            ck(m == null && err.Length > 0, "PNG：tela 块不是合法 JSON 返回 null + 原因");

            // 顶层不是对象
            string pArr = System.IO.Path.Combine(root, "meta_array.png");
            File.WriteAllBytes(pArr, BuildTestPng(16, 16, "[1,2,3]"));
            m = ReadMeta(MakeItem(pArr, "image"), "", out err);
            ck(m == null && err.Length > 0, "PNG：tela 参数是数组不算有效参数对象");

            // 根本不是 PNG
            string pJunk = System.IO.Path.Combine(root, "junk.png");
            File.WriteAllBytes(pJunk, Encoding.ASCII.GetBytes("this is not a png file"));
            m = ReadMeta(MakeItem(pJunk, "image"), "", out err);
            ck(m == null && err.Length > 0, "PNG：非 PNG 文件返回 null + 原因");

            // 被截断的 PNG 头
            string pShort = System.IO.Path.Combine(root, "short.png");
            File.WriteAllBytes(pShort, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
            m = ReadMeta(MakeItem(pShort, "image"), "", out err);
            ck(m == null && err.Length > 0, "PNG：文件太小返回 null + 原因");

            // 声明超大 chunk 长度的畸形 PNG（以前会导致分配/卡死）
            string pBomb = System.IO.Path.Combine(root, "bomb.png");
            MemoryStream bomb = new MemoryStream();
            bomb.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, 0, 8);
            bomb.Write(new byte[] { 0x7F, 0xFF, 0xFF, 0xFF }, 0, 4);
            byte[] tb = Encoding.ASCII.GetBytes("tEXt");
            bomb.Write(tb, 0, 4);
            bomb.Write(new byte[] { 1, 2, 3, 4 }, 0, 4);
            File.WriteAllBytes(pBomb, bomb.ToArray());
            m = ReadMeta(MakeItem(pBomb, "image"), "", out err);
            ck(m == null && err.Length > 0, "PNG：超大 chunk 长度判损坏、不崩溃");

            // 非 PNG 图片
            string pJpg = System.IO.Path.Combine(root, "no_meta.jpg");
            File.WriteAllBytes(pJpg, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
            m = ReadMeta(MakeItem(pJpg, "image"), "", out err);
            ck(m == null && err.Length > 0, "图片：JPG 给出不支持的中文原因");
        }

        static void SelfTestTrashAndDescribe(string root, Action<bool, string> ck)
        {
            string err;
            string src = System.IO.Path.Combine(root, "trash_me.mp4");
            File.WriteAllBytes(src, new byte[] { 1, 2, 3, 4, 5 });
            GalleryItem it = MakeItem(src, "video");
            string dst = MoveToTrash(it, out err);
            ck(err.Length == 0 && dst.Length > 0 && dst.Contains(".trash")
                && !File.Exists(src) && File.Exists(dst) && new FileInfo(dst).Length == 5,
                "回收站：原文件消失、文件出现在 .trash 且内容不变");
            if (dst.Length > 0 && File.Exists(dst))
            {
                bool restored = false;
                try { File.Move(dst, src); restored = File.Exists(src); }
                catch { }
                ck(restored, "回收站：能从 .trash 移回原位（可恢复）");
            }

            // 同名冲突：绝不覆盖已有的回收站文件
            if (File.Exists(src))
            {
                // 每次先重建同名源文件再移走：第一份保留原名，后面两份在同一秒内也要拿到不同名字
                File.WriteAllBytes(src, new byte[] { 9, 9, 9, 9, 9, 9 });
                string dst2 = MoveToTrash(MakeItem(src, "video"), out err);
                File.WriteAllBytes(src, new byte[] { 8, 8, 8 });
                string dst3 = MoveToTrash(MakeItem(src, "video"), out err);
                File.WriteAllBytes(src, new byte[] { 7, 7 });
                string dst4 = MoveToTrash(MakeItem(src, "video"), out err);
                ck(err.Length == 0 && dst2.Length > 0 && dst3.Length > 0 && dst4.Length > 0
                    && dst2 != dst3 && dst3 != dst4 && dst2 != dst4
                    && File.Exists(dst2) && File.Exists(dst3) && File.Exists(dst4)
                    && new FileInfo(dst2).Length == 6 && new FileInfo(dst3).Length == 3 && new FileInfo(dst4).Length == 2,
                    "回收站：同名文件自动改名不覆盖");
            }

            string e2;
            string miss = MoveToTrash(MakeItem(System.IO.Path.Combine(root, "没有这个文件.mp4"), "video"), out e2);
            ck(miss.Length == 0 && e2.Length > 0, "回收站：文件不存在返回空串 + 原因");

            // Describe：各种缺口
            ck(Describe(null) == "", "Describe：null 返回空串");
            GalleryItem plain = new GalleryItem();
            plain.Kind = "video";
            plain.Bytes = 100;
            string d1 = Describe(plain);
            ck(d1.Contains("视频") && d1.Contains("100 B") && !d1.Contains("种子") && !d1.Contains("步"), "Describe：无 Meta 时只给基础信息");
            GalleryItem partial = new GalleryItem();
            partial.Kind = "image";
            partial.Bytes = 2048;
            partial.Meta = new Dictionary<string, object>();
            partial.Meta["width"] = 1024;
            partial.Meta["height"] = 768;
            string d2 = Describe(partial);
            ck(d2.Contains("1024×768") && d2.Contains("2 KB") && !d2.Contains("步") && !d2.Contains("种子")
                && !d2.Contains("帧"), "Describe：缺项省略不占位");
            GalleryItem framesOnly = new GalleryItem();
            framesOnly.Kind = "video";
            framesOnly.Meta = new Dictionary<string, object>();
            framesOnly.Meta["frames"] = 49;
            string d3 = Describe(framesOnly);
            ck(d3.Contains("49 帧") && d3.Contains("2.04 秒"), "Describe：只有帧数时按 24fps 推算时长");
        }

        static void SelfTestMedia(string root, Action<bool, string> ck, string ffmpeg, string ffprobe)
        {
            string err;
            if (ffmpeg.Length == 0)
            {
                ck(true, "[跳过] 没找到 ffmpeg：缩略图与 MP4 元数据自测未跑");
                return;
            }
            string cache = System.IO.Path.Combine(root, "cache 缓存");

            // 图片缩略图
            string png = System.IO.Path.Combine(root, "thumb_src.png");
            File.WriteAllBytes(png, BuildTestPng(64, 48, "{\"width\":64,\"height\":48}"));
            GalleryItem img = MakeItem(png, "image");
            string th = MakeThumb(img, ffmpeg, cache, out err);
            ck(err.Length == 0 && th.Length > 0 && File.Exists(th) && new FileInfo(th).Length > 0,
                "缩略图：PNG 生成成功" + (th.Length == 0 ? "（" + err + "）" : ""));
            ck(th.Length > 0 && th.StartsWith(cache, StringComparison.OrdinalIgnoreCase)
                && System.IO.Path.GetFileName(th).Length == 44 && th.EndsWith(".jpg"),
                "缩略图：文件名用路径哈希且落在缓存目录");

            // 缓存命中：不再依赖 ffmpeg 也能返回同一路径
            string err2;
            string th2 = MakeThumb(img, "", cache, out err2);
            ck(th2 == th && th2.Length > 0 && err2.Length == 0, "缩略图：二次调用命中缓存（不必再启动 ffmpeg）");

            // 坏成品：必须快速失败、不卡住
            string bad = System.IO.Path.Combine(root, "坏文件.mp4");
            File.WriteAllBytes(bad, Encoding.ASCII.GetBytes("this is not a video file"));
            GalleryItem badItem = MakeItem(bad, "video");
            DateTime t0 = DateTime.Now;
            string badTh = MakeThumb(badItem, ffmpeg, cache, out err);
            double sec = (DateTime.Now - t0).TotalSeconds;
            ck(badTh.Length == 0 && err.Length > 0 && sec < 15, "缩略图：损坏文件返回空串 + 原因且不卡住（耗时 " + sec.ToString("0.0") + " 秒）");

            // 用 ffmpeg 现造带 comment 元数据的 MP4（放在中文+空格路径里，顺便验证参数引号）
            string mJson = "{\"width\":1280,\"height\":720,\"frames\":49,\"fps\":24,\"steps\":8,\"sampler\":\"euler\",\"seed\":42,\"duration\":2.5}";
            string mp4Dir = System.IO.Path.Combine(root, "中文 目录", "20261222");
            Directory.CreateDirectory(mp4Dir);
            string mp4 = System.IO.Path.Combine(mp4Dir, "测试 视频 01.mp4");
            string outp;
            string args = "-hide_banner -loglevel error -y -f lavfi -i testsrc=size=160x120:rate=24:duration=1"
                + " -c:v mpeg4 -q:v 6 -pix_fmt yuv420p -metadata comment=" + Q(mJson) + " " + Q(mp4);
            int code = RunTool(ffmpeg, args, ProcessTimeoutMs, out outp);
            ck(code == 0 && File.Exists(mp4), "造测试 MP4（中文/空格路径 + comment 元数据）" + (code != 0 ? "：" + FirstLine(outp) : ""));
            if (code != 0 || !File.Exists(mp4)) return;

            if (ffprobe.Length == 0)
            {
                ck(true, "[跳过] 没找到 ffprobe：MP4 元数据自测未跑");
                return;
            }
            GalleryItem vi = MakeItem(mp4, "video");
            Dictionary<string, object> mm = ReadMeta(vi, ffprobe, out err);
            ck(mm != null && err.Length == 0, "MP4：ffprobe 读到 comment 内嵌参数" + (mm == null ? "（" + err + "）" : ""));
            ck(mm != null && Num(mm, "width") == 1280 && Num(mm, "height") == 720
                && Num(mm, "steps") == 8 && Convert.ToString(mm["sampler"]) == "euler" && Num(mm, "seed") == 42,
                "MP4：宽高/步数/采样器/种子正确");
            vi.Meta = mm;
            string vd = Describe(vi);
            ck(vd.Contains("1280×720") && vd.Contains("2.5 秒") && vd.Contains("49 帧")
                && vd.Contains("8 步") && vd.Contains("euler") && vd.Contains("种子 42"),
                "Describe：视频摘要正确（实际：" + vd + "）");

            string err3;
            string vth = MakeThumb(vi, ffmpeg, cache, out err3);
            ck(err3.Length == 0 && vth.Length > 0 && File.Exists(vth) && new FileInfo(vth).Length > 0,
                "缩略图：中文/空格路径的 MP4 抽帧成功" + (vth.Length == 0 ? "（" + err3 + "）" : ""));

            // 没有 comment 的 MP4
            string mp4b = System.IO.Path.Combine(mp4Dir, "没有元数据.mp4");
            args = "-hide_banner -loglevel error -y -f lavfi -i testsrc=size=160x120:rate=24:duration=1"
                + " -c:v mpeg4 -q:v 6 -pix_fmt yuv420p " + Q(mp4b);
            RunTool(ffmpeg, args, ProcessTimeoutMs, out outp);
            Dictionary<string, object> mb = ReadMeta(MakeItem(mp4b, "video"), ffprobe, out err);
            ck(mb == null && err.Contains("comment"), "MP4：没有 comment 返回 null + 原因");

            // 损坏的 .mp4：ffprobe 应该失败但不崩
            Dictionary<string, object> mbad = ReadMeta(badItem, ffprobe, out err);
            ck(mbad == null && err.Length > 0, "MP4：损坏文件读取返回 null + 原因");
        }

        static void SelfTestBadInputs(string root, Action<bool, string> ck)
        {
            string e;
            ck(Scan(null, out e).Count == 0 && e.Length > 0, "畸形输入：Scan(null) 不抛异常");
            ck(ReadMeta(null, "", out e) == null && e.Length > 0, "畸形输入：ReadMeta(null) 不抛异常");
            ck(MakeThumb(null, "", "", out e) == "" && e.Length > 0, "畸形输入：MakeThumb(null) 不抛异常");
            ck(MoveToTrash(null, out e) == "" && e.Length > 0, "畸形输入：MoveToTrash(null) 不抛异常");
            GalleryItem empty = new GalleryItem();
            ck(ReadMeta(empty, "", out e) == null && e.Length > 0, "畸形输入：空 Path 的条目返回 null + 原因");
            ck(MakeThumb(empty, "", "", out e) == "" && e.Length > 0, "畸形输入：空 Path 的条目生成缩略图返回空串");
            ck(MoveToTrash(empty, out e) == "" && e.Length > 0, "畸形输入：空 Path 的条目移到回收站返回空串");
            ck(Describe(null) == "", "畸形输入：Describe(null) 返回空串");
        }

        // ---- 自测用的最小 PNG 生成器（只给 SelfTest 用，正常运行路径不会走到） ----

        /// <summary>拼一个合法的 24 位 RGB PNG；telaJson 非 null 时带一个关键字为 tela 的 tEXt 块。</summary>
        static byte[] BuildTestPng(int w, int h, string telaJson)
        {
            MemoryStream ms = new MemoryStream();
            byte[] sig = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            ms.Write(sig, 0, sig.Length);

            byte[] ihdr = new byte[13];
            WriteBe(ihdr, 0, w);
            WriteBe(ihdr, 4, h);
            ihdr[8] = 8;   // 位深
            ihdr[9] = 2;   // 颜色类型：真彩色 RGB
            ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
            WritePngChunk(ms, "IHDR", ihdr);

            if (telaJson != null)
            {
                byte[] kw = Encoding.ASCII.GetBytes("tela");
                byte[] txt = Encoding.UTF8.GetBytes(telaJson);
                byte[] td = new byte[kw.Length + 1 + txt.Length];
                Buffer.BlockCopy(kw, 0, td, 0, kw.Length);
                td[kw.Length] = 0;
                Buffer.BlockCopy(txt, 0, td, kw.Length + 1, txt.Length);
                WritePngChunk(ms, "tEXt", td);
            }

            // 每行：1 字节滤波类型 0 + w 个 RGB 像素（简单的彩色渐变，ffmpeg 解码得了就行）
            byte[] raw = new byte[h * (1 + w * 3)];
            int p = 0;
            for (int y = 0; y < h; y++)
            {
                raw[p++] = 0;
                for (int x = 0; x < w; x++)
                {
                    raw[p++] = (byte)(w > 1 ? x * 255 / (w - 1) : 128);
                    raw[p++] = (byte)(h > 1 ? y * 255 / (h - 1) : 128);
                    raw[p++] = (byte)((x + y) % 256);
                }
            }
            WritePngChunk(ms, "IDAT", ZlibCompress(raw));
            WritePngChunk(ms, "IEND", new byte[0]);
            return ms.ToArray();
        }

        static void WritePngChunk(Stream s, string type, byte[] data)
        {
            byte[] len = new byte[4];
            WriteBe(len, 0, data.Length);
            s.Write(len, 0, 4);
            byte[] tb = Encoding.ASCII.GetBytes(type);
            s.Write(tb, 0, 4);
            s.Write(data, 0, data.Length);
            uint crc = 0xFFFFFFFFu;
            crc = Crc32Update(crc, tb);
            crc = Crc32Update(crc, data);
            crc ^= 0xFFFFFFFFu;
            byte[] cb = new byte[4];
            WriteBe(cb, 0, unchecked((int)crc));
            s.Write(cb, 0, 4);
        }

        static void WriteBe(byte[] buf, int offset, int v)
        {
            buf[offset] = (byte)(v >> 24);
            buf[offset + 1] = (byte)(v >> 16);
            buf[offset + 2] = (byte)(v >> 8);
            buf[offset + 3] = (byte)v;
        }

        static byte[] ZlibCompress(byte[] data)
        {
            MemoryStream outMs = new MemoryStream();
            outMs.WriteByte(0x78);  // zlib 头：默认压缩
            outMs.WriteByte(0x9C);
            using (DeflateStream ds = new DeflateStream(outMs, CompressionMode.Compress, true))
                ds.Write(data, 0, data.Length);
            uint ad = Adler32(data);
            outMs.WriteByte((byte)(ad >> 24));
            outMs.WriteByte((byte)(ad >> 16));
            outMs.WriteByte((byte)(ad >> 8));
            outMs.WriteByte((byte)ad);
            return outMs.ToArray();
        }

        static uint Adler32(byte[] data)
        {
            uint a = 1, b = 0;
            for (int i = 0; i < data.Length; i++)
            {
                a = (a + data[i]) % 65521;
                b = (b + a) % 65521;
            }
            return (b << 16) | a;
        }

        static uint Crc32Update(uint crc, byte[] buf)
        {
            for (int i = 0; i < buf.Length; i++)
            {
                crc ^= buf[i];
                for (int k = 0; k < 8; k++)
                    crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
            return crc;
        }
    }
}
