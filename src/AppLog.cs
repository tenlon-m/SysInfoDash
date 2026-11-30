using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SysInfoDash
{
    /// <summary>
    /// 轻量诊断日志。以前采集失败被大量 <c>catch { }</c> 静默吞掉，出了 N/A 或数字不动
    /// 根本无从排查；这里改成“同一个标签 60 秒最多记一次”的摘要日志，既留证据又不刷屏。
    /// 写入 %APPDATA%\SysInfoDash\diagnose.log，超过 512KB 自动轮转一次。
    /// </summary>
    internal static class AppLog
    {
        private static readonly object _lock = new object();
        private static readonly Dictionary<string, int> _lastTick = new Dictionary<string, int>();
        private const int ThrottleMs = 60000;
        private const long MaxBytes = 512 * 1024;

        public static string Directory
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SysInfoDash");
            }
        }

        private static string FilePath { get { return Path.Combine(Directory, "diagnose.log"); } }

        /// <summary>记录异常摘要（同一 tag 60 秒内只记一次）。</summary>
        public static void Warn(string tag, Exception ex)
        {
            if (ex == null) return;
            int now = Environment.TickCount;
            lock (_lock)
            {
                int last;
                if (_lastTick.TryGetValue(tag, out last) && now - last >= 0 && now - last < ThrottleMs) return;
                _lastTick[tag] = now;
            }
            Append("WARN [" + tag + "] " + ex.GetType().Name + ": " + ex.Message);
        }

        /// <summary>记录一行普通信息（不做限流，调用方自行控制频率）。</summary>
        public static void Info(string message)
        {
            Append("INFO " + message);
        }

        private static void Append(string line)
        {
            try
            {
                lock (_lock)
                {
                    if (!System.IO.Directory.Exists(Directory))
                        System.IO.Directory.CreateDirectory(Directory);

                    string path = FilePath;
                    try
                    {
                        FileInfo fi = new FileInfo(path);
                        if (fi.Exists && fi.Length > MaxBytes)
                        {
                            string old = path + ".1";
                            try { if (File.Exists(old)) File.Delete(old); } catch { }
                            File.Move(path, old);
                        }
                    }
                    catch { }

                    File.AppendAllText(path,
                        "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "] " + line + Environment.NewLine,
                        Encoding.UTF8);
                }
            }
            catch
            {
                // 日志本身失败绝不影响主流程
            }
        }
    }
}
