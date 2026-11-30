using System;
using System.Collections.Generic;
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
        internal const string BaseUrl = "http://127.0.0.1:11434";

        internal sealed class LoadedModel
        {
            public string Name = "";
            public double SizeMB;
            public double VramMB;
            public string Param = "";
            public string Quant = "";
            public string ExpiresRaw = "";
            public DateTime Expires = DateTime.MinValue;
        }

        /// <summary>列出现在还占着内存/显存的模型。error 为 null 表示请求成功。</summary>
        internal static List<LoadedModel> ListLoaded(out string error, int timeoutMs)
        {
            error = null;
            List<LoadedModel> list = new List<LoadedModel>();
            int status;
            string body;
            if (!TryRequest("GET", BaseUrl + "/api/ps", null, timeoutMs, out status, out body))
            {
                error = "连不上 " + BaseUrl + "（ollama 好像没在运行）";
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
                    m.SizeMB = JsonMini.GetNumber(d, "size", 0) / (1024.0 * 1024.0);
                    m.VramMB = JsonMini.GetNumber(d, "size_vram", 0) / (1024.0 * 1024.0);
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
            if (!TryRequest("POST", BaseUrl + "/api/generate", payload, timeoutMs, out status, out body))
            {
                error = "连不上 " + BaseUrl;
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
            return TryRequest("GET", BaseUrl + "/api/ps", null, timeoutMs, out status, out body);
        }

        // ---------------- HTTP ----------------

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
                string t = s;
                int dot = t.IndexOf('.');
                if (dot > 0) t = t.Substring(0, dot);
                int plus = t.IndexOf('+');
                if (plus > 0) t = t.Substring(0, plus);
                DateTime dt;
                if (DateTime.TryParse(t, out dt)) return dt;
            }
            catch { }
            return DateTime.MinValue;
        }
    }
}
