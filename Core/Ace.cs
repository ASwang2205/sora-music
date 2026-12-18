using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Sora {
    // Local-only client for the ACE Music HTTP service. No external packages, no browser, no stdout.
    public sealed class Ace {
        const int NormalTimeoutMs = 15000;
        const int GenerateTimeoutMs = 30000;
        const int EventsTimeoutMs = 20000;
        const int GetDeadlineMs = 60000;
        const int ExportRequestTimeoutMs = 300000;
        const int ExportDeadlineMs = 300000;
        const int ListPageTimeoutMs = 15000;
        const int ListMaxPages = 16;
        const int EventPageSize = 256;
        const int EventMaxPages = 256;
        const long MaxJsonBytes = 32L * 1024 * 1024;
        const int DefaultListLimit = 20;

        readonly string _base;
        readonly string _exports;

        public Ace(string baseUrl, string exports) {
            _base = NormalizeBaseUrl(baseUrl);
            _exports = NormalizeExports(exports);
            try {
                ServicePoint point = ServicePointManager.FindServicePoint(new Uri(_base + "/"));
                point.Expect100Continue = false;
                if (point.ConnectionLimit < 64) point.ConnectionLimit = 64;
            } catch (Exception) { }
        }

        public Map Invoke(string operation, Map args) {
            if (operation == null) throw new ArgumentException("操作名称不能为空");
            if (args == null) throw new ArgumentException("参数表不能为空，请传入字典（无参数时传空字典）");
            switch (operation) {
                case "status":
                    RejectUnknown(args, new string[0]);
                    return Status();
                case "list":
                    RejectUnknown(args, new string[] { "limit" });
                    return ListSessions(args);
                case "generate":
                    RejectUnknown(args, new string[] { "caption", "lyrics", "duration", "seed", "abc", "instrumental" });
                    return Generate(args);
                case "get":
                    RejectUnknown(args, new string[] { "id" });
                    return Get(RequiredId(args));
                case "cancel":
                    RejectUnknown(args, new string[] { "id" });
                    return Cancel(RequiredId(args));
                case "export":
                    RejectUnknown(args, new string[] { "id", "format" });
                    return Export(RequiredId(args), RequiredString(args, "format"));
                default:
                    throw new ArgumentException("不支持的操作：" + operation + "（支持 status、list、generate、get、cancel、export）");
            }
        }

        // ---- operations ----

        Map Status() {
            Map info = RequestJson("GET", "/api/info", null, NormalTimeoutMs);
            Map result = new Map();
            foreach (KeyValuePair<string, object> pair in info) result[pair.Key] = pair.Value;

            string state = null;
            object value;
            if (info.TryGetValue("readiness", out value)) state = value as string;
            if (string.IsNullOrEmpty(state) && info.TryGetValue("state", out value)) state = value as string;
            if (string.IsNullOrEmpty(state)) state = "unknown";
            state = state.Trim();
            if (state.Length == 0) state = "unknown";

            object[] running = RawArray(info, "running");
            object[] queued = RawArray(info, "queued");

            // The service's own busy flag only tracks running jobs; queued jobs make it busy here too.
            bool busy = running.Length > 0 || queued.Length > 0;
            if (info.TryGetValue("busy", out value) && value is bool && (bool)value) busy = true;

            string device = "";
            if (info.TryGetValue("audio_device", out value) && value is string) device = (string)value;

            result["state"] = state;
            result["busy"] = busy;
            result["audio_device"] = device;
            result["running"] = running;
            result["queued"] = queued;
            return result;
        }

        Map ListSessions(Map args) {
            int limit = DefaultListLimit;
            object value;
            if (args.TryGetValue("limit", out value)) {
                long number;
                if (value == null || !TryToInt64(value, out number)) throw new ArgumentException("参数 limit 必须是整数");
                if (number < 1 || number > 100) throw new ArgumentException("参数 limit 必须在 1 到 100 之间");
                limit = (int)number;
            }

            List<object> sessions = new List<object>();
            int offset = 0;
            bool more = false;
            int pages = 0;
            while (sessions.Count < limit) {
                if (pages >= ListMaxPages) { more = true; break; }
                pages++;
                string path = "/api/sessions?offset=" + offset.ToString(CultureInfo.InvariantCulture);
                Map page = RequestJson("GET", path, null, ListPageTimeoutMs);
                object[] rows = Rows(page, "sessions");
                bool pageMore = false;
                if (page.TryGetValue("more", out value) && value != null) {
                    if (!(value is bool)) throw new InvalidOperationException("ACE Music 服务返回的 more 字段格式异常。");
                    pageMore = (bool)value;
                }
                int accepted = 0;
                for (int i = 0; i < rows.Length; i++) {
                    Map row = rows[i] as Map;
                    if (row == null) throw new InvalidOperationException("ACE Music 服务返回的会话记录格式异常。");
                    if (sessions.Count < limit) {
                        // The serializer yields decimal for fractional JSON numbers; keep seconds a double like get().
                        object secondsValue;
                        if (row.TryGetValue("seconds", out secondsValue)) {
                            double seconds;
                            if (TryToDouble(secondsValue, out seconds)) row["seconds"] = seconds;
                        }
                        sessions.Add(row);
                        accepted++;
                    }
                }
                if (accepted < rows.Length) { more = true; break; }
                if (!pageMore || rows.Length == 0) { more = false; break; }
                offset += rows.Length;
                more = true;
            }

            Map result = new Map();
            result["sessions"] = sessions.ToArray();
            result["more"] = more;
            return result;
        }

        Map Generate(Map args) {
            string caption = RequiredString(args, "caption");
            caption = caption.Trim();
            if (caption.Length == 0) throw new ArgumentException("参数 caption 不能为空");

            Map body = new Map();
            body["caption"] = caption;

            bool hasLyrics = false;
            string lyrics = null;
            object value;
            if (args.TryGetValue("lyrics", out value)) {
                lyrics = value as string;
                if (lyrics == null) throw new ArgumentException("参数 lyrics 必须是字符串");
                hasLyrics = true;
            }

            int duration;
            if (TryGetInt(args, "duration", 5, 600, out duration)) body["duration"] = duration;
            int seed;
            if (TryGetInt(args, "seed", 0, 2147483647, out seed)) body["seed"] = seed;
            bool abc;
            if (TryGetBool(args, "abc", out abc)) body["abc"] = abc;

            // The service has no instrumental switch: empty lyrics (or only section tags) is how it makes one.
            bool instrumental;
            if (TryGetBool(args, "instrumental", out instrumental)) {
                if (instrumental) body["lyrics"] = "";
                else if (hasLyrics) body["lyrics"] = lyrics.Trim();
            } else if (hasLyrics) {
                body["lyrics"] = lyrics.Trim();
            }

            Map reply = RequestJson("POST", "/api/sessions", body, GenerateTimeoutMs);
            object idValue;
            if (!reply.TryGetValue("id", out idValue) || !(idValue is string) || ((string)idValue).Length == 0)
                throw new InvalidOperationException("ACE Music 服务返回的生成结果缺少 id。");
            return reply;
        }

        Map Get(string id) {
            string safeId = Uri.EscapeDataString(id);
            Map session = RequestJson("GET", "/api/sessions/" + safeId, null, NormalTimeoutMs);

            string status = null;
            string errorMessage = null;
            object eventSeed = null;
            Map metadata = null;
            long maxAudioEnd = 0;
            int seen = 0;
            int pages = 0;
            Stopwatch clock = Stopwatch.StartNew();
            bool done = false;
            while (!done) {
                if (pages >= EventMaxPages || clock.ElapsedMilliseconds > GetDeadlineMs)
                    throw new InvalidOperationException("读取会话事件超时，请稍后重试。");
                pages++;
                string path = "/api/sessions/" + safeId + "/events?since=" + seen.ToString(CultureInfo.InvariantCulture);
                Map page = RequestJson("GET", path, null, EventsTimeoutMs);
                object value;
                if (page.TryGetValue("status", out value) && value is string) status = (string)value;
                object[] events = Rows(page, "events");
                for (int i = 0; i < events.Length; i++) {
                    Map ev = events[i] as Map;
                    if (ev == null) throw new InvalidOperationException("ACE Music 服务返回的事件格式异常。");
                    string kind = null;
                    if (ev.TryGetValue("event", out value)) kind = value as string;
                    if (ev.TryGetValue("seed", out value) && value != null) eventSeed = value;
                    if (kind == "error") {
                        if (ev.TryGetValue("message", out value) && value is string) {
                            string message = (string)value;
                            if (message.Length > 0) errorMessage = message;
                        } else if (value != null) {
                            errorMessage = Convert.ToString(value, CultureInfo.InvariantCulture);
                        } else {
                            errorMessage = "ACE Music 报告了未知错误。";
                        }
                    } else if (kind == "audio") {
                        long end;
                        if (ev.TryGetValue("end", out value) && TryToInt64(value, out end) && end > maxAudioEnd) maxAudioEnd = end;
                    } else if (kind == "metadata") {
                        if (ev.TryGetValue("metadata", out value)) {
                            Map m = value as Map;
                            if (m != null) metadata = m;
                        }
                    }
                }
                if (events.Length < EventPageSize) done = true;
                else seen += events.Length;
            }

            Map options = null;
            object optionsValue;
            if (session.TryGetValue("options", out optionsValue)) options = optionsValue as Map;
            if (options == null) options = new Map();
            Map song = null;
            object songValue;
            if (session.TryGetValue("song", out songValue)) song = songValue as Map;
            if (song == null) song = new Map();

            object statusValue;
            if (status == null && session.TryGetValue("status", out statusValue) && statusValue is string) status = (string)statusValue;
            if (status == null) throw new InvalidOperationException("ACE Music 服务返回的会话缺少 status。");

            Map result = new Map();
            foreach (KeyValuePair<string, object> pair in session) result[pair.Key] = pair.Value;
            result["id"] = id;
            result["status"] = status;
            result["seconds"] = RoundSeconds(maxAudioEnd);

            string title = "";
            object titleValue;
            if (song.TryGetValue("title", out titleValue) && titleValue is string) title = (string)titleValue;
            result["title"] = title;

            string caption = "";
            object captionValue;
            if (options.TryGetValue("caption", out captionValue) && captionValue is string) {
                caption = (string)captionValue;
            } else if (metadata != null) {
                if (metadata.TryGetValue("caption", out captionValue) && captionValue is string) caption = (string)captionValue;
            }
            result["caption"] = caption;

            string lyrics = "";
            object lyricsValue;
            if (options.TryGetValue("lyrics", out lyricsValue) && lyricsValue is string) lyrics = (string)lyricsValue;
            result["lyrics"] = lyrics;
            result["instrumental"] = String.IsNullOrWhiteSpace(lyrics) || lyrics.Trim()=="[Instrumental]";
            object scoreFlag;
            if(options.TryGetValue("abc",out scoreFlag) && scoreFlag is bool)result["abc"]=scoreFlag;

            object seedValue;
            if (options.TryGetValue("seed", out seedValue) && seedValue != null) result["seed"] = seedValue;
            else result["seed"] = eventSeed;

            object durationValue = null;
            object optionsDuration;
            if (options.TryGetValue("duration", out optionsDuration) && optionsDuration != null) {
                durationValue = optionsDuration;
            } else if (metadata != null) {
                object metaDuration;
                if (metadata.TryGetValue("duration", out metaDuration) && metaDuration != null) durationValue = metaDuration;
            }
            result["duration"] = durationValue;

            if (!string.IsNullOrEmpty(errorMessage)) result["error"] = errorMessage;
            else if (status == "failed") result["error"] = "生成失败（ACE Music 未提供错误信息）。";
            return result;
        }

        Map Cancel(string id) {
            string path = "/api/sessions/" + Uri.EscapeDataString(id) + "/stop";
            return RequestJson("POST", path, new Map(), NormalTimeoutMs);
        }

        Map Export(string id, string format) {
            if (format == null || (format != "wav" && format != "flac" && format != "mp3" && format != "abc"))
                throw new ArgumentException("参数 format 必须是 wav、flac、mp3 或 abc 之一");
            try {
                Directory.CreateDirectory(_exports);
            } catch (Exception ex) {
                throw new InvalidOperationException("无法准备导出目录：" + _exports + "（" + ex.Message + "）", ex);
            }

            string safeId = Uri.EscapeDataString(id);
            string temp = Path.Combine(_exports, ".sora-" + id + "-" + Guid.NewGuid().ToString("N") + ".part");
            bool published = false;
            try {
                if (format == "abc") {
                    Map score = RequestJson("POST", "/api/sessions/" + safeId + "/score", new Map(), ExportRequestTimeoutMs);
                    object abcValue;
                    string abc = null;
                    if (score.TryGetValue("abc", out abcValue)) abc = abcValue as string;
                    if (string.IsNullOrEmpty(abc)) throw new InvalidOperationException("该歌曲没有可导出的 ABC 曲谱。");
                    WriteNewFile(temp, Encoding.UTF8.GetBytes(abc));
                } else {
                    DownloadToFile("/api/sessions/" + safeId + "/" + format, temp);
                }
                string path = Publish(temp, id, format);
                published = true;
                Map result = new Map();
                result["path"] = path;
                return result;
            } finally {
                if (!published) {
                    try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception) { }
                }
            }
        }

        // ---- export helpers ----

        void DownloadToFile(string path, string temp) {
            HttpWebRequest request = CreateRequest("GET", path, ExportRequestTimeoutMs);
            request.Accept = "*/*";
            using (HttpWebResponse response = Send(request)) {
                int code = (int)response.StatusCode;
                if (code >= 300 && code < 400)
                    throw new InvalidOperationException("ACE Music 服务返回了重定向（HTTP " + code + "），已拒绝跟随。");
                if (code >= 400) {
                    string errorText = ReadBodyText(response);
                    bool install;
                    string detail = ExtractError(errorText, out install);
                    throw HttpError(code, detail, install, path, response.StatusDescription);
                }
                if (code < 200 || code >= 300)
                    throw new InvalidOperationException("ACE Music 服务返回了意外状态（HTTP " + code + "）。");
                string contentType = response.ContentType ?? "";
                if (contentType.IndexOf("json", StringComparison.OrdinalIgnoreCase) >= 0) {
                    bool install;
                    string detail = ExtractError(ReadBodyText(response), out install);
                    throw new InvalidOperationException("ACE Music 返回了错误信息而不是音频：" + (detail ?? "未知错误"));
                }
                Stopwatch clock = Stopwatch.StartNew();
                Stream input = null;
                FileStream output = null;
                try {
                    input = response.GetResponseStream();
                    if (input == null) throw new InvalidOperationException("ACE Music 服务没有返回音频内容。");
                    try {
                        output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.SequentialScan);
                    } catch (Exception ex) {
                        if (ex is IOException || ex is UnauthorizedAccessException)
                            throw new InvalidOperationException("无法写入导出文件：" + ex.Message, ex);
                        throw;
                    }
                    byte[] buffer = new byte[65536];
                    long total = 0;
                    while (true) {
                        int read;
                        try {
                            read = input.Read(buffer, 0, buffer.Length);
                        } catch (Exception ex) {
                            if (ex is IOException || ex is WebException)
                                throw new InvalidOperationException("读取 ACE Music 音频响应失败：" + ex.Message, ex);
                            throw;
                        }
                        if (read <= 0) break;
                        output.Write(buffer, 0, read);
                        total += read;
                        if (clock.ElapsedMilliseconds > ExportDeadlineMs)
                            throw new InvalidOperationException("下载音频超时，请稍后重试。");
                    }
                    if (total == 0) throw new InvalidOperationException("ACE Music 服务返回了空的音频文件。");
                    output.Flush(true);
                } finally {
                    if (input != null) { try { input.Dispose(); } catch (Exception) { } }
                    if (output != null) { try { output.Dispose(); } catch (Exception) { } }
                }
            }
        }

        static void WriteNewFile(string path, byte[] bytes) {
            try {
                using (FileStream stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
            } catch (IOException ex) {
                throw new InvalidOperationException("无法写入导出文件：" + ex.Message, ex);
            } catch (UnauthorizedAccessException ex) {
                throw new InvalidOperationException("没有权限写入导出文件：" + ex.Message, ex);
            }
        }

        string Publish(string temp, string id, string format) {
            string prefix = _exports;
            if (!prefix.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                prefix += Path.DirectorySeparatorChar;
            for (int n = 1; n <= 10000; n++) {
                string name = n == 1
                    ? id + "." + format
                    : id + "-" + n.ToString(CultureInfo.InvariantCulture) + "." + format;
                string target = Path.GetFullPath(Path.Combine(_exports, name));
                if (!target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("导出路径超出了导出目录。");
                if (File.Exists(target) || Directory.Exists(target)) continue;
                try {
                    File.Move(temp, target);
                    return target;
                } catch (IOException) {
                    if (File.Exists(target) || Directory.Exists(target)) continue;
                    throw new InvalidOperationException("无法写入导出文件：" + target);
                } catch (UnauthorizedAccessException ex) {
                    throw new InvalidOperationException("没有权限写入导出文件：" + target + "（" + ex.Message + "）", ex);
                }
            }
            throw new InvalidOperationException("导出目录中的同名文件过多，无法生成新的文件名。");
        }

        // ---- HTTP ----

        HttpWebRequest CreateRequest(string method, string path, int timeoutMs) {
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(new Uri(_base + path));
            request.Method = method;
            request.AllowAutoRedirect = false;
            request.Proxy = null;
            request.Timeout = timeoutMs;
            request.ReadWriteTimeout = timeoutMs;
            request.KeepAlive = true;
            request.Accept = "application/json";
            request.UserAgent = "SoraMusic/1.0";
            return request;
        }

        HttpWebResponse Send(HttpWebRequest request) {
            try {
                return (HttpWebResponse)request.GetResponse();
            } catch (WebException ex) {
                HttpWebResponse response = ex.Response as HttpWebResponse;
                if (response != null) return response;
                throw Translate(ex);
            }
        }

        InvalidOperationException Translate(WebException ex) {
            string message;
            switch (ex.Status) {
                case WebExceptionStatus.ConnectFailure:
                    message = "无法连接 ACE Music 服务（" + _base + "），请确认服务已启动。";
                    break;
                case WebExceptionStatus.Timeout:
                    message = "连接 ACE Music 服务超时（" + _base + "）。";
                    break;
                case WebExceptionStatus.NameResolutionFailure:
                case WebExceptionStatus.ProxyNameResolutionFailure:
                    message = "无法解析 ACE Music 服务地址（" + _base + "）。";
                    break;
                case WebExceptionStatus.ConnectionClosed:
                case WebExceptionStatus.ReceiveFailure:
                case WebExceptionStatus.SendFailure:
                case WebExceptionStatus.KeepAliveFailure:
                    message = "与 ACE Music 服务的连接中断（" + _base + "）。";
                    break;
                case WebExceptionStatus.TrustFailure:
                case WebExceptionStatus.SecureChannelFailure:
                    message = "无法与 ACE Music 服务建立安全连接（" + _base + "）。";
                    break;
                default:
                    message = "与 ACE Music 服务通信失败（" + _base + "）：" + (ex.Message ?? ex.Status.ToString());
                    break;
            }
            return new InvalidOperationException(message, ex);
        }

        Map RequestJson(string method, string path, Map body, int timeoutMs) {
            HttpWebRequest request = CreateRequest(method, path, timeoutMs);
            if (body != null) {
                string json;
                try {
                    json = new JavaScriptSerializer().Serialize(body);
                } catch (Exception ex) {
                    throw new InvalidOperationException("无法序列化 ACE Music 请求：" + ex.Message, ex);
                }
                byte[] bytes = Encoding.UTF8.GetBytes(json);
                request.ContentType = "application/json; charset=utf-8";
                request.ContentLength = bytes.Length;
                try {
                    using (Stream stream = request.GetRequestStream()) stream.Write(bytes, 0, bytes.Length);
                } catch (WebException ex) {
                    throw Translate(ex);
                } catch (IOException ex) {
                    throw new InvalidOperationException("向 ACE Music 服务发送请求失败（" + _base + "）：" + ex.Message, ex);
                }
            }

            using (HttpWebResponse response = Send(request)) {
                int code = (int)response.StatusCode;
                string text = ReadBodyText(response);
                if (code >= 300 && code < 400)
                    throw new InvalidOperationException("ACE Music 服务返回了重定向（HTTP " + code + "），已拒绝跟随。");
                if (code >= 400) {
                    bool install;
                    string detail = ExtractError(text, out install);
                    throw HttpError(code, detail, install, path, response.StatusDescription);
                }
                if (code < 200 || code >= 300)
                    throw new InvalidOperationException("ACE Music 服务返回了意外状态（HTTP " + code + "）。");
                if (text.Length == 0) throw new InvalidOperationException("ACE Music 服务返回了空响应。");
                object parsed;
                try {
                    parsed = new JavaScriptSerializer().DeserializeObject(text);
                } catch (Exception ex) {
                    throw new InvalidOperationException("ACE Music 服务返回了无法解析的响应。", ex);
                }
                Map map = parsed as Map;
                if (map == null) throw new InvalidOperationException("ACE Music 服务返回了无法识别的响应格式。");
                return map;
            }
        }

        static InvalidOperationException HttpError(int code, string detail, bool install, string path, string description) {
            string message;
            switch (code) {
                case 400:
                    message = "ACE Music 拒绝了请求（HTTP 400）" + Detail(detail);
                    break;
                case 403:
                    message = "ACE Music 仅接受本机请求（HTTP 403）" + Detail(detail);
                    break;
                case 404:
                    message = "ACE Music 未找到请求的资源（HTTP 404）" + Detail(detail ?? path);
                    break;
                case 409:
                    if (install) message = "该歌曲没有可导出的曲谱，且未安装 SheetSage2，无法导出 ABC 曲谱。";
                    else message = "ACE Music 当前无法执行该操作（HTTP 409）" + Detail(detail);
                    break;
                case 502:
                    message = "ACE Music 模型进程失败（HTTP 502）" + Detail(detail);
                    break;
                case 503:
                    message = "ACE Music 模型尚未就绪或进程已退出（HTTP 503）" + Detail(detail);
                    break;
                default:
                    message = "ACE Music 请求失败（HTTP " + code + "）" + Detail(detail ?? description);
                    break;
            }
            return new InvalidOperationException(message.Trim());
        }

        static string Detail(string detail) {
            if (string.IsNullOrEmpty(detail)) return "";
            return "：" + detail;
        }

        static string ExtractError(string text, out bool install) {
            install = false;
            if (string.IsNullOrEmpty(text)) return null;
            string trimmed = text.Trim();
            if (trimmed.Length == 0) return null;
            if (trimmed.StartsWith("{", StringComparison.Ordinal)) {
                try {
                    Map body = new JavaScriptSerializer().DeserializeObject(trimmed) as Map;
                    if (body != null) {
                        object value;
                        if (body.TryGetValue("install", out value) && value is bool) install = (bool)value;
                        if (body.TryGetValue("error", out value) && value is string) {
                            string error = ((string)value).Trim();
                            if (error.Length > 0) return error;
                        }
                    }
                } catch (Exception) { }
            }
            string single = trimmed.Replace("\r", " ").Replace("\n", " ").Trim();
            if (single.Length > 300) single = single.Substring(0, 300) + "...";
            return single.Length > 0 ? single : null;
        }

        static string ReadBodyText(HttpWebResponse response) {
            byte[] bytes;
            using (Stream stream = response.GetResponseStream()) {
                if (stream == null) return "";
                using (MemoryStream buffer = new MemoryStream()) {
                    byte[] chunk = new byte[8192];
                    long total = 0;
                    int read;
                    while ((read = stream.Read(chunk, 0, chunk.Length)) > 0) {
                        total += read;
                        if (total > MaxJsonBytes) throw new InvalidOperationException("ACE Music 服务返回的响应过大。");
                        buffer.Write(chunk, 0, read);
                    }
                    bytes = buffer.ToArray();
                }
            }
            return Encoding.UTF8.GetString(bytes);
        }

        // ---- validation / conversion ----

        static string NormalizeBaseUrl(string baseUrl) {
            if (string.IsNullOrWhiteSpace(baseUrl)) throw new ArgumentException("baseUrl 不能为空");
            Uri uri;
            if (!Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out uri))
                throw new ArgumentException("baseUrl 必须是有效的 HTTP 地址");
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                throw new ArgumentException("baseUrl 仅支持 http 或 https");
            if (!string.IsNullOrEmpty(uri.UserInfo))
                throw new ArgumentException("baseUrl 不能包含用户名或密码");
            string host = uri.Host;
            if (host.StartsWith("[", StringComparison.Ordinal) && host.EndsWith("]", StringComparison.Ordinal))
                host = host.Substring(1, host.Length - 2);
            if (!(host == "localhost" || host == "127.0.0.1" || host == "::1"))
                throw new ArgumentException("baseUrl 只允许指向本机（localhost、127.0.0.1 或 ::1）");
            if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
                throw new ArgumentException("baseUrl 不能包含查询参数或片段");
            if (uri.AbsolutePath != "/" && uri.AbsolutePath.Length != 0)
                throw new ArgumentException("baseUrl 不能包含路径");
            return uri.GetLeftPart(UriPartial.Authority);
        }

        static string NormalizeExports(string exports) {
            if (string.IsNullOrWhiteSpace(exports)) throw new ArgumentException("exports 必须是有效的目录路径");
            string full;
            try {
                full = Path.GetFullPath(exports);
            } catch (Exception ex) {
                throw new ArgumentException("exports 不是有效的目录路径：" + ex.Message, ex);
            }
            if (full.Length > 3) full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (full.Length == 0) throw new ArgumentException("exports 必须是有效的目录路径");
            return full;
        }

        static void RejectUnknown(Map args, string[] allowed) {
            foreach (string key in args.Keys) {
                bool ok = false;
                for (int i = 0; i < allowed.Length; i++) {
                    if (allowed[i] == key) { ok = true; break; }
                }
                if (!ok) throw new ArgumentException("未知参数：" + key);
            }
        }

        static string RequiredString(Map args, string name) {
            object value;
            if (!args.TryGetValue(name, out value)) throw new ArgumentException("缺少必填参数：" + name);
            string text = value as string;
            if (text == null) throw new ArgumentException("参数 " + name + " 必须是字符串");
            return text;
        }

        static string RequiredId(Map args) {
            string id = RequiredString(args, "id");
            if (id.Length == 0 || id.Length > 64)
                throw new ArgumentException("参数 id 必须是 1 到 64 位的字母、数字、连字符或下划线");
            for (int i = 0; i < id.Length; i++) {
                char c = id[i];
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '-' || c == '_';
                if (!ok) throw new ArgumentException("参数 id 必须是 1 到 64 位的字母、数字、连字符或下划线");
            }
            if (IsReservedFileName(id)) throw new ArgumentException("参数 id 不能用作文件名");
            return id;
        }

        static bool IsReservedFileName(string name) {
            string upper = name.ToUpperInvariant();
            if (upper == "CON" || upper == "PRN" || upper == "AUX" || upper == "NUL") return true;
            if (upper.Length == 4 && (upper.StartsWith("COM", StringComparison.Ordinal) || upper.StartsWith("LPT", StringComparison.Ordinal))) {
                char digit = upper[3];
                if (digit >= '1' && digit <= '9') return true;
            }
            return false;
        }

        static bool TryGetInt(Map args, string name, int min, int max, out int result) {
            result = 0;
            object value;
            if (!args.TryGetValue(name, out value)) return false;
            long number;
            if (value == null || !TryToInt64(value, out number))
                throw new ArgumentException("参数 " + name + " 必须是整数");
            if (number < min || number > max)
                throw new ArgumentException("参数 " + name + " 必须在 " + min + " 到 " + max + " 之间");
            result = (int)number;
            return true;
        }

        static bool TryGetBool(Map args, string name, out bool result) {
            result = false;
            object value;
            if (!args.TryGetValue(name, out value)) return false;
            if (!(value is bool)) throw new ArgumentException("参数 " + name + " 必须是布尔值");
            result = (bool)value;
            return true;
        }

        static bool TryToInt64(object value, out long result) {
            result = 0;
            if (value is int) { result = (int)value; return true; }
            if (value is long) { result = (long)value; return true; }
            if (value is short) { result = (short)value; return true; }
            if (value is byte) { result = (byte)value; return true; }
            if (value is sbyte) { result = (sbyte)value; return true; }
            if (value is ushort) { result = (ushort)value; return true; }
            if (value is uint) { result = (uint)value; return true; }
            if (value is ulong) {
                ulong u = (ulong)value;
                if (u > (ulong)long.MaxValue) return false;
                result = (long)u;
                return true;
            }
            if (value is decimal) {
                decimal d = (decimal)value;
                if (decimal.Truncate(d) != d) return false;
                if (d < long.MinValue || d > long.MaxValue) return false;
                result = (long)d;
                return true;
            }
            if (value is double) return TryFromDouble((double)value, out result);
            if (value is float) return TryFromDouble((double)(float)value, out result);
            return false;
        }

        static bool TryFromDouble(double d, out long result) {
            result = 0;
            if (double.IsNaN(d) || double.IsInfinity(d)) return false;
            if (d != Math.Truncate(d)) return false;
            if (d < -9223372036854775808.0 || d >= 9223372036854775808.0) return false;
            result = (long)d;
            return true;
        }

        static bool TryToDouble(object value, out double result) {
            result = 0;
            if (value is double) { result = (double)value; return true; }
            if (value is float) { result = (float)value; return true; }
            if (value is decimal) { result = (double)(decimal)value; return true; }
            long number;
            if (TryToInt64(value, out number)) { result = number; return true; }
            return false;
        }

        static object[] RawArray(Map map, string name) {
            object value;
            if (!map.TryGetValue(name, out value) || value == null) return new object[0];
            object[] array = value as object[];
            if (array != null) return array;
            if (value is string) throw new InvalidOperationException("ACE Music 服务返回的 " + name + " 字段格式异常。");
            IList list = value as IList;
            if (list == null) throw new InvalidOperationException("ACE Music 服务返回的 " + name + " 字段格式异常。");
            object[] copy = new object[list.Count];
            for (int i = 0; i < list.Count; i++) copy[i] = list[i];
            return copy;
        }

        static object[] Rows(Map page, string name) {
            object value;
            if (!page.TryGetValue(name, out value) || value == null)
                throw new InvalidOperationException("ACE Music 服务返回的响应缺少 " + name + "。");
            object[] rows = value as object[];
            if (rows == null) throw new InvalidOperationException("ACE Music 服务返回的 " + name + " 字段格式异常。");
            return rows;
        }

        static double RoundSeconds(long samples) {
            if (samples <= 0) return 0.0;
            double hundredths = Math.Round(samples / 480.0, 0, MidpointRounding.ToEven);
            return hundredths / 100.0;
        }
    }
}
