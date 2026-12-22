// AssetLibrary.cs - 素材库纯逻辑层
// 导入时把参考图/视频/音频复制到 data\assets，按文件内容 SHA-256 去重；
// 文件名用「hash 前 16 位 + ASCII 名称」，中文名保存在 index.json 里只用于显示。
// 删除只移动到 data\assets\.trash，可恢复；只有「永久删除」才真的删文件。
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace TelaStudio
{
    public class AssetItem
    {
        public string Id = "";
        public string Name = "";
        public string Path = "";
        public string Kind = "";        // image / video / audio / other
        public long Bytes;
        public string Sha256 = "";
        public string Created = "";
        public bool Trashed;
        public string TrashedAt = "";
        public string SourcePath = "";   // 导入来源路径；用于在素材库里认出来自 output 的同一份文件
        [ScriptIgnore] public bool IsOutput;   // 只在界面层临时标记：这一条是 output 里的项目输出
    }

    public static class AssetLibrary
    {
        public const string IndexName = "index.json";
        public const string TrashName = ".trash";

        static readonly string[] ImageExts = new string[] { ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif" };
        static readonly string[] VideoExts = new string[] { ".mp4", ".webm", ".mov", ".mkv", ".avi", ".m4v" };
        static readonly string[] AudioExts = new string[] { ".wav", ".mp3", ".m4a", ".flac", ".ogg", ".aac" };

        public static string DefaultRoot
        {
            get { return Path.Combine(AppInfo.DataDir, "assets"); }
        }

        public static string KindOf(string path)
        {
            string ext = "";
            try { ext = (Path.GetExtension(path) ?? "").ToLowerInvariant(); } catch { }
            for (int i = 0; i < ImageExts.Length; i++) if (ext == ImageExts[i]) return "image";
            for (int i = 0; i < VideoExts.Length; i++) if (ext == VideoExts[i]) return "video";
            for (int i = 0; i < AudioExts.Length; i++) if (ext == AudioExts[i]) return "audio";
            return "other";
        }

        public static string IndexPath(string root)
        {
            return Path.Combine(Path.GetFullPath(root), IndexName);
        }

        public static string TrashDir(string root)
        {
            return Path.Combine(Path.GetFullPath(root), TrashName);
        }

        static JavaScriptSerializer NewJson()
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = 16 * 1024 * 1024;
            return js;
        }

        public static List<AssetItem> Load(string root, out string err)
        {
            err = "";
            List<AssetItem> list = new List<AssetItem>();
            try
            {
                if (string.IsNullOrEmpty(root)) { err = "素材库目录为空"; return list; }
                string idx = IndexPath(root);
                if (!File.Exists(idx)) return list;
                string text = File.ReadAllText(idx, Encoding.UTF8);
                if (text.Length == 0) return list;
                List<AssetItem> arr = NewJson().Deserialize<List<AssetItem>>(text);
                if (arr == null) return list;
                foreach (AssetItem it in arr)
                {
                    if (it == null) continue;
                    if (string.IsNullOrEmpty(it.Id)) it.Id = Guid.NewGuid().ToString("N");
                    if (it.Name == null) it.Name = "";
                    if (it.Path == null) it.Path = "";
                    if (it.Kind == null || it.Kind.Length == 0) it.Kind = KindOf(it.Path);
                    if (it.Sha256 == null) it.Sha256 = "";
                    if (it.Created == null) it.Created = "";
                    if (it.TrashedAt == null) it.TrashedAt = "";
                    if (it.SourcePath == null) it.SourcePath = "";
                    it.IsOutput = false;
                    list.Add(it);
                }
            }
            catch (Exception ex)
            {
                err = "读取素材库索引失败：" + ex.Message;
            }
            return list;
        }

        public static bool Save(string root, List<AssetItem> items, out string err)
        {
            err = "";
            try
            {
                if (string.IsNullOrEmpty(root)) { err = "素材库目录为空"; return false; }
                Directory.CreateDirectory(root);
                string idx = IndexPath(root);
                string json = NewJson().Serialize(items ?? new List<AssetItem>());
                string tmp = idx + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                try
                {
                    if (File.Exists(idx)) File.Replace(tmp, idx, null);
                    else File.Move(tmp, idx);
                }
                catch
                {
                    File.Copy(tmp, idx, true);
                    try { File.Delete(tmp); } catch { }
                }
                return true;
            }
            catch (Exception ex)
            {
                err = ex.Message;
                return false;
            }
        }

        public static string Sha256File(string path)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder(h.Length * 2);
                foreach (byte x in h) sb.Append(x.ToString("x2"));
                return sb.ToString();
            }
        }

        static string SafeAscii(string name)
        {
            if (string.IsNullOrEmpty(name)) return "asset";
            StringBuilder sb = new StringBuilder();
            foreach (char c in name)
            {
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
                    || c == '_' || c == '-')
                    sb.Append(c);
                else if (c == ' ' || c == '.' || c == '(' || c == ')' || c == '[' || c == ']')
                    sb.Append('_');
            }
            string s = sb.ToString().Trim('_');
            if (s.Length == 0) s = "asset";
            if (s.Length > 48) s = s.Substring(0, 48);
            return s;
        }

        static string UniquePath(string desired, HashSet<string> taken)
        {
            if (!File.Exists(desired) && !taken.Contains(desired)) return desired;
            string dir = Path.GetDirectoryName(desired);
            string stem = Path.GetFileNameWithoutExtension(desired);
            string ext = Path.GetExtension(desired);
            for (int i = 2; i < 10000; i++)
            {
                string p = Path.Combine(dir, stem + "_" + i + ext);
                if (!File.Exists(p) && !taken.Contains(p)) return p;
            }
            return desired;
        }

        /// <summary>把一个外部文件导入素材库；同内容（SHA-256 相同）直接复用已有的条目。</summary>
        public static AssetItem Import(string root, string source, out string err)
        {
            err = "";
            try
            {
                if (string.IsNullOrEmpty(root)) { err = "素材库目录为空"; return null; }
                if (string.IsNullOrEmpty(source) || !File.Exists(source)) { err = "文件不存在：" + source; return null; }
                string rootFull = Path.GetFullPath(root);
                Directory.CreateDirectory(rootFull);
                string srcFull = Path.GetFullPath(source);
                List<AssetItem> items = Load(rootFull, out err);
                string sha = Sha256File(srcFull);
                // 1) 同内容已存在且文件还在：直接用那一份
                foreach (AssetItem it in items)
                {
                    if (it.Trashed) continue;
                    if (!string.Equals(it.Sha256, sha, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.IsNullOrEmpty(it.Path) && File.Exists(it.Path))
                    {
                        // 同内容已在素材库：如果之前没记来源，把这次来源补上，避免 output 扫描时重复显示
                        if (string.IsNullOrEmpty(it.SourcePath))
                        {
                            it.SourcePath = srcFull;
                            Save(rootFull, items, out err);
                        }
                        return it;
                    }
                }
                // 2) 源文件本来就在素材库目录里（例如历史复用或用户手动放入）
                bool inside = srcFull.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                if (inside)
                {
                    foreach (AssetItem it in items)
                        if (string.Equals(Path.GetFullPath(it.Path), srcFull, StringComparison.OrdinalIgnoreCase)) return it;
                    AssetItem own = new AssetItem();
                    own.Id = Guid.NewGuid().ToString("N");
                    own.Name = Path.GetFileName(srcFull);
                    own.Path = srcFull;
                    own.Kind = KindOf(srcFull);
                    own.Bytes = new FileInfo(srcFull).Length;
                    own.Sha256 = sha;
                    own.Created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                    own.SourcePath = srcFull;
                    items.Add(own);
                    Save(rootFull, items, out err);
                    return own;
                }
                // 3) 复制进素材库（文件名只用 ASCII，tela 不认中文路径时也不怕）
                string ext = (Path.GetExtension(srcFull) ?? "").ToLowerInvariant();
                string targetDir = Path.Combine(rootFull, "files");
                Directory.CreateDirectory(targetDir);
                string ascii = SafeAscii(Path.GetFileNameWithoutExtension(srcFull));
                string target = Path.Combine(targetDir, sha.Substring(0, 16) + "_" + ascii + ext);
                if (!File.Exists(target)) File.Copy(srcFull, target, false);
                AssetItem item = new AssetItem();
                item.Id = Guid.NewGuid().ToString("N");
                item.Name = Path.GetFileName(srcFull);
                item.Path = target;
                item.Kind = KindOf(srcFull);
                item.Bytes = new FileInfo(target).Length;
                item.Sha256 = sha;
                item.Created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                item.SourcePath = srcFull;
                items.Add(item);
                Save(rootFull, items, out err);
                return item;
            }
            catch (Exception ex)
            {
                err = "导入素材失败：" + ex.Message;
                return null;
            }
        }

        static AssetItem Find(List<AssetItem> items, string id)
        {
            foreach (AssetItem it in items)
                if (string.Equals(it.Id, id, StringComparison.OrdinalIgnoreCase)) return it;
            return null;
        }

        public static bool MoveToTrash(string root, string id, out string err)
        {
            err = "";
            try
            {
                string rootFull = Path.GetFullPath(root);
                List<AssetItem> items = Load(rootFull, out err);
                AssetItem it = Find(items, id);
                if (it == null) { err = "素材记录不存在"; return false; }
                if (it.Trashed) return true;
                if (!string.IsNullOrEmpty(it.Path) && File.Exists(it.Path))
                {
                    string trash = TrashDir(rootFull);
                    Directory.CreateDirectory(trash);
                    string dst = Path.Combine(trash, Path.GetFileName(it.Path));
                    dst = UniquePath(dst, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                    File.Move(it.Path, dst);
                    it.Path = dst;
                }
                it.Trashed = true;
                it.TrashedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                return Save(rootFull, items, out err);
            }
            catch (Exception ex) { err = "移入回收站失败：" + ex.Message; return false; }
        }

        public static bool Restore(string root, string id, out string err)
        {
            err = "";
            try
            {
                string rootFull = Path.GetFullPath(root);
                List<AssetItem> items = Load(rootFull, out err);
                AssetItem it = Find(items, id);
                if (it == null) { err = "素材记录不存在"; return false; }
                if (!it.Trashed) return true;
                if (!string.IsNullOrEmpty(it.Path) && File.Exists(it.Path))
                {
                    string files = Path.Combine(rootFull, "files");
                    Directory.CreateDirectory(files);
                    string dst = Path.Combine(files, Path.GetFileName(it.Path));
                    dst = UniquePath(dst, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                    File.Move(it.Path, dst);
                    it.Path = dst;
                }
                it.Trashed = false;
                it.TrashedAt = "";
                return Save(rootFull, items, out err);
            }
            catch (Exception ex) { err = "恢复素材失败：" + ex.Message; return false; }
        }

        public static bool DeleteForever(string root, string id, out string err)
        {
            err = "";
            try
            {
                string rootFull = Path.GetFullPath(root);
                List<AssetItem> items = Load(rootFull, out err);
                AssetItem it = Find(items, id);
                if (it == null) { err = "素材记录不存在"; return false; }
                if (!it.Trashed) { err = "先移到回收站，再永久删除"; return false; }
                if (!string.IsNullOrEmpty(it.Path) && File.Exists(it.Path)) File.Delete(it.Path);
                items.Remove(it);
                return Save(rootFull, items, out err);
            }
            catch (Exception ex) { err = "永久删除素材失败：" + ex.Message; return false; }
        }

        // ---- 自检（临时目录，不碰真实素材库） ----
        public static int SelfTest(Action<bool, string> check)
        {
            int fail = 0;
            Action<bool, string> ck = delegate(bool ok, string name)
            {
                if (!ok) fail++;
                if (check != null) check(ok, "AssetLibrary：" + name);
            };
            string root = Path.Combine(Path.GetTempPath(), "tela_asset_selftest_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(root);
                string srcDir = Path.Combine(root, "_src");
                Directory.CreateDirectory(srcDir);
                string a = Path.Combine(srcDir, "测试 图.png");
                File.WriteAllBytes(a, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
                string lib = Path.Combine(root, "lib");
                string e;
                AssetItem i1 = Import(lib, a, out e);
                ck(i1 != null && e.Length == 0, "导入图片成功");
                ck(i1 != null && File.Exists(i1.Path), "导入后文件在素材库");
                ck(i1 != null && i1.Kind == "image", "按扩展名识别 image");
                ck(i1 != null && string.Equals(i1.SourcePath, Path.GetFullPath(a), StringComparison.OrdinalIgnoreCase), "导入时记录来源路径（output 去重用）");
                AssetItem i2 = Import(lib, a, out e);
                ck(i2 != null && i1 != null && i2.Id == i1.Id, "同内容重复导入复用同一条目（去重）");
                ck(Load(lib, out e).Count == 1, "索引只有一条");
                ck(MoveToTrash(lib, i1.Id, out e), "移入回收站成功");
                List<AssetItem> tr = Load(lib, out e);
                ck(tr.Count == 1 && tr[0].Trashed, "回收站标记正确");
                ck(File.Exists(tr[0].Path), "回收站文件还在");
                ck(Restore(lib, i1.Id, out e), "恢复成功");
                ck(!Load(lib, out e)[0].Trashed, "恢复后不在回收站");
                ck(MoveToTrash(lib, i1.Id, out e) && DeleteForever(lib, i1.Id, out e), "永久删除成功");
                ck(Load(lib, out e).Count == 0, "永久删除后索引为空");
                Directory.CreateDirectory(lib);
                File.WriteAllText(IndexPath(lib), "{bad json", new UTF8Encoding(false));
                ck(Load(lib, out e).Count == 0 && e.Length > 0, "坏索引不抛异常且有原因");
                ck(Import(lib, Path.Combine(srcDir, "no-such.png"), out e) == null && e.Length > 0, "导入不存在文件有原因");
                ck(!MoveToTrash(lib, "no-such-id", out e), "操作不存在条目失败");
            }
            catch (Exception ex)
            {
                ck(false, "抛异常：" + ex.Message);
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
            return fail;
        }
    }
}
