using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;

namespace SysInfoDash
{
    /// <summary>
    /// 极简 ollama 客户端：只做两件事 —— 列出当前还加载在内存/显存里的模型、把某个模型卸载掉。
    /// 为什么值得做：ollama 默认会把模型权重常驻内存（keep_alive 设成 -1 时更是永不释放），
    /// 3B 模型就能占住 3~4GB。卸载是通过官方接口让服务自己释放，**不结束进程**，
    /// 下次调用会自动重新加载，比直接 Kill 进程安全得多。
    /// </summary>
    internal static class OllamaClient
    {
        private const string FallbackUrl = "http://127.0.0.1:11434";

        // 实际使用的基础地址：优先按 OLLAMA_HOST 解析出来的地址，连不上再退回 127.0.0.1:11434。
        private static string _baseUrl = ResolveBaseUrl();

        internal static string BaseUrl
        {
            get { return _baseUrl; }
        }

        /// <summary>
        /// 解析 OLLAMA_HOST。这个变量在真实机器上什么样都有：
        ///   0.0.0.0:11434（监听全部网卡）、"[::]:11434"、":11434"、"http://127.0.0.1:8080"、"localhost"、空。
        /// 直接拼接会得到 http://0.0.0.0:11434 这种连不上的地址（本机就是这么配的），
        /// 所以统一把 0.0.0.0 / * / :: / 空 / localhost 规范成 127.0.0.1，缺端口补 11434。
        /// </summary>
        private static string ResolveBaseUrl()
        {
            string raw = "";
            try { raw = Environment.GetEnvironmentVariable("OLLAMA_HOST"); }
            catch { raw = ""; }
            if (raw == null) raw = "";
            raw = raw.Trim();
            if (raw.Length == 0) return FallbackUrl;
            if (raw.IndexOf("://", StringComparison.Ordinal) < 0) raw = "http://" + raw;

            string scheme = "http";
            string rest = raw;
            int sp = rest.IndexOf("://", StringComparison.Ordinal);
            if (sp > 0)
            {
                scheme = rest.Substring(0, sp).ToLowerInvariant();
                rest = rest.Substring(sp + 3);
            }

            // 去掉路径 / 结尾斜杠
            int slash = rest.IndexOf('/');
            if (slash >= 0) rest = rest.Substring(0, slash);

            string host = rest;
            string port = "";
            int lb = rest.LastIndexOf(']');           // IPv6 形式 [::1]:11434
            if (lb >= 0)
            {
                host = rest.Substring(0, lb + 1);
                int colon = rest.IndexOf(':', lb);
                if (colon > 0) port = rest.Substring(colon + 1);
            }
            else
            {
                int colon = rest.LastIndexOf(':');
                if (colon >= 0)
                {
                    host = rest.Substring(0, colon);
                    port = rest.Substring(colon + 1);
                }
            }

            host = host.Trim();
            string bare = host.Trim('[', ']').ToLowerInvariant();
            if (bare.Length == 0 || bare == "0.0.0.0" || bare == "*" || bare == "::"
                || bare == "::0" || bare == "localhost")
                host = "127.0.0.1";

            int portNum;
            if (!int.TryParse(port, out portNum) || portNum <= 0 || portNum > 65535) portNum = 11434;

            if (scheme != "http") scheme = "http";
            return scheme + "://" + host + ":" + portNum;
        }

        internal sealed class LoadedModel
        {
            public string Name = "";
            public double SizeMB;
            public double VramMB;
            public double MemMB;          // 非显存部分（内存里驻留的权重 + KV cache）
            public string Param = "";
            public string Quant = "";
            public string ExpiresRaw = "";
            public string ExpiresText = "";
            public DateTime Expires = DateTime.MinValue;
        }

        /// <summary>列出现在还占着内存/显存的模型。error 为 null 表示请求成功。</summary>
        internal static List<LoadedModel> ListLoaded(out string error, int timeoutMs)
        {
            error = null;
            List<LoadedModel> list = new List<LoadedModel>();
            int status;
            string body;
            if (!Request("GET", "/api/ps", null, timeoutMs, out status, out body))
            {
                error = "连不上 " + _baseUrl + "（ollama 没在运行）";
                return list;
            }
            if (status < 200 || status >= 300)
            {
                error = "接口返回 HTTP " + status;
                return list;
            }
            try
            {
                Dictionary<string, object> root = JsonMini.ParseObject(body);
                List<object> arr = JsonMini.GetArray(root, "models");
                if (arr == null) return list;
                foreach (object o in arr)
                {
                    Dictionary<string, object> d = o as Dictionary<string, object>;
                    if (d == null) continue;
                    LoadedModel m = new LoadedModel();
                    m.Name = JsonMini.GetString(d, "name", "?");
                    if (m.Name == "?") m.Name = JsonMini.GetString(d, "model", "?");
                    m.SizeMB = JsonMini.GetNumber(d, "size", 0) / (1024.0 * 1024.0);
                    m.VramMB = JsonMini.GetNumber(d, "size_vram", 0) / (1024.0 * 1024.0);
                    if (m.VramMB > m.SizeMB) m.VramMB = m.SizeMB;
                    m.MemMB = m.SizeMB - m.VramMB;
                    m.ExpiresRaw = JsonMini.GetString(d, "expires_at", "");
                    m.Expires = ParseDate(m.ExpiresRaw);
                    Dictionary<string, object> det = JsonMini.GetObject(d, "details");
                    if (det != null)
                    {
                        m.Param = JsonMini.GetString(det, "parameter_size", "");
                        m.Quant = JsonMini.GetString(det, "quantization_level", "");
                    }
                    list.Add(m);
                }
            }
            catch (Exception ex) { error = "返回内容解析失败：" + ex.Message; }
            return list;
        }

        /// <summary>让 ollama 立即卸载某个模型（keep_alive = 0）。只释放权重，不结束进程。</summary>
        internal static bool Unload(string model, out string error, int timeoutMs)
        {
            error = null;
            string payload = "{\"model\":" + JsonMini.Quote(model) + ",\"keep_alive\":0,\"stream\":false}";
            int status;
            string body;
            if (!Request("POST", "/api/generate", payload, timeoutMs, out status, out body))
            {
                error = "连不上 " + _baseUrl;
                return false;
            }
            if (status < 200 || status >= 300)
            {
                error = "接口返回 HTTP " + status;
                return false;
            }
            return true;
        }

        /// <summary>本机是否有 ollama 服务在监听。</summary>
        internal static bool IsRunning(int timeoutMs)
        {
            int status;
            string body;
            return Request("GET", "/api/ps", null, timeoutMs, out status, out body);
        }

        // ---------------- HTTP ----------------

        // 先试解析出来的地址；连不上（不是 HTTP 报错，而是根本没连上）再退回 127.0.0.1:11434 试一次，
        // 成功就把 _baseUrl 记住，后续都用能连通的地址。
        private static bool Request(string method, string path, string json, int timeoutMs,
            out int status, out string body)
        {
            if (TryRequest(method, _baseUrl + path, json, timeoutMs, out status, out body)) return true;
            if (!String.Equals(_baseUrl, FallbackUrl, StringComparison.OrdinalIgnoreCase))
            {
                if (TryRequest(method, FallbackUrl + path, json, timeoutMs, out status, out body))
                {
                    _baseUrl = FallbackUrl;
                    AppLog.Info("ollama: 改用回退地址 " + FallbackUrl);
                    return true;
                }
            }
            return false;
        }

        private static bool TryRequest(string method, string url, string json, int timeoutMs,
            out int status, out string body)
        {
            status = 0;
            body = "";
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = method;
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.Proxy = null;            // 访问本机回环，别走系统代理
                req.KeepAlive = false;
                if (json != null)
                {
                    byte[] data = Encoding.UTF8.GetBytes(json);
                    req.ContentType = "application/json";
                    req.ContentLength = data.Length;
                    using (Stream s = req.GetRequestStream())
                    {
                        s.Write(data, 0, data.Length);
                    }
                }
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    status = (int)resp.StatusCode;
                    using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        body = sr.ReadToEnd();
                    }
                }
                return true;
            }
            catch (WebException wex)
            {
                HttpWebResponse r = wex.Response as HttpWebResponse;
                if (r == null) return false;
                status = (int)r.StatusCode;
                try
                {
                    using (StreamReader sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                    {
                        body = sr.ReadToEnd();
                    }
                }
                catch { }
                r.Close();
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// 解析 "2319-02-28T11:56:10.516609307+08:00" 这种带纳秒与偏移的 ISO 时间，
        /// DateTime 只认 7 位小数，所以先截到秒再解析。
        /// </summary>
        private static DateTime ParseDate(string s)
        {
            if (String.IsNullOrEmpty(s)) return DateTime.MinValue;
            try
            {
                string t = s.Trim();
                int dot = t.IndexOf('.');
                if (dot > 0)
                {
                    // 纳秒位数不定，DateTime 只认 7 位，直接砍到秒最省事
                    int end = t.Length;
                    int plus = t.IndexOf('+');
                    int minus = t.IndexOf('-', 10);
                    int z = t.IndexOf('Z');
                    if (plus > 0 && plus < end) end = plus;
                    if (minus > 0 && minus < end) end = minus;
                    if (z > 0 && z < end) end = z;
                    t = t.Substring(0, dot) + (end > dot ? t.Substring(end) : "");
                }
                DateTime dt;
                if (DateTime.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)) return dt;
                if (DateTime.TryParse(t, out dt)) return dt;
            }
            catch { }
            return DateTime.MinValue;
        }
    }
}
