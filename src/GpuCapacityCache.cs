using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SysInfoDash
{
    /// <summary>
    /// 显存容量（专用/共享总量）缓存。
    /// 这些值只在换显卡时才会变，逐次启动跑 dxdiag（最长可卡 30 秒）完全不值得，
    /// 因此把结果连同“显卡指纹”存到 %APPDATA%\SysInfoDash\gpu-capacity.json，
    /// 指纹不一致（换卡/换驱动）时自动失效重算。
    /// </summary>
    internal static class GpuCapacityCache
    {
        private static string FilePath
        {
            get { return Path.Combine(AppLog.Directory, "gpu-capacity.json"); }
        }

        public static bool TryGet(string key, out ulong dedMB, out ulong sharedMB)
        {
            dedMB = 0;
            sharedMB = 0;
            if (String.IsNullOrEmpty(key)) return false;
            try
            {
                if (!File.Exists(FilePath)) return false;
                Dictionary<string, object> root = JsonMini.ParseObject(File.ReadAllText(FilePath, Encoding.UTF8));
                string savedKey = JsonMini.GetString(root, "Key", "");
                if (!String.Equals(savedKey, key, StringComparison.Ordinal)) return false;
                double ded = JsonMini.GetNumber(root, "DedMB", 0);
                double shd = JsonMini.GetNumber(root, "SharedMB", 0);
                if (ded > 0) dedMB = (ulong)ded;
                if (shd > 0) sharedMB = (ulong)shd;
                return dedMB > 0 || sharedMB > 0;
            }
            catch (Exception ex)
            {
                AppLog.Warn("gpu-cache-read", ex);
                return false;
            }
        }

        public static void Store(string key, ulong dedMB, ulong sharedMB)
        {
            if (String.IsNullOrEmpty(key) || (dedMB == 0 && sharedMB == 0)) return;
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.Append("{\"Key\":").Append(JsonMini.Quote(key));
                sb.Append(",\"DedMB\":").Append(dedMB.ToString());
                sb.Append(",\"SharedMB\":").Append(sharedMB.ToString());
                sb.Append(",\"Saved\":").Append(JsonMini.Quote(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
                sb.Append('}');

                if (!Directory.Exists(AppLog.Directory)) Directory.CreateDirectory(AppLog.Directory);
                File.WriteAllText(FilePath, sb.ToString(), Encoding.UTF8);
            }
            catch (Exception ex)
            {
                AppLog.Warn("gpu-cache-write", ex);
            }
        }
    }
}
