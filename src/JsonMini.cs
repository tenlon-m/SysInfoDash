using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SysInfoDash
{
    /// <summary>
    /// 极简 JSON 读写（只覆盖本程序用到的形态：对象/数组/字符串/数字/布尔）。
    /// 目的：替掉 System.Web.Extensions 里的 JavaScriptSerializer ——
    /// 那个程序集首次加载 + 反射建类型要 40ms 左右，对“启动到出窗口”是可感觉到的一段。
    /// 容错原则：解析失败一律抛出，由调用方回退到默认值。
    /// </summary>
    internal static class JsonMini
    {
        // ============ 解析 ============

        public static Dictionary<string, object> ParseObject(string text)
        {
            int i = 0;
            Dictionary<string, object> d = ParseObject(text, ref i);
            SkipWs(text, ref i);
            return d;
        }

        private static Dictionary<string, object> ParseObject(string s, ref int i)
        {
            SkipWs(s, ref i);
            Expect(s, ref i, '{');
            Dictionary<string, object> d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            SkipWs(s, ref i);
            if (Peek(s, i) == '}') { i++; return d; }
            while (true)
            {
                SkipWs(s, ref i);
                string key = ParseString(s, ref i);
                SkipWs(s, ref i);
                Expect(s, ref i, ':');
                object v = ParseValue(s, ref i);
                d[key] = v;
                SkipWs(s, ref i);
                char c = Peek(s, i);
                i++;
                if (c == ',') continue;
                if (c == '}') return d;
                throw new FormatException("JSON 对象分隔符异常");
            }
        }

        private static List<object> ParseArray(string s, ref int i)
        {
            SkipWs(s, ref i);
            Expect(s, ref i, '[');
            List<object> list = new List<object>();
            SkipWs(s, ref i);
            if (Peek(s, i) == ']') { i++; return list; }
            while (true)
            {
                list.Add(ParseValue(s, ref i));
                SkipWs(s, ref i);
                char c = Peek(s, i);
                i++;
                if (c == ',') continue;
                if (c == ']') return list;
                throw new FormatException("JSON 数组分隔符异常");
            }
        }

        private static object ParseValue(string s, ref int i)
        {
            SkipWs(s, ref i);
            char c = Peek(s, i);
            if (c == '{') return ParseObject(s, ref i);
            if (c == '[') return ParseArray(s, ref i);
            if (c == '"') return ParseString(s, ref i);
            if (c == 't') { ExpectWord(s, ref i, "true"); return true; }
            if (c == 'f') { ExpectWord(s, ref i, "false"); return false; }
            if (c == 'n') { ExpectWord(s, ref i, "null"); return null; }
            return ParseNumber(s, ref i);
        }

        private static string ParseString(string s, ref int i)
        {
            SkipWs(s, ref i);
            Expect(s, ref i, '"');
            StringBuilder sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) break;
                char e = s[i++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        {
                            if (i + 3 >= s.Length) throw new FormatException("JSON \\u 转义不完整");
                            sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16));
                            i += 4;
                            break;
                        }
                    default: sb.Append(e); break;
                }
            }
            throw new FormatException("JSON 字符串未闭合");
        }

        private static double ParseNumber(string s, ref int i)
        {
            int start = i;
            while (i < s.Length)
            {
                char c = s[i];
                if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E') i++;
                else break;
            }
            if (i == start) throw new FormatException("JSON 数字异常");
            return double.Parse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private static void ExpectWord(string s, ref int i, string word)
        {
            if (String.CompareOrdinal(s, i, word, 0, word.Length) != 0)
                throw new FormatException("JSON 字面量异常: " + word);
            i += word.Length;
        }

        private static void Expect(string s, ref int i, char c)
        {
            if (i >= s.Length || s[i] != c) throw new FormatException("JSON 期望 '" + c + "'");
            i++;
        }

        private static char Peek(string s, int i)
        {
            if (i >= s.Length) throw new FormatException("JSON 意外结束");
            return s[i];
        }

        private static void SkipWs(string s, ref int i)
        {
            while (i < s.Length)
            {
                char c = s[i];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '\uFEFF') i++;
                else break;
            }
        }

        // ============ 取值助手 ============

        public static string GetString(Dictionary<string, object> d, string key, string fallback)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v is string) return (string)v;
            return fallback;
        }

        public static bool GetBool(Dictionary<string, object> d, string key, bool fallback)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v is bool) return (bool)v;
            return fallback;
        }

        public static double GetNumber(Dictionary<string, object> d, string key, double fallback)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v is double) return (double)v;
            return fallback;
        }

        public static Dictionary<string, object> GetObject(Dictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v)) return v as Dictionary<string, object>;
            return null;
        }

        public static List<object> GetArray(Dictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v)) return v as List<object>;
            return null;
        }

        // ============ 写出 ============

        public static string Quote(string s)
        {
            StringBuilder sb = new StringBuilder("\"");
            if (s != null)
            {
                foreach (char c in s)
                {
                    switch (c)
                    {
                        case '"': sb.Append("\\\""); break;
                        case '\\': sb.Append("\\\\"); break;
                        case '\n': sb.Append("\\n"); break;
                        case '\r': sb.Append("\\r"); break;
                        case '\t': sb.Append("\\t"); break;
                        default:
                            if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                            else sb.Append(c);
                            break;
                    }
                }
            }
            return sb.Append('"').ToString();
        }

        public static string Number(double v)
        {
            if (v == Math.Floor(v) && Math.Abs(v) < 1e15)
                return ((long)v).ToString(CultureInfo.InvariantCulture);
            return v.ToString("0.###", CultureInfo.InvariantCulture);
        }

        public static string Bool(bool b) { return b ? "true" : "false"; }
    }
}
