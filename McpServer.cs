// McpServer.cs - 把本机 tela 引擎的出片能力以 MCP（JSON-RPC 2.0 over HTTP）安全暴露给其他 agent
// 为什么单独成文件：只依赖 BCL（System / System.Core / System.Web.Extensions），不引用 MainForm 等
// GUI 类型，便于单独编译、自检，也避免和界面改动互相牵连。
// 安全边界：只绑 127.0.0.1；强制 token（常量时间比较）；Host 白名单 + 拒绝 Origin；
// 请求体上限 64 MB；工具白名单 + 严格参数校验；不暴露设置、密钥、更新器、模型下载/删除、命令行。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace TelaStudio
{
    /// <summary>
    /// 本机 MCP 服务：监听 http://127.0.0.1:{port}/mcp/，对外提供 tela 出片白名单工具。
    /// 只做 JSON-RPC 2.0 的 initialize / tools/list / tools/call / ping，其余方法一律报错。
    /// </summary>
    public class McpServer
    {
        /// <summary>MCP serverInfo.name。</summary>
        public const string ServerName = "tela-studio";
        /// <summary>MCP serverInfo.version（与 GUI 版本解耦，避免单独编译时依赖 AppInfo）。</summary>
        public const string ServerVersion = "1.0.0";
        /// <summary>请求体硬上限：64 MB。</summary>
        public const int MaxBodyBytes = 64 * 1024 * 1024;
        /// <summary>单次请求最多的参考文件数量。</summary>
        public const int MaxRefs = 16;

        const int FixedTokenBytes = 512;          // 常量时间比较固定扫描的字节数
        const int MaxEngineTextChars = 96 * 1024 * 1024;
        const string DefaultProtocolVersion = "2025-06-18";

        readonly int _port;
        readonly string _token;
        readonly Uri _engineBase;
        readonly string _outputDir;
        readonly List<string> _refRoots = new List<string>();
        readonly object _stateLock = new object();
        readonly object _outputLock = new object();

        HttpListener _listener;
        Thread _acceptThread;
        volatile bool _running;
        volatile string _lastError = "";

        /// <summary>运行日志（启动/停止/请求拒绝/工具错误）。不记录 token 与提示词正文。</summary>
        public event Action<string> Log;

        /// <summary>监听端口。</summary>
        public int Port { get { return _port; } }

        /// <summary>实际监听的地址（只绑本机回环）。</summary>
        public string ListenUrl
        {
            get { return "http://127.0.0.1:" + _port.ToString(CultureInfo.InvariantCulture) + "/mcp/"; }
        }

        /// <summary>服务是否正在监听。</summary>
        public bool IsRunning
        {
            get
            {
                HttpListener l = _listener;
                if (!_running || l == null) return false;
                try { return l.IsListening; } catch { return false; }
            }
        }

        /// <summary>最近一次服务级错误（启动失败 / 监听循环异常）；空串表示没有。</summary>
        public string LastError { get { return _lastError ?? ""; } }

        /// <summary>
        /// 构造 MCP 服务（不启动监听）。
        /// </summary>
        /// <param name="port">回环监听端口（1..65535）。</param>
        /// <param name="token">访问令牌；为空、含空白/控制字符或非 ASCII 时拒绝构造。</param>
        /// <param name="engineBaseUrl">本机 tela 引擎地址，只允许 127.0.0.1 / localhost / ::1 的 http(s) 地址。</param>
        /// <param name="outputDir">落盘目录（图片/视频都写到这里，不覆盖已有文件）。</param>
        /// <param name="allowedRefRoots">允许 refs 引用的本地目录白名单；为空表示禁止所有本地 refs。</param>
        public McpServer(int port, string token, string engineBaseUrl, string outputDir, IList<string> allowedRefRoots)
        {
            if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException("port", "端口必须在 1..65535");
            if (string.IsNullOrEmpty(token)) throw new ArgumentException("token 不能为空：没有 token 的 MCP 端口等于把引擎敞开", "token");
            if (token.Length > FixedTokenBytes) throw new ArgumentException("token 过长（最多 " + FixedTokenBytes + " 字节）", "token");
            for (int i = 0; i < token.Length; i++)
            {
                char c = token[i];
                // 只接受可见 ASCII：保证 UTF-8 字节数=字符数，常量时间比较的固定长度才可靠
                if (c < 0x21 || c > 0x7E)
                    throw new ArgumentException("token 只能包含可见 ASCII 字符（不含空白/控制字符）", "token");
            }
            if (string.IsNullOrWhiteSpace(engineBaseUrl)) throw new ArgumentException("engineBaseUrl 不能为空", "engineBaseUrl");
            Uri u;
            if (!Uri.TryCreate(engineBaseUrl.Trim(), UriKind.Absolute, out u)
                || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
                throw new ArgumentException("engineBaseUrl 必须是 http(s) 绝对地址", "engineBaseUrl");
            if (!IsLoopbackHost(u.Host))
                throw new ArgumentException("engineBaseUrl 只允许本机回环地址（127.0.0.1 / localhost / ::1）", "engineBaseUrl");
            if (!string.IsNullOrEmpty(u.UserInfo))
                throw new ArgumentException("engineBaseUrl 不能带用户名密码", "engineBaseUrl");
            if (string.IsNullOrWhiteSpace(outputDir)) throw new ArgumentException("outputDir 不能为空", "outputDir");
            string outFull;
            try { outFull = Path.GetFullPath(outputDir.Trim()); }
            catch (Exception ex) { throw new ArgumentException("outputDir 路径非法：" + ex.Message, "outputDir", ex); }
            if (File.Exists(outFull)) throw new ArgumentException("outputDir 是文件而不是目录", "outputDir");

            _port = port;
            _token = token;
            _engineBase = new Uri(u.GetLeftPart(UriPartial.Authority));
            _outputDir = outFull;

            if (allowedRefRoots != null)
            {
                for (int i = 0; i < allowedRefRoots.Count; i++)
                {
                    string root = allowedRefRoots[i];
                    if (string.IsNullOrWhiteSpace(root)) continue;
                    string raw = root.Trim();
                    if (!Path.IsPathRooted(raw))
                        throw new ArgumentException("allowedRefRoots 里的目录必须是绝对路径：" + raw, "allowedRefRoots");
                    string full;
                    try { full = Path.GetFullPath(raw); }
                    catch (Exception ex)
                    {
                        throw new ArgumentException("allowedRefRoots 路径非法：" + raw + "（" + ex.Message + "）", "allowedRefRoots", ex);
                    }
                    if (File.Exists(full))
                        throw new ArgumentException("allowedRefRoots 里只能是目录，不能是文件：" + raw, "allowedRefRoots");
                    string norm = full.TrimEnd('\\', '/');
                    if (norm.Length == 0) continue;
                    bool dup = false;
                    for (int j = 0; j < _refRoots.Count; j++)
                    {
                        if (string.Equals(_refRoots[j], norm, StringComparison.OrdinalIgnoreCase)) { dup = true; break; }
                    }
                    if (!dup) _refRoots.Add(norm);
                }
            }
        }

        // ---------------- 启动 / 停止 ----------------

        /// <summary>
        /// 启动回环监听。已启动时重复调用无副作用；失败时写入 LastError 并抛出 InvalidOperationException。
        /// 为什么抛异常：调用方（GUI）必须知道端口没起来，不能静默继续显示“已开启”。
        /// </summary>
        public void Start()
        {
            lock (_stateLock)
            {
                if (_running) return;
                _lastError = "";
                HttpListener l = null;
                try
                {
                    l = new HttpListener();
                    // 只绑 127.0.0.1：http.sys 的 /mcp/ 前缀同时能接住 /mcp 与 /mcp/ 两种路径
                    l.Prefixes.Add("http://127.0.0.1:" + _port.ToString(CultureInfo.InvariantCulture) + "/mcp/");
                    l.Start();
                    _listener = l;
                    _running = true;
                    _acceptThread = new Thread(AcceptLoop);
                    _acceptThread.IsBackground = true;
                    _acceptThread.Name = "TelaMcpServer";
                    _acceptThread.Start();
                    LogLine("已启动，监听 " + ListenUrl);
                }
                catch (Exception ex)
                {
                    _running = false;
                    _listener = null;
                    _acceptThread = null;
                    try { if (l != null) l.Close(); } catch { }
                    string msg;
                    if (ex is PlatformNotSupportedException)
                        msg = "当前进程无法使用 HttpListener（HTTP.sys 不可用）：" + ex.Message;
                    else if (ex is HttpListenerException && ((HttpListenerException)ex).ErrorCode == 5)
                        msg = "绑定失败（拒绝访问）：端口可能被占用，或当前受限进程无权限使用 HTTP.sys";
                    else
                        msg = ex.Message;
                    _lastError = msg;
                    LogLine("启动失败：" + msg);
                    throw new InvalidOperationException("MCP 服务启动失败：" + msg, ex);
                }
            }
        }

        /// <summary>停止监听并等待接受线程退出（幂等）。</summary>
        public void Stop()
        {
            HttpListener l;
            Thread t;
            bool wasRunning;
            lock (_stateLock)
            {
                wasRunning = _running;
                _running = false;
                l = _listener;
                t = _acceptThread;
                _listener = null;
                _acceptThread = null;
            }
            if (l != null)
            {
                try { l.Stop(); } catch { }
                try { l.Close(); } catch { }
            }
            if (t != null && t != Thread.CurrentThread)
            {
                try { t.Join(2000); } catch { }
            }
            if (wasRunning) LogLine("已停止");
        }

        void AcceptLoop()
        {
            while (_running)
            {
                HttpListener l = _listener;
                if (l == null) break;
                HttpListenerContext ctx;
                try
                {
                    ctx = l.GetContext();
                }
                catch (HttpListenerException)
                {
                    if (!_running) break;
                    Thread.Sleep(50);
                    continue;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (!_running) break;
                    _lastError = ex.Message;
                    LogLine("接受连接失败：" + ex.Message);
                    Thread.Sleep(50);
                    continue;
                }
                try
                {
                    ThreadPool.QueueUserWorkItem(HandleContext, ctx);
                }
                catch (Exception ex)
                {
                    try { ctx.Response.StatusCode = 503; ctx.Response.Close(); } catch { }
                    LogLine("排队请求失败：" + ex.Message);
                }
            }
        }

        // ---------------- HTTP 处理 ----------------

        void HandleContext(object state)
        {
            HttpListenerContext ctx = (HttpListenerContext)state;
            try
            {
                ProcessRequest(ctx);
            }
            catch (Exception ex)
            {
                if (!(ex is HttpListenerException) && !(ex is IOException) && !(ex is ObjectDisposedException))
                    LogLine("请求处理异常：" + ex.GetType().Name + "：" + ex.Message);
                try { WriteJson(ctx, 500, MakeError(null, -32603, "Internal error", null)); } catch { }
                try { ctx.Response.Close(); } catch { }
            }
        }

        void ProcessRequest(HttpListenerContext ctx)
        {
            HttpListenerRequest req = ctx.Request;
            HttpListenerResponse res = ctx.Response;
            try
            {
                res.Headers["Cache-Control"] = "no-store";
                res.Headers["X-Content-Type-Options"] = "nosniff";

                // 1) Host 白名单：只允许 127.0.0.1 / localhost（可带端口），防 DNS rebinding
                string host = req.Headers["Host"];
                if (string.IsNullOrEmpty(host)) host = req.UserHostName;
                if (!IsAllowedHostHeader(host))
                {
                    LogLine("拒绝请求：Host 不在白名单（" + Shorten(host, 80) + "）");
                    WriteJson(ctx, 403, MakeError(null, -32600, "Forbidden: Host header not allowed", null));
                    return;
                }

                // 2) 带 Origin 的请求一律拒绝：网页不能借用户浏览器之手调用本机 MCP
                if (req.Headers["Origin"] != null)
                {
                    LogLine("拒绝请求：携带 Origin 头");
                    WriteJson(ctx, 403, MakeError(null, -32600, "Forbidden: Origin header not allowed", null));
                    return;
                }

                // 3) token：Authorization: Bearer 或 x-api-key，常量时间比较
                if (!IsAuthorized(req))
                {
                    LogLine("拒绝请求：token 缺失或错误");
                    WriteJson(ctx, 401, MakeError(null, -32001, "Unauthorized", null));
                    return;
                }

                string path = req.Url.AbsolutePath;
                if (path != "/mcp" && path != "/mcp/")
                {
                    WriteJson(ctx, 404, MakeError(null, -32600, "Not found", null));
                    return;
                }
                if (!string.Equals(req.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
                {
                    res.Headers["Allow"] = "POST";
                    WriteJson(ctx, 405, MakeError(null, -32600, "Method not allowed: use POST", null));
                    return;
                }
                string contentType = req.ContentType ?? "";
                string mediaType = contentType.Split(';')[0].Trim();
                if (!(string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase)
                      || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase)))
                {
                    WriteJson(ctx, 415, MakeError(null, -32600, "Content-Type must be application/json", null));
                    return;
                }

                bool tooLarge;
                byte[] body = ReadBodyLimited(req.InputStream, req.ContentLength64, out tooLarge);
                if (tooLarge)
                {
                    LogLine("拒绝请求：请求体超过 64 MB 上限");
                    WriteJson(ctx, 413, MakeError(null, -32600, "Request body too large (max 64 MB)", null));
                    return;
                }

                int httpStatus;
                string responseJson;
                bool noContent;
                DispatchJsonRpc(body, out httpStatus, out responseJson, out noContent);
                if (noContent)
                {
                    res.StatusCode = httpStatus;
                    res.ContentLength64 = 0;
                    return;
                }
                WriteJson(ctx, httpStatus <= 0 ? 200 : httpStatus, responseJson);
            }
            finally
            {
                try { res.Close(); } catch { }
            }
        }

        static byte[] ReadBodyLimited(Stream input, long contentLength, out bool tooLarge)
        {
            tooLarge = false;
            if (contentLength > MaxBodyBytes) { tooLarge = true; return null; }
            int initial = contentLength > 0 && contentLength < 1024 * 1024 ? (int)contentLength : 8192;
            using (MemoryStream ms = new MemoryStream(initial))
            {
                byte[] buf = new byte[64 * 1024];
                long total = 0;
                while (true)
                {
                    int n = input.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    total += n;
                    if (total > MaxBodyBytes) { tooLarge = true; return null; }
                    ms.Write(buf, 0, n);
                }
                return ms.ToArray();
            }
        }

        void WriteJson(HttpListenerContext ctx, int status, object payload)
        {
            string json = payload as string;
            if (json == null) json = Serialize(payload);
            byte[] buf = Encoding.UTF8.GetBytes(json);
            HttpListenerResponse res = ctx.Response;
            res.StatusCode = status;
            res.ContentType = "application/json; charset=utf-8";
            res.ContentLength64 = buf.Length;
            Stream s = res.OutputStream;
            s.Write(buf, 0, buf.Length);
            s.Flush();
        }

        // ---------------- 安全校验 ----------------

        static bool IsLoopbackHost(string host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            string h = host.Trim().ToLowerInvariant();
            return h == "127.0.0.1" || h == "localhost" || h == "::1" || h == "[::1]";
        }

        /// <summary>
        /// 固定时长比较：总是扫描 512 字节（不足补 0），不因长度或首个不同字节提前返回。
        /// 为什么不用 string.Equals：避免通过响应时间逐字节猜 token。
        /// </summary>
        static bool FixedTimeEquals(string a, string b)
        {
            if (a == null || b == null) return false;
            byte[] x = Encoding.UTF8.GetBytes(a);
            byte[] y = Encoding.UTF8.GetBytes(b);
            if (x.Length > FixedTokenBytes || y.Length > FixedTokenBytes) return false;
            int diff = x.Length ^ y.Length;
            for (int i = 0; i < FixedTokenBytes; i++)
            {
                byte xb = i < x.Length ? x[i] : (byte)0;
                byte yb = i < y.Length ? y[i] : (byte)0;
                diff |= xb ^ yb;
            }
            return diff == 0;
        }

        bool IsAuthorized(HttpListenerRequest req)
        {
            string auth = req.Headers["Authorization"];
            if (!string.IsNullOrEmpty(auth))
            {
                string a = auth.Trim();
                if (a.Length > 7 && string.Equals(a.Substring(0, 7), "Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    string supplied = a.Substring(7).Trim();
                    if (FixedTimeEquals(supplied, _token)) return true;
                }
            }
            string key = req.Headers["x-api-key"];
            if (!string.IsNullOrEmpty(key))
            {
                if (FixedTimeEquals(key.Trim(), _token)) return true;
            }
            return false;
        }

        /// <summary>Host 头只允许 127.0.0.1 / localhost（可带一个数字端口）；裸 IPv6、userinfo、外部域名全拒绝。</summary>
        static bool IsAllowedHostHeader(string hostHeader)
        {
            if (string.IsNullOrEmpty(hostHeader)) return false;
            string h = hostHeader.Trim().ToLowerInvariant();
            int colon = h.IndexOf(':');
            if (colon >= 0)
            {
                if (h.IndexOf(':', colon + 1) >= 0) return false;
                if (!IsDigits(h.Substring(colon + 1))) return false;
                h = h.Substring(0, colon);
            }
            return h == "127.0.0.1" || h == "localhost";
        }

        static bool IsDigits(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] < '0' || s[i] > '9') return false;
            }
            return true;
        }

        /// <summary>
        /// 输出文件名校验：返回 null 表示通过，否则返回原因。
        /// 拒绝 ..、绝对路径、盘符/冒号、路径分隔符、控制字符与 Windows 保留设备名，防止写穿 outputDir。
        /// </summary>
        static string ValidateOutputName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "输出文件名不能为空";
            if (name.Length > 128) return "输出文件名不能超过 128 个字符";
            if (name != name.Trim()) return "输出文件名首尾不能有空白";
            if (name == "." || name == ".." || name.IndexOf("..", StringComparison.Ordinal) >= 0) return "输出文件名不能包含 ..";
            if (name.IndexOf(':') >= 0) return "输出文件名不能包含盘符或冒号";
            if (name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0) return "输出文件名不能包含路径分隔符";
            if (Path.IsPathRooted(name)) return "输出文件名不能是绝对路径";
            char last = name[name.Length - 1];
            if (last == '.' || last == ' ') return "输出文件名不能以点或空格结尾";
            char[] invalid = Path.GetInvalidFileNameChars();
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (c < 32) return "输出文件名包含控制字符";
                if (Array.IndexOf(invalid, c) >= 0) return "输出文件名包含非法字符";
            }
            string stem = name;
            int dot = stem.IndexOf('.');
            if (dot >= 0) stem = stem.Substring(0, dot);
            if (stem.Length == 0) return "输出文件名缺少主体名称";
            if (IsReservedDeviceName(stem.Trim().ToUpperInvariant())) return "输出文件名是 Windows 保留设备名";
            return null;
        }

        static bool IsReservedDeviceName(string upper)
        {
            if (upper == "CON" || upper == "PRN" || upper == "AUX" || upper == "NUL") return true;
            if (upper.Length == 4 && (upper.StartsWith("COM") || upper.StartsWith("LPT")))
            {
                char d = upper[3];
                return d >= '1' && d <= '9';
            }
            return false;
        }

        /// <summary>判断 full 是否严格位于 root 目录之下（大小写不敏感，Windows 语义）。</summary>
        static bool IsPathUnderRoot(string full, string root)
        {
            if (string.IsNullOrEmpty(full) || string.IsNullOrEmpty(root)) return false;
            string r = root.TrimEnd('\\', '/');
            if (r.Length == 0) return false;
            string prefix = r + "\\"; // 盘符根 E: 拼成 E:\；普通目录 E:\a 拼成 E:\a\
            if (full.Length <= prefix.Length) return false;
            return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// refs 单条校验：必须是盘符开头的本地绝对路径、不含 ADS/UNC/设备路径、归一化后落在
        /// allowedRefRoots 之内、并且文件真实存在。返回归一化后的绝对路径。
        /// </summary>
        string ResolveRefPath(string raw, int index)
        {
            string prefix = "Invalid params: refs[" + index + "] ";
            if (string.IsNullOrWhiteSpace(raw)) throw new RpcException(-32602, prefix + "must not be empty");
            string p = raw.Trim();
            if (p.Length > 4096) throw new RpcException(-32602, prefix + "path is too long");
            if (p.IndexOf('\0') >= 0) throw new RpcException(-32602, prefix + "contains NUL");
            if (p.StartsWith(@"\\", StringComparison.Ordinal)) throw new RpcException(-32602, prefix + "UNC/device paths are not allowed");
            bool driveAbs = p.Length >= 3
                && ((p[0] >= 'A' && p[0] <= 'Z') || (p[0] >= 'a' && p[0] <= 'z'))
                && p[1] == ':' && (p[2] == '\\' || p[2] == '/');
            if (!driveAbs) throw new RpcException(-32602, prefix + "must be an absolute local path like E:\\refs\\a.png");
            if (p.IndexOf(':', 2) >= 0) throw new RpcException(-32602, prefix + "contains an alternate data stream");
            string full;
            try { full = Path.GetFullPath(p); }
            catch (Exception) { throw new RpcException(-32602, prefix + "is not a valid path"); }
            if (full.IndexOf(':', 2) >= 0) throw new RpcException(-32602, prefix + "contains an alternate data stream");
            bool allowed = false;
            for (int i = 0; i < _refRoots.Count; i++)
            {
                if (IsPathUnderRoot(full, _refRoots[i])) { allowed = true; break; }
            }
            if (!allowed) throw new RpcException(-32602, prefix + "is outside the allowed reference roots");
            if (!File.Exists(full)) throw new RpcException(-32602, prefix + "does not exist: " + Shorten(p, 200));
            return full;
        }

        // ---------------- JSON-RPC 2.0 ----------------

        static JavaScriptSerializer NewSerializer()
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = MaxBodyBytes;
            js.RecursionLimit = 64;
            return js;
        }

        static string Serialize(object o) { return NewSerializer().Serialize(o); }

        static object TryParseJson(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            try { return NewSerializer().DeserializeObject(text); }
            catch { return null; }
        }

        static Dictionary<string, object> MakeError(object id, int code, string message, object data)
        {
            Dictionary<string, object> err = new Dictionary<string, object>();
            err["code"] = code;
            err["message"] = message;
            if (data != null) err["data"] = data;
            Dictionary<string, object> resp = new Dictionary<string, object>();
            resp["jsonrpc"] = "2.0";
            resp["id"] = id;
            resp["error"] = err;
            return resp;
        }

        void DispatchJsonRpc(byte[] body, out int httpStatus, out string responseJson, out bool noContent)
        {
            httpStatus = 200;
            responseJson = null;
            noContent = false;

            string text;
            try
            {
                text = new UTF8Encoding(false, true).GetString(body);
            }
            catch (DecoderFallbackException)
            {
                httpStatus = 400;
                responseJson = Serialize(MakeError(null, -32700, "Parse error: invalid UTF-8", null));
                return;
            }
            if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
            if (text.Trim().Length == 0)
            {
                httpStatus = 400;
                responseJson = Serialize(MakeError(null, -32700, "Parse error: empty body", null));
                return;
            }
            object parsed;
            try
            {
                parsed = NewSerializer().DeserializeObject(text);
            }
            catch (Exception ex)
            {
                httpStatus = 400;
                responseJson = Serialize(MakeError(null, -32700, "Parse error: " + Shorten(ex.Message, 200), null));
                return;
            }
            Dictionary<string, object> req = parsed as Dictionary<string, object>;
            if (req == null)
            {
                httpStatus = 400;
                responseJson = Serialize(MakeError(null, -32600, "Invalid Request: expected a JSON object", null));
                return;
            }

            bool hasId = req.ContainsKey("id");
            object id = hasId ? req["id"] : null;
            bool validId = !hasId || id == null || id is string || id is int || id is long || id is decimal || id is double || id is float;
            if (!validId)
            {
                httpStatus = 400;
                responseJson = Serialize(MakeError(null, -32600, "Invalid Request: id must be a string, number or null", null));
                return;
            }
            string jsonrpc = req.ContainsKey("jsonrpc") ? req["jsonrpc"] as string : null;
            string method = req.ContainsKey("method") ? req["method"] as string : null;
            if (jsonrpc != "2.0" || string.IsNullOrEmpty(method))
            {
                httpStatus = 400;
                responseJson = Serialize(MakeError(id, -32600, "Invalid Request: jsonrpc must be \"2.0\" and method must be a string", null));
                return;
            }

            // 通知（没有 id）：JSON-RPC 2.0 规定不返回响应体，用 202 表示已收下
            if (!hasId)
            {
                httpStatus = 202;
                noContent = true;
                return;
            }

            object rawParams = req.ContainsKey("params") ? req["params"] : null;
            Dictionary<string, object> parameters = null;
            if (rawParams != null)
            {
                parameters = rawParams as Dictionary<string, object>;
                if (parameters == null)
                {
                    responseJson = Serialize(MakeError(id, -32602, "Invalid params: params must be an object", null));
                    return;
                }
            }

            try
            {
                Dictionary<string, object> result;
                switch (method)
                {
                    case "initialize":
                        result = BuildInitializeResult(parameters);
                        break;
                    case "ping":
                        result = new Dictionary<string, object>();
                        break;
                    case "tools/list":
                        result = new Dictionary<string, object>();
                        result["tools"] = BuildToolList();
                        break;
                    case "tools/call":
                        result = HandleToolsCall(parameters);
                        break;
                    case "notifications/initialized":
                        // 客户端带 id 误发时也回 {}，避免死等
                        result = new Dictionary<string, object>();
                        break;
                    default:
                        responseJson = Serialize(MakeError(id, -32601, "Method not found: " + Shorten(method, 80), null));
                        return;
                }
                Dictionary<string, object> resp = new Dictionary<string, object>();
                resp["jsonrpc"] = "2.0";
                resp["id"] = id;
                resp["result"] = result;
                responseJson = Serialize(resp);
                httpStatus = 200;
            }
            catch (RpcException rex)
            {
                httpStatus = 200;
                responseJson = Serialize(MakeError(id, rex.Code, rex.Message, rex.ErrorData));
            }
            catch (Exception ex)
            {
                LogLine("JSON-RPC 内部错误：" + ex.GetType().Name + "：" + ex.Message);
                httpStatus = 200;
                responseJson = Serialize(MakeError(id, -32603, "Internal error", null));
            }
        }

        static Dictionary<string, object> BuildInitializeResult(Dictionary<string, object> parameters)
        {
            string version = DefaultProtocolVersion;
            if (parameters != null && parameters.ContainsKey("protocolVersion"))
            {
                string asked = parameters["protocolVersion"] as string;
                // 回显客户端声明的版本：工具集与协议版本无关，这样新旧客户端都能完成握手
                if (!string.IsNullOrEmpty(asked) && asked.Length <= 32 && Regex.IsMatch(asked, "^[0-9A-Za-z._-]+$"))
                    version = asked;
            }
            Dictionary<string, object> toolsCap = new Dictionary<string, object>();
            toolsCap["listChanged"] = false;
            Dictionary<string, object> caps = new Dictionary<string, object>();
            caps["tools"] = toolsCap;
            Dictionary<string, object> info = new Dictionary<string, object>();
            info["name"] = ServerName;
            info["version"] = ServerVersion;
            Dictionary<string, object> result = new Dictionary<string, object>();
            result["protocolVersion"] = version;
            result["capabilities"] = caps;
            result["serverInfo"] = info;
            result["instructions"] = "tela-Studio 本机出片接口（白名单工具）：健康检查、列模型/参考模块、提交视频/图片任务、查询/下载/取消任务。refs 必须是允许目录内真实存在的本地文件；输出只写入工具自己的 outputDir。";
            return result;
        }

        static Dictionary<string, object> ToolDef(string name, string description, Dictionary<string, object> properties, params string[] required)
        {
            Dictionary<string, object> schema = new Dictionary<string, object>();
            schema["type"] = "object";
            schema["properties"] = properties;
            if (required != null && required.Length > 0) schema["required"] = required;
            schema["additionalProperties"] = false;
            Dictionary<string, object> tool = new Dictionary<string, object>();
            tool["name"] = name;
            tool["description"] = description;
            tool["inputSchema"] = schema;
            return tool;
        }

        static Dictionary<string, object> SchemaProp(string type, string description)
        {
            Dictionary<string, object> p = new Dictionary<string, object>();
            p["type"] = type;
            if (description != null) p["description"] = description;
            return p;
        }

        static Dictionary<string, object> SchemaInt(string description, long min, long max)
        {
            Dictionary<string, object> p = SchemaProp("integer", description);
            p["minimum"] = min;
            p["maximum"] = max;
            return p;
        }

        static Dictionary<string, object> SchemaNumber(string description, double min, double max)
        {
            Dictionary<string, object> p = SchemaProp("number", description);
            p["minimum"] = min;
            p["maximum"] = max;
            return p;
        }

        static List<object> BuildToolList()
        {
            List<object> tools = new List<object>();
            tools.Add(ToolDef("tela_health",
                "读取本机 tela 引擎健康状态（ready、version、gpu、vram_free_mb 等）。",
                new Dictionary<string, object>()));

            tools.Add(ToolDef("tela_list_models",
                "列出本机 tela 引擎当前可用模型（/v1/models）。",
                new Dictionary<string, object>()));

            tools.Add(ToolDef("tela_list_refmods",
                "列出本机 tela 引擎可用参考模块 refmod（/v1/refmods）。",
                new Dictionary<string, object>()));

            Dictionary<string, object> videoProps = new Dictionary<string, object>();
            Dictionary<string, object> promptProp = SchemaProp("string", "视频提示词，不能为空白，最多 65536 字符");
            promptProp["minLength"] = 1;
            promptProp["maxLength"] = 65536;
            videoProps["prompt"] = promptProp;
            Dictionary<string, object> sizeProp = SchemaProp("string", "分辨率，形如 832x480；宽高必须是 32 的倍数（32..8192）");
            sizeProp["pattern"] = "^[1-9][0-9]*x[1-9][0-9]*$";
            videoProps["size"] = sizeProp;
            videoProps["frames"] = SchemaInt("帧数（1..2000）", 1, 2000);
            videoProps["steps"] = SchemaInt("采样步数（1..100）", 1, 100);
            Dictionary<string, object> samplerProp = SchemaProp("string", "采样器名（字母/数字/下划线/点/加号/减号，1..64 字符）");
            samplerProp["minLength"] = 1;
            samplerProp["maxLength"] = 64;
            videoProps["sampler"] = samplerProp;
            videoProps["cfg"] = SchemaNumber("CFG（0..20）", 0, 20);
            videoProps["seed"] = SchemaInt("随机种子，-1 表示随机", -1, 9007199254740991L);
            videoProps["crf"] = SchemaInt("视频 CRF（0..51）", 0, 51);
            Dictionary<string, object> refsProp = SchemaProp("array", "参考图/视频的本地绝对路径（最多 16 个），必须存在且位于允许的参考目录内");
            refsProp["items"] = SchemaProp("string", "本地绝对路径");
            refsProp["maxItems"] = MaxRefs;
            videoProps["refs"] = refsProp;
            Dictionary<string, object> previewProp = SchemaProp("string", "是否启用预览帧：on 或 off");
            previewProp["enum"] = new string[] { "on", "off" };
            videoProps["preview"] = previewProp;
            tools.Add(ToolDef("tela_submit_video",
                "提交视频生成任务（POST /v1/videos，异步排队），返回任务 id；后续用 tela_job_status / tela_job_content 查询和取回。",
                videoProps, "prompt"));

            Dictionary<string, object> imageProps = new Dictionary<string, object>();
            Dictionary<string, object> imgPrompt = SchemaProp("string", "图片提示词，不能为空白，最多 65536 字符");
            imgPrompt["minLength"] = 1;
            imgPrompt["maxLength"] = 65536;
            imageProps["prompt"] = imgPrompt;
            Dictionary<string, object> imgSize = SchemaProp("string", "分辨率，形如 832x480；宽高必须是 32 的倍数（32..8192）");
            imgSize["pattern"] = "^[1-9][0-9]*x[1-9][0-9]*$";
            imageProps["size"] = imgSize;
            imageProps["steps"] = SchemaInt("采样步数（1..100）", 1, 100);
            imageProps["cfg"] = SchemaNumber("CFG（0..20）", 0, 20);
            imageProps["seed"] = SchemaInt("随机种子，-1 表示随机", -1, 9007199254740991L);
            Dictionary<string, object> imgRefs = SchemaProp("array", "可选参考图本地绝对路径（最多 16 个）；提供时走 /v1/images/edits，否则走 /v1/images/generations");
            imgRefs["items"] = SchemaProp("string", "本地绝对路径");
            imgRefs["maxItems"] = MaxRefs;
            imageProps["refs"] = imgRefs;
            Dictionary<string, object> imgFilename = SchemaProp("string", "可选输出文件名（只写文件名，不能带路径、.. 或盘符；缺省自动生成时间戳名）");
            imgFilename["minLength"] = 1;
            imgFilename["maxLength"] = 128;
            imageProps["filename"] = imgFilename;
            tools.Add(ToolDef("tela_submit_image",
                "同步生成或编辑图片（有 refs 走 /v1/images/edits，否则走 /v1/images/generations），把 b64 解码落盘到输出目录并返回文件路径（不返回 base64）。",
                imageProps, "prompt"));

            Dictionary<string, object> statusProps = new Dictionary<string, object>();
            statusProps["id"] = SchemaProp("string", "任务 id（字母/数字/下划线/点/减号，不能含 ..）");
            tools.Add(ToolDef("tela_job_status",
                "查询视频任务状态（GET /v1/videos/{id}）：status、progress、error 等。",
                statusProps, "id"));

            Dictionary<string, object> contentProps = new Dictionary<string, object>();
            contentProps["id"] = SchemaProp("string", "任务 id（字母/数字/下划线/点/减号，不能含 ..）");
            Dictionary<string, object> contentFilename = SchemaProp("string", "可选输出文件名（只写文件名，不能带路径、.. 或盘符；缺省自动生成时间戳名）");
            contentFilename["minLength"] = 1;
            contentFilename["maxLength"] = 128;
            contentProps["filename"] = contentFilename;
            tools.Add(ToolDef("tela_job_content",
                "下载已完成视频任务的 mp4 到输出目录并返回文件路径与字节数（不在响应里塞字节）。任务未完成时引擎返回 409。",
                contentProps, "id"));

            Dictionary<string, object> cancelProps = new Dictionary<string, object>();
            cancelProps["id"] = SchemaProp("string", "任务 id（字母/数字/下划线/点/减号，不能含 ..）");
            tools.Add(ToolDef("tela_cancel_job",
                "取消视频任务（DELETE /v1/videos/{id}）。",
                cancelProps, "id"));

            return tools;
        }

        static readonly string[] KnownTools = new string[]
        {
            "tela_health", "tela_list_models", "tela_list_refmods",
            "tela_submit_video", "tela_submit_image",
            "tela_job_status", "tela_job_content", "tela_cancel_job"
        };

        Dictionary<string, object> HandleToolsCall(Dictionary<string, object> parameters)
        {
            if (parameters == null || !parameters.ContainsKey("name"))
                throw new RpcException(-32602, "Invalid params: tools/call requires params.name");
            string name = parameters["name"] as string;
            if (string.IsNullOrEmpty(name))
                throw new RpcException(-32602, "Invalid params: params.name must be a non-empty string");
            bool known = false;
            for (int i = 0; i < KnownTools.Length; i++) { if (KnownTools[i] == name) { known = true; break; } }
            if (!known) throw new RpcException(-32602, "Unknown tool: " + Shorten(name, 80));

            Dictionary<string, object> args = new Dictionary<string, object>();
            if (parameters.ContainsKey("arguments") && parameters["arguments"] != null)
            {
                Dictionary<string, object> given = parameters["arguments"] as Dictionary<string, object>;
                if (given == null)
                    throw new RpcException(-32602, "Invalid params: params.arguments must be an object");
                args = given;
            }
            LogLine("tools/call " + name);
            switch (name)
            {
                case "tela_health": return ToolHealth(args);
                case "tela_list_models": return ToolListEngine("models", args);
                case "tela_list_refmods": return ToolListEngine("refmods", args);
                case "tela_submit_video": return ToolSubmitVideo(args);
                case "tela_submit_image": return ToolSubmitImage(args);
                case "tela_job_status": return ToolJobStatus(args);
                case "tela_job_content": return ToolJobContent(args);
                case "tela_cancel_job": return ToolCancelJob(args);
                default: throw new RpcException(-32602, "Unknown tool: " + Shorten(name, 80));
            }
        }

        // ---------------- 参数校验 ----------------

        static void EnsureNoExtraKeys(Dictionary<string, object> args, params string[] allowed)
        {
            if (args == null) return;
            foreach (string key in args.Keys)
            {
                bool ok = false;
                for (int i = 0; i < allowed.Length; i++) { if (allowed[i] == key) { ok = true; break; } }
                if (!ok) throw new RpcException(-32602, "Invalid params: unknown argument \"" + Shorten(key, 64) + "\"");
            }
        }

        static string GetStringArg(Dictionary<string, object> args, string key, bool required, int minLen, int maxLen)
        {
            if (!args.ContainsKey(key))
            {
                if (required) throw new RpcException(-32602, "Invalid params: missing required argument \"" + key + "\"");
                return null;
            }
            string s = args[key] as string;
            if (s == null) throw new RpcException(-32602, "Invalid params: \"" + key + "\" must be a string");
            if (s.Length < minLen || s.Length > maxLen)
                throw new RpcException(-32602, "Invalid params: \"" + key + "\" length must be " + minLen + ".." + maxLen);
            return s;
        }

        static bool IsJsonNumber(object v)
        {
            if (v == null) return false;
            if (v is int || v is long || v is short || v is byte || v is sbyte
                || v is uint || v is ulong || v is ushort || v is decimal) return true;
            if (v is double)
            {
                double d = (double)v;
                return !double.IsNaN(d) && !double.IsInfinity(d);
            }
            if (v is float)
            {
                float f = (float)v;
                return !float.IsNaN(f) && !float.IsInfinity(f);
            }
            return false;
        }

        static long? GetIntArg(Dictionary<string, object> args, string key, long min, long max)
        {
            if (!args.ContainsKey(key)) return null;
            object v = args[key];
            if (!IsJsonNumber(v)) throw new RpcException(-32602, "Invalid params: \"" + key + "\" must be an integer");
            decimal d;
            try { d = Convert.ToDecimal(v, CultureInfo.InvariantCulture); }
            catch { throw new RpcException(-32602, "Invalid params: \"" + key + "\" must be an integer"); }
            if (decimal.Truncate(d) != d) throw new RpcException(-32602, "Invalid params: \"" + key + "\" must be an integer");
            if (d < min || d > max)
                throw new RpcException(-32602, "Invalid params: \"" + key + "\" must be in " + min.ToString(CultureInfo.InvariantCulture) + ".." + max.ToString(CultureInfo.InvariantCulture));
            return (long)d;
        }

        static double? GetNumberArg(Dictionary<string, object> args, string key, double min, double max)
        {
            if (!args.ContainsKey(key)) return null;
            object v = args[key];
            if (!IsJsonNumber(v)) throw new RpcException(-32602, "Invalid params: \"" + key + "\" must be a number");
            double d;
            try { d = Convert.ToDouble(v, CultureInfo.InvariantCulture); }
            catch { throw new RpcException(-32602, "Invalid params: \"" + key + "\" must be a number"); }
            if (double.IsNaN(d) || double.IsInfinity(d)) throw new RpcException(-32602, "Invalid params: \"" + key + "\" must be finite");
            if (d < min || d > max)
                throw new RpcException(-32602, "Invalid params: \"" + key + "\" must be in "
                    + min.ToString("0.###", CultureInfo.InvariantCulture) + ".." + max.ToString("0.###", CultureInfo.InvariantCulture));
            return d;
        }

        static string GetPromptArg(Dictionary<string, object> args)
        {
            string prompt = GetStringArg(args, "prompt", true, 1, 65536);
            if (prompt.Trim().Length == 0) throw new RpcException(-32602, "Invalid params: \"prompt\" must not be blank");
            if (prompt.IndexOf('\0') >= 0) throw new RpcException(-32602, "Invalid params: \"prompt\" contains NUL");
            return prompt;
        }

        static string GetSizeArg(Dictionary<string, object> args, string key)
        {
            string s = GetStringArg(args, key, false, 3, 16);
            if (s == null) return null;
            Match m = Regex.Match(s, "^([1-9][0-9]{0,4})x([1-9][0-9]{0,4})$");
            if (!m.Success)
                throw new RpcException(-32602, "Invalid params: \"size\" must look like 832x480 (lowercase x, positive integers)");
            int w, h;
            if (!int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out w)
                || !int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out h))
                throw new RpcException(-32602, "Invalid params: \"size\" is out of range");
            if (w < 32 || w > 8192 || h < 32 || h > 8192 || (w % 32) != 0 || (h % 32) != 0)
                throw new RpcException(-32602, "Invalid params: \"size\" width/height must be multiples of 32 in 32..8192");
            return w.ToString(CultureInfo.InvariantCulture) + "x" + h.ToString(CultureInfo.InvariantCulture);
        }

        static string GetSamplerArg(Dictionary<string, object> args)
        {
            string s = GetStringArg(args, "sampler", false, 1, 64);
            if (s == null) return null;
            if (!Regex.IsMatch(s, "^[A-Za-z0-9_.+-]+$"))
                throw new RpcException(-32602, "Invalid params: \"sampler\" contains unsupported characters");
            return s;
        }

        static string GetPreviewArg(Dictionary<string, object> args)
        {
            string s = GetStringArg(args, "preview", false, 2, 3);
            if (s == null) return null;
            if (s != "on" && s != "off") throw new RpcException(-32602, "Invalid params: \"preview\" must be \"on\" or \"off\"");
            return s;
        }

        static string GetIdArg(Dictionary<string, object> args)
        {
            string id = GetStringArg(args, "id", true, 1, 128);
            if (!Regex.IsMatch(id, "^[A-Za-z0-9][A-Za-z0-9_.-]{0,127}$") || id.IndexOf("..", StringComparison.Ordinal) >= 0)
                throw new RpcException(-32602, "Invalid params: \"id\" must match [A-Za-z0-9][A-Za-z0-9_.-]{0,127} and must not contain ..");
            return id;
        }

        static string GetFilenameArg(Dictionary<string, object> args, string key)
        {
            if (!args.ContainsKey(key)) return null;
            string s = GetStringArg(args, key, false, 1, 128);
            string err = ValidateOutputName(s);
            if (err != null) throw new RpcException(-32602, "Invalid params: \"" + key + "\": " + err);
            return s;
        }

        List<string> GetRefsArg(Dictionary<string, object> args, string key)
        {
            if (!args.ContainsKey(key)) return null;
            object raw = args[key];
            if (raw == null || raw is string)
                throw new RpcException(-32602, "Invalid params: \"" + key + "\" must be an array of strings");
            System.Collections.IList list = raw as System.Collections.IList;
            if (list == null)
                throw new RpcException(-32602, "Invalid params: \"" + key + "\" must be an array of strings");
            if (list.Count > MaxRefs)
                throw new RpcException(-32602, "Invalid params: \"" + key + "\" allows at most " + MaxRefs + " items");
            List<string> result = new List<string>();
            for (int i = 0; i < list.Count; i++)
            {
                string item = list[i] as string;
                if (item == null) throw new RpcException(-32602, "Invalid params: \"" + key + "[" + i + "]\" must be a string");
                result.Add(ResolveRefPath(item, i));
            }
            return result;
        }

        /// <summary>校验并组装 /v1/videos 请求体（拆出来是为了自检能直接覆盖参数校验）。</summary>
        Dictionary<string, object> BuildVideoRequest(Dictionary<string, object> args)
        {
            EnsureNoExtraKeys(args, "prompt", "size", "frames", "steps", "sampler", "cfg", "seed", "crf", "refs", "preview");
            string prompt = GetPromptArg(args);
            string size = GetSizeArg(args, "size");
            long? frames = GetIntArg(args, "frames", 1, 2000);
            long? steps = GetIntArg(args, "steps", 1, 100);
            string sampler = GetSamplerArg(args);
            double? cfg = GetNumberArg(args, "cfg", 0, 20);
            long? seed = GetIntArg(args, "seed", -1, 9007199254740991L);
            long? crf = GetIntArg(args, "crf", 0, 51);
            List<string> refs = GetRefsArg(args, "refs");
            string preview = GetPreviewArg(args);

            Dictionary<string, object> payload = new Dictionary<string, object>();
            payload["prompt"] = prompt;
            if (size != null) payload["size"] = size;
            if (frames.HasValue) payload["frames"] = frames.Value;
            if (steps.HasValue) payload["steps"] = steps.Value;
            if (sampler != null) payload["sampler"] = sampler;
            if (cfg.HasValue)
            {
                payload["cfg"] = cfg.Value;
                // CFG>1 时引擎要求非空反向词；MCP 没暴露该参数，补默认反向词保证能生成
                bool negAuto;
                string neg = Core.PromptNegForRequest("", cfg.Value, out negAuto);
                if (neg.Length > 0) payload["prompt_neg"] = neg;
            }
            if (seed.HasValue) payload["seed"] = seed.Value;
            if (crf.HasValue) payload["crf"] = crf.Value;
            if (refs != null) payload["refs"] = refs.ToArray();
            if (preview != null) payload["preview"] = preview;
            return payload;
        }

        /// <summary>校验并组装 /v1/images/* 请求体；useEdits=有 refs 时走 edits 接口。</summary>
        Dictionary<string, object> BuildImageRequest(Dictionary<string, object> args, out bool useEdits, out string filename)
        {
            EnsureNoExtraKeys(args, "prompt", "size", "steps", "cfg", "seed", "refs", "filename");
            string prompt = GetPromptArg(args);
            string size = GetSizeArg(args, "size");
            long? steps = GetIntArg(args, "steps", 1, 100);
            double? cfg = GetNumberArg(args, "cfg", 0, 20);
            long? seed = GetIntArg(args, "seed", -1, 9007199254740991L);
            List<string> refs = GetRefsArg(args, "refs");
            filename = GetFilenameArg(args, "filename");
            useEdits = refs != null && refs.Count > 0;

            Dictionary<string, object> payload = new Dictionary<string, object>();
            payload["prompt"] = prompt;
            if (size != null) payload["size"] = size;
            if (steps.HasValue) payload["steps"] = steps.Value;
            if (cfg.HasValue)
            {
                payload["cfg"] = cfg.Value;
                bool negAuto;
                string neg = Core.PromptNegForRequest("", cfg.Value, out negAuto);
                if (neg.Length > 0) payload["prompt_neg"] = neg;
            }
            if (seed.HasValue) payload["seed"] = seed.Value;
            if (useEdits) payload["refs"] = refs.ToArray();
            payload["response_format"] = "b64_json";
            payload["output_format"] = "png";
            return payload;
        }

        // ---------------- 工具实现 ----------------

        Dictionary<string, object> ToolHealth(Dictionary<string, object> args)
        {
            EnsureNoExtraKeys(args);
            EngineResult er = EngineCall("GET", "/health", null, 10000);
            if (er.Status == 0) return ToolError("无法连接本机 tela 引擎：" + er.Error);
            if (!er.Ok) return ToolError("引擎 /health 返回 " + er.Status + "：" + EngineErrorText(er.Body));
            object parsed = TryParseJson(er.Body);
            if (!(parsed is Dictionary<string, object>)) return ToolError("引擎 /health 返回的不是 JSON 对象");
            return ToolOk(parsed);
        }

        Dictionary<string, object> ToolListEngine(string kind, Dictionary<string, object> args)
        {
            EnsureNoExtraKeys(args);
            string path = kind == "models" ? "/v1/models" : "/v1/refmods";
            EngineResult er = EngineCall("GET", path, null, 15000);
            if (er.Status == 0) return ToolError("无法连接本机 tela 引擎：" + er.Error);
            if (!er.Ok) return ToolError("引擎 " + path + " 返回 " + er.Status + "：" + EngineErrorText(er.Body));
            object parsed = TryParseJson(er.Body);
            if (!(parsed is Dictionary<string, object>)) return ToolError("引擎 " + path + " 返回的不是 JSON 对象");
            return ToolOk(parsed);
        }

        Dictionary<string, object> ToolSubmitVideo(Dictionary<string, object> args)
        {
            Dictionary<string, object> payload = BuildVideoRequest(args);
            EngineResult er = EngineCall("POST", "/v1/videos", Serialize(payload), 60000);
            if (er.Status == 0) return ToolError("无法连接本机 tela 引擎：" + er.Error);
            if (!er.Ok) return ToolError("引擎 /v1/videos 返回 " + er.Status + "：" + EngineErrorText(er.Body));
            Dictionary<string, object> obj = TryParseJson(er.Body) as Dictionary<string, object>;
            if (obj == null) return ToolError("引擎 /v1/videos 返回的不是 JSON 对象");
            object idObj;
            string id = obj.TryGetValue("id", out idObj) ? idObj as string : null;
            if (string.IsNullOrEmpty(id)) return ToolError("引擎没有返回任务 id");
            return ToolOk(obj);
        }

        Dictionary<string, object> ToolSubmitImage(Dictionary<string, object> args)
        {
            bool useEdits;
            string filename;
            Dictionary<string, object> payload = BuildImageRequest(args, out useEdits, out filename);
            string path = useEdits ? "/v1/images/edits" : "/v1/images/generations";
            // 生图是同步接口，可能跑几分钟；给足 30 分钟，别中途掐断引擎
            EngineResult er = EngineCall("POST", path, Serialize(payload), 30 * 60 * 1000);
            if (er.Status == 0) return ToolError("无法连接本机 tela 引擎：" + er.Error);
            if (!er.Ok) return ToolError("引擎 " + path + " 返回 " + er.Status + "：" + EngineErrorText(er.Body));
            Dictionary<string, object> obj = TryParseJson(er.Body) as Dictionary<string, object>;
            if (obj == null) return ToolError("引擎 " + path + " 返回的不是 JSON 对象");

            List<byte[]> images = new List<byte[]>();
            object dataObj;
            if (obj.TryGetValue("data", out dataObj) && dataObj != null && !(dataObj is string))
            {
                System.Collections.IList list = dataObj as System.Collections.IList;
                if (list != null)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        Dictionary<string, object> item = list[i] as Dictionary<string, object>;
                        if (item == null) continue;
                        object b64Obj;
                        string b64 = item.TryGetValue("b64_json", out b64Obj) ? b64Obj as string : null;
                        if (string.IsNullOrEmpty(b64)) continue;
                        byte[] bytes;
                        try { bytes = Convert.FromBase64String(b64); }
                        catch (FormatException) { return ToolError("引擎返回的图片 base64 无法解码（第 " + (i + 1) + " 张）"); }
                        if (bytes.Length == 0) continue;
                        images.Add(bytes);
                    }
                }
            }
            if (images.Count == 0) return ToolError("引擎没有返回任何 b64_json 图片数据");

            try { Directory.CreateDirectory(_outputDir); }
            catch (Exception ex) { return ToolError("无法创建输出目录：" + ex.Message); }
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string rand = Guid.NewGuid().ToString("N").Substring(0, 6);
            string baseName = filename != null ? filename : "tela_img_" + stamp + "_" + rand + ".png";
            if (Path.GetExtension(baseName).Length == 0) baseName = baseName + ".png";
            string nameError = ValidateOutputName(baseName);
            if (nameError != null) throw new RpcException(-32602, "Invalid params: \"filename\": " + nameError);

            List<object> files = new List<object>();
            List<string> paths = new List<string>();
            for (int i = 0; i < images.Count; i++)
            {
                string savedPath;
                string saveError;
                if (!SaveBytesToOutput(images[i], baseName, out savedPath, out saveError))
                    return ToolError("保存图片失败：" + saveError);
                paths.Add(savedPath);
                Dictionary<string, object> f = new Dictionary<string, object>();
                f["path"] = savedPath;
                f["bytes"] = images[i].Length;
                files.Add(f);
            }
            Dictionary<string, object> result = new Dictionary<string, object>();
            result["count"] = images.Count;
            result["mode"] = useEdits ? "edits" : "generations";
            result["paths"] = paths.ToArray();
            result["files"] = files.ToArray();
            return ToolOk(result);
        }

        Dictionary<string, object> ToolJobStatus(Dictionary<string, object> args)
        {
            EnsureNoExtraKeys(args, "id");
            string id = GetIdArg(args);
            EngineResult er = EngineCall("GET", "/v1/videos/" + Uri.EscapeDataString(id), null, 15000);
            if (er.Status == 0) return ToolError("无法连接本机 tela 引擎：" + er.Error);
            if (!er.Ok) return ToolError("引擎查询任务 " + id + " 返回 " + er.Status + "：" + EngineErrorText(er.Body));
            Dictionary<string, object> obj = TryParseJson(er.Body) as Dictionary<string, object>;
            if (obj == null) return ToolError("引擎查询任务返回的不是 JSON 对象");
            return ToolOk(obj);
        }

        Dictionary<string, object> ToolJobContent(Dictionary<string, object> args)
        {
            EnsureNoExtraKeys(args, "id", "filename");
            string id = GetIdArg(args);
            string filename = GetFilenameArg(args, "filename");
            try { Directory.CreateDirectory(_outputDir); }
            catch (Exception ex) { return ToolError("无法创建输出目录：" + ex.Message); }

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string rand = Guid.NewGuid().ToString("N").Substring(0, 6);
            string baseName = filename != null ? filename : "tela_video_" + stamp + "_" + rand + ".mp4";
            if (Path.GetExtension(baseName).Length == 0) baseName = baseName + ".mp4";
            string nameError = ValidateOutputName(baseName);
            if (nameError != null) throw new RpcException(-32602, "Invalid params: \"filename\": " + nameError);

            string temp = Path.Combine(_outputDir, ".tela_mcp_" + Guid.NewGuid().ToString("N") + ".part");
            int status;
            string error;
            long bytes;
            if (!DownloadContent(id, temp, out status, out error, out bytes))
            {
                if (status == 409) return ToolError("任务 " + id + " 尚未完成（HTTP 409），请先用 tela_job_status 查看进度；" + error);
                if (status == 400) return ToolError("任务 " + id + " 无法取回内容（HTTP 400，可能失败或已取消）：" + error);
                if (status == 0) return ToolError("无法连接本机 tela 引擎或读取失败：" + error);
                return ToolError("引擎返回内容失败（HTTP " + status + "）：" + error);
            }
            string savedPath;
            string saveError;
            if (!MoveTempToOutput(temp, baseName, out savedPath, out saveError))
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                return ToolError("保存视频失败：" + saveError);
            }
            Dictionary<string, object> result = new Dictionary<string, object>();
            result["id"] = id;
            result["path"] = savedPath;
            result["bytes"] = bytes;
            return ToolOk(result);
        }

        Dictionary<string, object> ToolCancelJob(Dictionary<string, object> args)
        {
            EnsureNoExtraKeys(args, "id");
            string id = GetIdArg(args);
            EngineResult er = EngineCall("DELETE", "/v1/videos/" + Uri.EscapeDataString(id), null, 15000);
            if (er.Status == 0) return ToolError("无法连接本机 tela 引擎：" + er.Error);
            if (!er.Ok) return ToolError("引擎取消任务 " + id + " 返回 " + er.Status + "：" + EngineErrorText(er.Body));
            Dictionary<string, object> result = new Dictionary<string, object>();
            result["id"] = id;
            result["cancelled"] = true;
            result["engine_status"] = er.Status;
            if (!string.IsNullOrEmpty(er.Body))
            {
                object parsed = TryParseJson(er.Body);
                if (parsed is Dictionary<string, object>) result["engine"] = parsed;
            }
            return ToolOk(result);
        }

        // ---------------- 输出文件 ----------------

        static string AppendAttempt(string baseName, int attempt)
        {
            if (attempt == 0) return baseName;
            string ext = Path.GetExtension(baseName);
            string stem = baseName.Substring(0, baseName.Length - ext.Length);
            return stem + "_" + attempt.ToString(CultureInfo.InvariantCulture) + ext;
        }

        /// <summary>把字节写成不重名的输出文件（CreateNew，绝不覆盖旧文件）。</summary>
        bool SaveBytesToOutput(byte[] data, string baseName, out string savedPath, out string saveError)
        {
            savedPath = null;
            saveError = null;
            string dirFull = _outputDir.TrimEnd('\\', '/') + "\\";
            lock (_outputLock)
            {
                for (int attempt = 0; attempt < 10000; attempt++)
                {
                    string name = AppendAttempt(baseName, attempt);
                    string full;
                    try { full = Path.GetFullPath(Path.Combine(_outputDir, name)); }
                    catch (Exception ex) { saveError = "输出路径非法：" + ex.Message; return false; }
                    if (!full.StartsWith(dirFull, StringComparison.OrdinalIgnoreCase)) { saveError = "输出路径越出 outputDir"; return false; }
                    FileStream fs = null;
                    bool created = false;
                    try
                    {
                        fs = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                        created = true;
                        fs.Write(data, 0, data.Length);
                        fs.Flush();
                        fs.Close();
                        fs = null;
                        savedPath = full;
                        return true;
                    }
                    catch (IOException)
                    {
                        if (fs != null) { try { fs.Close(); } catch { } }
                        if (created)
                        {
                            try { File.Delete(full); } catch { }
                            saveError = "写入文件失败：" + full;
                            return false;
                        }
                        if (File.Exists(full)) continue; // 重名：换 _N 再试
                        saveError = "写入失败：" + full;
                        return false;
                    }
                    catch (Exception ex)
                    {
                        if (fs != null) { try { fs.Close(); } catch { } }
                        if (created) { try { File.Delete(full); } catch { } }
                        saveError = ex.Message;
                        return false;
                    }
                }
            }
            saveError = "同名输出文件过多";
            return false;
        }

        /// <summary>把下载好的临时文件原子挪到不重名的最终路径（不覆盖已有文件）。</summary>
        bool MoveTempToOutput(string temp, string baseName, out string savedPath, out string saveError)
        {
            savedPath = null;
            saveError = null;
            string dirFull = _outputDir.TrimEnd('\\', '/') + "\\";
            lock (_outputLock)
            {
                for (int attempt = 0; attempt < 10000; attempt++)
                {
                    string name = AppendAttempt(baseName, attempt);
                    string full;
                    try { full = Path.GetFullPath(Path.Combine(_outputDir, name)); }
                    catch (Exception ex) { saveError = "输出路径非法：" + ex.Message; return false; }
                    if (!full.StartsWith(dirFull, StringComparison.OrdinalIgnoreCase)) { saveError = "输出路径越出 outputDir"; return false; }
                    if (File.Exists(full)) continue;
                    try
                    {
                        File.Move(temp, full);
                        savedPath = full;
                        return true;
                    }
                    catch (IOException)
                    {
                        if (File.Exists(full)) continue;
                        saveError = "写入失败：" + full;
                        return false;
                    }
                    catch (Exception ex)
                    {
                        saveError = ex.Message;
                        return false;
                    }
                }
            }
            saveError = "同名输出文件过多";
            return false;
        }

        // ---------------- 引擎 HTTP 调用 ----------------

        sealed class EngineResult
        {
            public int Status;
            public string Body = "";
            public string Error = "";
            public bool Ok { get { return Status >= 200 && Status < 300; } }
        }

        EngineResult EngineCall(string method, string path, string jsonBody, int timeoutMs)
        {
            EngineResult result = new EngineResult();
            try
            {
                Uri uri = new Uri(_engineBase, path);
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(uri);
                req.Method = method;
                req.Proxy = null;                  // 本机引擎不走系统代理
                req.AllowAutoRedirect = false;     // 防重定向把请求带去别处
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.KeepAlive = false;
                req.Accept = "application/json";
                req.UserAgent = "tela-studio-mcp/" + ServerVersion;
                if (jsonBody != null)
                {
                    byte[] buf = Encoding.UTF8.GetBytes(jsonBody);
                    req.ContentType = "application/json; charset=utf-8";
                    req.ContentLength = buf.Length;
                    using (Stream s = req.GetRequestStream()) s.Write(buf, 0, buf.Length);
                }
                using (HttpWebResponse r = (HttpWebResponse)req.GetResponse())
                {
                    result.Status = (int)r.StatusCode;
                    result.Body = ReadTextLimited(r.GetResponseStream(), MaxEngineTextChars);
                }
            }
            catch (WebException we)
            {
                HttpWebResponse r = we.Response as HttpWebResponse;
                if (r != null)
                {
                    try
                    {
                        result.Status = (int)r.StatusCode;
                        result.Body = ReadTextLimited(r.GetResponseStream(), 1024 * 1024);
                    }
                    catch { result.Body = ""; }
                    try { r.Close(); } catch { }
                }
                else
                {
                    result.Status = 0;
                    result.Error = we.Status.ToString() + "：" + we.Message;
                }
            }
            catch (Exception ex)
            {
                result.Status = 0;
                result.Error = ex.GetType().Name + "：" + ex.Message;
            }
            return result;
        }

        /// <summary>流式下载 /v1/videos/{id}/content 到临时文件（不把视频字节读进内存）。</summary>
        bool DownloadContent(string id, string tempPath, out int status, out string error, out long bytes)
        {
            status = 0;
            error = null;
            bytes = 0;
            FileStream fs = null;
            try
            {
                Uri uri = new Uri(_engineBase, "/v1/videos/" + Uri.EscapeDataString(id) + "/content");
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(uri);
                req.Method = "GET";
                req.Proxy = null;
                req.AllowAutoRedirect = false;
                req.Timeout = 10 * 60 * 1000;
                req.ReadWriteTimeout = 10 * 60 * 1000;
                req.KeepAlive = false;
                req.UserAgent = "tela-studio-mcp/" + ServerVersion;
                using (HttpWebResponse r = (HttpWebResponse)req.GetResponse())
                {
                    status = (int)r.StatusCode;
                    if (status != 200)
                    {
                        string body = "";
                        try { body = ReadTextLimited(r.GetResponseStream(), 64 * 1024); } catch { }
                        error = EngineErrorText(body);
                        if (string.IsNullOrEmpty(error)) error = "HTTP " + status;
                        return false;
                    }
                    fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024);
                    using (Stream s = r.GetResponseStream())
                    {
                        byte[] buf = new byte[64 * 1024];
                        while (true)
                        {
                            int n = s.Read(buf, 0, buf.Length);
                            if (n <= 0) break;
                            fs.Write(buf, 0, n);
                            bytes += n;
                        }
                    }
                    fs.Flush();
                    fs.Close();
                    fs = null;
                    if (bytes == 0)
                    {
                        try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                        error = "引擎返回了空文件";
                        return false;
                    }
                    return true;
                }
            }
            catch (WebException we)
            {
                if (fs != null) { try { fs.Close(); } catch { } fs = null; }
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                HttpWebResponse r = we.Response as HttpWebResponse;
                if (r != null)
                {
                    status = (int)r.StatusCode;
                    string body = "";
                    try { body = ReadTextLimited(r.GetResponseStream(), 64 * 1024); } catch { }
                    try { r.Close(); } catch { }
                    error = EngineErrorText(body);
                    if (string.IsNullOrEmpty(error)) error = "HTTP " + status;
                }
                else
                {
                    status = 0;
                    error = we.Status.ToString() + "：" + we.Message;
                }
                return false;
            }
            catch (Exception ex)
            {
                if (fs != null) { try { fs.Close(); } catch { } }
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                status = 0;
                error = ex.GetType().Name + "：" + ex.Message;
                return false;
            }
        }

        static string ReadTextLimited(Stream s, int maxChars)
        {
            using (StreamReader sr = new StreamReader(s, Encoding.UTF8, true, 8192))
            {
                char[] buf = new char[16 * 1024];
                StringBuilder sb = new StringBuilder();
                while (true)
                {
                    int n = sr.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    if (sb.Length + n > maxChars) throw new InvalidOperationException("引擎响应超过上限");
                    sb.Append(buf, 0, n);
                }
                return sb.ToString();
            }
        }

        static string EngineErrorText(string body)
        {
            if (string.IsNullOrEmpty(body)) return "";
            object parsed = TryParseJson(body);
            Dictionary<string, object> obj = parsed as Dictionary<string, object>;
            if (obj != null)
            {
                object errObj;
                if (obj.TryGetValue("error", out errObj) && errObj != null)
                {
                    string s = errObj as string;
                    if (!string.IsNullOrEmpty(s)) return Shorten(s.Trim(), 1000);
                    Dictionary<string, object> e = errObj as Dictionary<string, object>;
                    if (e != null)
                    {
                        object mObj, cObj;
                        string msg = e.TryGetValue("message", out mObj) ? mObj as string : null;
                        string code = e.TryGetValue("code", out cObj) && cObj != null ? Convert.ToString(cObj, CultureInfo.InvariantCulture) : null;
                        if (!string.IsNullOrEmpty(msg)) return Shorten((code != null ? "(" + code + ") " : "") + msg.Trim(), 1000);
                    }
                }
                object detailObj;
                if (obj.TryGetValue("detail", out detailObj) && detailObj is string) return Shorten(((string)detailObj).Trim(), 1000);
            }
            return Shorten(body.Trim(), 1000);
        }

        // ---------------- 工具结果 ----------------

        static Dictionary<string, object> ToolOk(object structured)
        {
            string text = structured is string ? (string)structured : Serialize(structured);
            List<object> content = new List<object>();
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["type"] = "text";
            item["text"] = text;
            content.Add(item);
            Dictionary<string, object> result = new Dictionary<string, object>();
            result["content"] = content.ToArray();
            result["isError"] = false;
            if (structured is Dictionary<string, object>) result["structuredContent"] = structured;
            return result;
        }

        static Dictionary<string, object> ToolError(string message)
        {
            if (string.IsNullOrEmpty(message)) message = "工具执行失败";
            List<object> content = new List<object>();
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["type"] = "text";
            item["text"] = message;
            content.Add(item);
            Dictionary<string, object> result = new Dictionary<string, object>();
            result["content"] = content.ToArray();
            result["isError"] = true;
            return result;
        }

        // ---------------- 杂项 ----------------

        static string Shorten(string s, int max)
        {
            if (s == null) return "";
            if (max < 1) max = 1;
            if (s.Length <= max) return s;
            return s.Substring(0, max) + "…";
        }

        void LogLine(string message)
        {
            Action<string> h = Log;
            if (h == null) return;
            try { h(message); } catch { }
        }

        /// <summary>工具入参校验失败 / 未知工具时抛出，由 JSON-RPC 层转成规范 error 对象。</summary>
        sealed class RpcException : Exception
        {
            public readonly int Code;
            public readonly object ErrorData;
            public RpcException(int code, string message) : base(message) { Code = code; }
            public RpcException(int code, string message, object data) : base(message) { Code = code; ErrorData = data; }
        }

        // ---------------- 自检 ----------------

        static Dictionary<string, object> WithArg(Dictionary<string, object> source, string key, object value)
        {
            Dictionary<string, object> copy = new Dictionary<string, object>(source);
            copy[key] = value;
            return copy;
        }

        static bool ThrowsRpc(Action a)
        {
            try { a(); return false; }
            catch (RpcException) { return true; }
            catch { return false; }
        }

        static int FreePort()
        {
            TcpListener l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        static int HttpProbe(string url, string bearer, string headerName, string headerValue, string hostOverride, string json, out string body)
        {
            body = "";
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "POST";
                req.Proxy = null;
                req.Timeout = 5000;
                req.ReadWriteTimeout = 5000;
                req.KeepAlive = false;
                if (hostOverride != null) req.Host = hostOverride;
                if (bearer != null) req.Headers["Authorization"] = "Bearer " + bearer;
                if (headerName != null) req.Headers[headerName] = headerValue;
                byte[] buf = Encoding.UTF8.GetBytes(json);
                req.ContentType = "application/json; charset=utf-8";
                req.ContentLength = buf.Length;
                using (Stream s = req.GetRequestStream()) s.Write(buf, 0, buf.Length);
                using (HttpWebResponse r = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                {
                    body = sr.ReadToEnd();
                    return (int)r.StatusCode;
                }
            }
            catch (WebException we)
            {
                HttpWebResponse r = we.Response as HttpWebResponse;
                if (r != null)
                {
                    try
                    {
                        using (StreamReader sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8)) body = sr.ReadToEnd();
                    }
                    catch { }
                    int code = (int)r.StatusCode;
                    try { r.Close(); } catch { }
                    return code;
                }
                body = we.Status + "：" + we.Message;
                return 0;
            }
            catch (Exception ex)
            {
                body = ex.GetType().Name + "：" + ex.Message;
                return 0;
            }
        }

        /// <summary>
        /// 自检：不依赖 GUI、不启动真实引擎。返回失败数；每项结果通过 check(ok, name) 报告。
        /// 覆盖 token 常量时间比较、Host/Origin 判定、尺寸/输出名/refs 校验、白名单工具表、
        /// 请求体上限预拒绝，以及一次真实回环 HTTP 握手（401 / initialize / tools/list / 未知方法/工具 / Origin / Host）。
        /// </summary>
        public static int SelfTest(Action<bool, string> check)
        {
            int failures = 0;
            Action<bool, string> report = delegate(bool ok, string name)
            {
                if (!ok) failures++;
                if (check != null) { try { check(ok, name); } catch { } }
            };

            // 1. token 常量时间比较
            report(FixedTimeEquals("abc123", "abc123"), "MCP token 相同判等");
            report(!FixedTimeEquals("abc123", "abc124"), "MCP token 不同判不等");
            report(!FixedTimeEquals("abc123", "abc12"), "MCP token 长度不同判不等");
            report(!FixedTimeEquals(null, "abc"), "MCP token 空值判不等");

            // 2. Host 头
            report(IsAllowedHostHeader("127.0.0.1:8766"), "MCP Host 允许 127.0.0.1:port");
            report(IsAllowedHostHeader("localhost"), "MCP Host 允许 localhost");
            report(IsAllowedHostHeader("LOCALHOST:1"), "MCP Host 大小写不敏感");
            report(!IsAllowedHostHeader("evil.example"), "MCP Host 拒绝外部域名");
            report(!IsAllowedHostHeader("127.0.0.1.evil.example"), "MCP Host 拒绝前缀伪装");
            report(!IsAllowedHostHeader("localhost@evil.example"), "MCP Host 拒绝 userinfo 伪装");
            report(!IsAllowedHostHeader(""), "MCP Host 拒绝空值");

            // 3. 输出文件名
            report(ValidateOutputName("out.mp4") == null, "MCP 输出名普通文件名通过");
            report(ValidateOutputName("../evil.mp4") != null, "MCP 输出名拒绝 ..");
            report(ValidateOutputName("..\\evil.mp4") != null, "MCP 输出名拒绝 ..\\");
            report(ValidateOutputName("C:\\evil.mp4") != null, "MCP 输出名拒绝绝对路径/盘符");
            report(ValidateOutputName("C:evil.mp4") != null, "MCP 输出名拒绝盘符相对路径");
            report(ValidateOutputName("/tmp/evil.mp4") != null, "MCP 输出名拒绝斜杠路径");
            report(ValidateOutputName("a\\b.mp4") != null, "MCP 输出名拒绝子目录");
            report(ValidateOutputName("CON.mp4") != null, "MCP 输出名拒绝保留设备名");
            report(ValidateOutputName("") != null, "MCP 输出名拒绝空名");

            // 请求体超限：声明 Content-Length > 64MB 时直接预拒绝（不分配 64MB 内存）
            bool tooLarge;
            byte[] overBody = ReadBodyLimited(new MemoryStream(new byte[8]), (long)MaxBodyBytes + 1L, out tooLarge);
            report(tooLarge && overBody == null, "MCP 请求体超过 64MB 预拒绝");

            // 4. 参数与路径（用临时目录做真实文件存在性检查）
            string tempRoot = Path.Combine(Path.GetTempPath(), "tela_mcp_selftest_" + Guid.NewGuid().ToString("N"));
            string refsDir = Path.Combine(tempRoot, "refs");
            string outDir = Path.Combine(tempRoot, "out");
            string inside = Path.Combine(refsDir, "ref.png");
            string outside = Path.Combine(tempRoot, "outside.png");
            try
            {
                Directory.CreateDirectory(refsDir);
                Directory.CreateDirectory(outDir);
                File.WriteAllBytes(inside, new byte[] { 1, 2, 3 });
                File.WriteAllBytes(outside, new byte[] { 1, 2, 3 });

                McpServer probe = new McpServer(1, "selftest-token-0123456789", "http://127.0.0.1:1", outDir, new List<string> { refsDir });

                report(probe.ResolveRefPath(inside, 0) == Path.GetFullPath(inside), "MCP refs 允许根目录内存在的文件");
                report(ThrowsRpc(delegate { probe.ResolveRefPath(outside, 0); }), "MCP refs 拒绝根目录外文件");
                report(ThrowsRpc(delegate { probe.ResolveRefPath(Path.Combine(refsDir, "missing.png"), 0); }), "MCP refs 拒绝不存在文件");
                report(ThrowsRpc(delegate { probe.ResolveRefPath("refs\\ref.png", 0); }), "MCP refs 拒绝相对路径");

                Dictionary<string, object> okVideo = new Dictionary<string, object>();
                okVideo["prompt"] = "a cat";
                okVideo["size"] = "832x480";
                okVideo["frames"] = 39;
                okVideo["steps"] = 8;
                okVideo["cfg"] = 1.5;
                okVideo["refs"] = new object[] { inside };

                Dictionary<string, object> payload = probe.BuildVideoRequest(okVideo);
                report(payload.ContainsKey("prompt") && payload.ContainsKey("refs") && payload.ContainsKey("size"), "MCP 视频请求包含已给字段");
                report(!payload.ContainsKey("options") && !payload.ContainsKey("quant") && !payload.ContainsKey("vram_budget"), "MCP 视频请求不带非白名单字段");
                report(payload.ContainsKey("prompt_neg") && Convert.ToString(payload["prompt_neg"]) == Core.DefaultPromptNeg, "MCP 视频 CFG>1 自动补默认反向词");
                Dictionary<string, object> lowCfgVideo = WithArg(okVideo, "cfg", 1.0);
                report(!probe.BuildVideoRequest(lowCfgVideo).ContainsKey("prompt_neg"), "MCP 视频 CFG=1 不发反向词");

                report(ThrowsRpc(delegate { probe.BuildVideoRequest(WithArg(okVideo, "frames", 0)); }), "MCP 拒绝 frames=0");
                report(ThrowsRpc(delegate { probe.BuildVideoRequest(WithArg(okVideo, "frames", 2001)); }), "MCP 拒绝 frames=2001");
                report(ThrowsRpc(delegate { probe.BuildVideoRequest(WithArg(okVideo, "steps", 0)); }), "MCP 拒绝 steps=0");
                report(ThrowsRpc(delegate { probe.BuildVideoRequest(WithArg(okVideo, "steps", 101)); }), "MCP 拒绝 steps=101");
                report(ThrowsRpc(delegate { probe.BuildVideoRequest(WithArg(okVideo, "cfg", 20.5)); }), "MCP 拒绝 cfg=20.5");
                report(ThrowsRpc(delegate { probe.BuildVideoRequest(WithArg(okVideo, "cfg", -0.1)); }), "MCP 拒绝 cfg=-0.1");
                report(ThrowsRpc(delegate { probe.BuildVideoRequest(WithArg(okVideo, "size", "830x480")); }), "MCP 拒绝非 32 倍数的 size");
                report(ThrowsRpc(delegate { probe.BuildVideoRequest(WithArg(okVideo, "size", "832X480")); }), "MCP 拒绝大写 X 的 size");
                report(ThrowsRpc(delegate { probe.BuildVideoRequest(WithArg(okVideo, "size", "0x32")); }), "MCP 拒绝零宽度 size");
                report(ThrowsRpc(delegate { probe.BuildVideoRequest(WithArg(okVideo, "preview", "maybe")); }), "MCP 拒绝非法 preview");
                report(ThrowsRpc(delegate { probe.BuildVideoRequest(WithArg(okVideo, "quant", "q4")); }), "MCP 拒绝多余键 quant");
                report(ThrowsRpc(delegate { probe.BuildVideoRequest(WithArg(okVideo, "prompt", "")); }), "MCP 拒绝空 prompt");
                report(ThrowsRpc(delegate { probe.BuildVideoRequest(WithArg(okVideo, "prompt", 123)); }), "MCP 拒绝非字符串 prompt");
                report(ThrowsRpc(delegate { probe.BuildVideoRequest(WithArg(okVideo, "refs", outside)); }), "MCP 拒绝 refs 越界路径");
                report(ThrowsRpc(delegate { probe.BuildVideoRequest(WithArg(okVideo, "refs", "not-an-array")); }), "MCP 拒绝非数组 refs");
                object[] manyRefs = new object[MaxRefs + 1];
                for (int i = 0; i < manyRefs.Length; i++) manyRefs[i] = inside;
                report(ThrowsRpc(delegate { probe.BuildVideoRequest(WithArg(okVideo, "refs", manyRefs)); }), "MCP 拒绝超过 16 个 refs");

                bool useEdits;
                string fileName;
                Dictionary<string, object> okImage = new Dictionary<string, object>();
                okImage["prompt"] = "a cat";
                okImage["size"] = "832x480";
                okImage["steps"] = 8;
                okImage["cfg"] = 1.5;
                Dictionary<string, object> imgPayload = probe.BuildImageRequest(okImage, out useEdits, out fileName);
                report(!useEdits && imgPayload.ContainsKey("response_format") && imgPayload.ContainsKey("output_format"), "MCP 图片请求默认走 generations 且带 b64_json/png");
                report(imgPayload.ContainsKey("prompt_neg") && Convert.ToString(imgPayload["prompt_neg"]) == Core.DefaultPromptNeg, "MCP 图片 CFG>1 自动补默认反向词");
                Dictionary<string, object> lowCfgImage = WithArg(okImage, "cfg", 1.0);
                bool lowUseEdits; string lowFile;
                report(!probe.BuildImageRequest(lowCfgImage, out lowUseEdits, out lowFile).ContainsKey("prompt_neg"), "MCP 图片 CFG=1 不发反向词");
                Dictionary<string, object> imgRefs = new Dictionary<string, object>();
                imgRefs["prompt"] = "edit it";
                imgRefs["refs"] = new object[] { inside };
                probe.BuildImageRequest(imgRefs, out useEdits, out fileName);
                report(useEdits, "MCP 图片请求带 refs 走 edits");
                report(ThrowsRpc(delegate { Dictionary<string, object> bad = new Dictionary<string, object>(); bad["prompt"] = "x"; bad["filename"] = "..\\evil.png"; bool u; string f; probe.BuildImageRequest(bad, out u, out f); }), "MCP 图片输出名含 .. 被拒");
                report(ThrowsRpc(delegate { Dictionary<string, object> bad = new Dictionary<string, object>(); bad["prompt"] = "x"; bad["filename"] = "C:\\evil.png"; bool u; string f; probe.BuildImageRequest(bad, out u, out f); }), "MCP 图片输出名含盘符被拒");

                List<object> tools = BuildToolList();
                bool namesOk = tools.Count == KnownTools.Length;
                if (namesOk)
                {
                    for (int i = 0; i < KnownTools.Length; i++)
                    {
                        bool found = false;
                        for (int j = 0; j < tools.Count; j++)
                        {
                            Dictionary<string, object> t = tools[j] as Dictionary<string, object>;
                            if (t != null && (string)t["name"] == KnownTools[i]) { found = true; break; }
                        }
                        if (!found) { namesOk = false; break; }
                    }
                }
                report(namesOk, "MCP tools/list 恰好包含 8 个白名单工具");

                // 5. 回环 HTTP 实测（端口用临时空闲端口）
                int livePort = FreePort();
                McpServer live = null;
                string url = "http://127.0.0.1:" + livePort.ToString(CultureInfo.InvariantCulture) + "/mcp";
                string token = "selftest-token-0123456789";
                string body;
                int st;
                try
                {
                    live = new McpServer(livePort, token, "http://127.0.0.1:1", outDir, new List<string> { refsDir });
                    live.Start();
                    report(live.IsRunning, "MCP 回环监听启动");

                    st = HttpProbe(url, null, null, null, null, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}", out body);
                    report(st == 401, "MCP 无 token 返回 401");
                    st = HttpProbe(url, "wrong-token", null, null, null, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}", out body);
                    report(st == 401, "MCP 错 token 返回 401");
                    st = HttpProbe(url, token, null, null, null, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\"}}", out body);
                    report(st == 200 && body.IndexOf("\"serverInfo\"", StringComparison.Ordinal) >= 0, "MCP initialize 握手成功");
                    st = HttpProbe(url, null, "x-api-key", token, null, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}", out body);
                    report(st == 200 && body.IndexOf("\"result\"", StringComparison.Ordinal) >= 0, "MCP x-api-key 认证成功");
                    st = HttpProbe(url, token, "Origin", "http://evil.example", null, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}", out body);
                    report(st == 403, "MCP 带 Origin 返回 403");
                    st = HttpProbe(url, token, null, null, "evil.example", "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}", out body);
                    report(st == 403, "MCP 伪造 Host 返回 403");
                    st = HttpProbe(url, token, null, null, null, "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}", out body);
                    report(st == 200 && body.IndexOf("tela_submit_video", StringComparison.Ordinal) >= 0, "MCP tools/list 返回白名单");
                    st = HttpProbe(url, token, null, null, null, "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"nope\"}", out body);
                    report(st == 200 && body.IndexOf("-32601", StringComparison.Ordinal) >= 0, "MCP 未知方法返回 -32601");
                    st = HttpProbe(url, token, null, null, null, "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"tools/call\",\"params\":{\"name\":\"tela_nope\",\"arguments\":{}}}", out body);
                    report(st == 200 && body.IndexOf("-32602", StringComparison.Ordinal) >= 0, "MCP 未知工具返回 -32602");
                    st = HttpProbe(url, token, null, null, null, "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}", out body);
                    report(st == 202 && body.Length == 0, "MCP 通知返回 202 无响应体");
                }
                catch (Exception ex)
                {
                    report(false, "MCP 回环 HTTP 测试异常：" + ex.Message);
                }
                finally
                {
                    if (live != null) { try { live.Stop(); } catch { } }
                }
            }
            catch (Exception ex)
            {
                report(false, "MCP SelfTest 异常：" + ex.GetType().Name + "：" + ex.Message);
            }
            finally
            {
                try { if (File.Exists(inside)) File.Delete(inside); } catch { }
                try { if (File.Exists(outside)) File.Delete(outside); } catch { }
                try { if (Directory.Exists(refsDir)) Directory.Delete(refsDir, true); } catch { }
                try { if (Directory.Exists(outDir)) Directory.Delete(outDir, true); } catch { }
                try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
            }
            return failures;
        }
    }
}
