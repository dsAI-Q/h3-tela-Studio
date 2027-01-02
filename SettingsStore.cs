// SettingsStore.cs - tela-Studio 的本机设置（模型路径 / LoRA / 编码器 / MCP 等）
// 文件在 data\settings.json，UTF-8；结构就是普通 string -> object 字典。
// 读取时任何字段缺失都按默认值走；写出时先写临时文件再替换，替换失败退回复制覆盖。
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace TelaStudio
{
    public static class SettingsStore
    {
        public static string DefaultPath
        {
            get { return Path.Combine(AppInfo.DataDir, "settings.json"); }
        }

        public static string LastLoadError = "";      // 上次 Load 失败的原因（给界面打日志用）
        public static string LastBadFileBackup = "";   // 解析失败时旧文件被挪到哪

        public static Dictionary<string, object> Load(string path)
        {
            Dictionary<string, object> empty = new Dictionary<string, object>(StringComparer.Ordinal);
            LastLoadError = ""; LastBadFileBackup = "";
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return empty;
                string text = File.ReadAllText(path, Encoding.UTF8);
                if (text.Length == 0) return empty;
                JavaScriptSerializer js = new JavaScriptSerializer();
                js.MaxJsonLength = 16 * 1024 * 1024;
                Dictionary<string, object> d = js.DeserializeObject(text) as Dictionary<string, object>;
                return d ?? empty;
            }
            catch (Exception ex)
            {
                LastLoadError = ex.Message;
                // 解析失败的文件先留一份：否则下一次保存会把用户原来的设置直接覆盖掉
                try
                {
                    if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    {
                        string bak = path + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                        File.Move(path, bak);
                        LastBadFileBackup = bak;
                    }
                }
                catch { }
                return empty;
            }
        }

        public static bool Save(string path, IDictionary<string, object> data, out string err)
        {
            err = "";
            try
            {
                if (string.IsNullOrEmpty(path)) { err = "设置文件路径为空"; return false; }
                JavaScriptSerializer js = new JavaScriptSerializer();
                js.MaxJsonLength = 16 * 1024 * 1024;
                string json = js.Serialize(data ?? new Dictionary<string, object>());
                string dir = Path.GetDirectoryName(Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                try
                {
                    if (File.Exists(path)) File.Replace(tmp, path, null);
                    else File.Move(tmp, path);
                }
                catch
                {
                    // 受限环境/部分文件系统上 Replace 会失败：退回复制覆盖，保留旧文件先
                    if (File.Exists(path))
                    {
                        try { File.Copy(tmp, path, true); File.Delete(tmp); }
                        catch { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } throw; }
                    }
                    else
                    {
                        try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                        throw;
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                err = ex.Message;
                return false;
            }
        }
    }
}
