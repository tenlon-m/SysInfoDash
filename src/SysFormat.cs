using System;

namespace SysInfoDash
{
    /// <summary>数值格式化（网速/容量）。抽出到独立类型，供面板、把手提示与托盘复用。</summary>
    internal static class SysFormat
    {
        /// <summary>
        /// 网速格式化：按量级自动选择 B/K/M/G 前缀并自适应小数位，
        /// 避免低速时（&lt;0.05 Mbps）一律显示“0.0”而看起来“数字不变”。
        /// unit 仅决定“比特(b)/字节(B)”体系；具体 K/M/G 前缀自动。
        /// </summary>
        public static string Speed(double bps, string unit)
        {
            if (bps < 0) bps = 0;
            bool asBytes = (unit == "MBps");          // 字节体系；Mbps/GBps 为比特体系
            double v = asBytes ? bps : bps * 8;        // 字节时为 B/s，比特时为 b/s
            string[] suf = asBytes
                ? new[] { "B/s", "KB/s", "MB/s", "GB/s" }
                : new[] { "b/s", "Kb/s", "Mb/s", "Gb/s" };
            double div = asBytes ? 1024.0 : 1000.0;
            int i = 0;
            while (v >= div && i < suf.Length - 1) { v /= div; i++; }
            string fmt = (v >= 100.0) ? "0" : (v >= 10.0 ? "0.0" : "0.00");
            return v.ToString(fmt) + suf[i];
        }

        /// <summary>字节/秒，紧凑写法（托盘、磁盘读写用）。</summary>
        public static string Bps(double bps)
        {
            if (bps >= 1048576.0) return (bps / 1048576.0).ToString("0.0") + "M/s";
            if (bps >= 1024.0) return (bps / 1024.0).ToString("0") + "K/s";
            return bps.ToString("0") + "B/s";
        }

        /// <summary>字节数（累计流量用）：1.24TB / 88GB / 512MB。</summary>
        public static string Data(ulong bytes)
        {
            double v = bytes;
            if (v >= 1099511627776.0) return (v / 1099511627776.0).ToString("0.00") + "TB";
            if (v >= 1073741824.0) return (v / 1073741824.0).ToString(v >= 10737418240.0 ? "0" : "0.0") + "GB";
            if (v >= 1048576.0) return (v / 1048576.0).ToString("0") + "MB";
            return bytes.ToString("0") + "B";
        }

        /// <summary>内存/显存“已用/总量”成对显示，小容量用 MB，大容量用 GB。</summary>
        public static string MemPair(ulong used, ulong total)
        {
            if (total < 1024 && used < 1024)
                return used.ToString("0") + "/" + total.ToString("0") + "MB";
            return (used / 1024.0).ToString("0.0") + "/" + (total / 1024.0).ToString("0.0") + "GB";
        }
    }
}
