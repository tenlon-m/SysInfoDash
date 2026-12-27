using System;
using System.Runtime.InteropServices;

namespace SysInfoDash
{
    /// <summary>底层 Win32 调用集合（高 DPI、物理内存查询、单实例激活）。</summary>
    internal static class NativeMethods
    {
        // ---------- 高 DPI ----------
        [DllImport("user32.dll")]
        internal static extern bool SetProcessDPIAware();

        // Per-Monitor V2（Win10 1703+）；老系统上调用失败不影响程序（回退为系统级 DPI 感知）
        [DllImport("user32.dll")]
        internal static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        internal static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_V2 = new IntPtr(-4);

        [DllImport("user32.dll")]
        internal static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        internal static extern IntPtr GetForegroundWindow();

        // ---------- 置顶（把把手提到最前，不抢焦点） ----------
        internal static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        internal const uint SWP_NOSIZE = 0x0001;
        internal const uint SWP_NOMOVE = 0x0002;
        internal const uint SWP_NOACTIVATE = 0x0010;
        internal const uint SWP_SHOWWINDOW = 0x0040;

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        internal static extern int GetWindowThreadProcessId(IntPtr hWnd, out int processId);

        // ---------- 单实例激活（第二个进程通知已运行的窗口） ----------
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll")]
        internal static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        // ---------- 物理内存 (GlobalMemoryStatusEx) ----------
        [StructLayout(LayoutKind.Sequential)]
        internal struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        // ---------- 系统 CPU 时间 (GetSystemTimes) ----------
        // 用来自己差分算 CPU 利用率：比性能计数器稳定得多，而且没有 PDH 首次初始化
        // 动辄几百毫秒到几秒的代价（实测该计数器还会偶发返回精确的 0）。
        [StructLayout(LayoutKind.Sequential)]
        internal struct FILETIME
        {
            public uint LowDateTime;
            public uint HighDateTime;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool GetSystemTimes(out FILETIME idleTime, out FILETIME kernelTime, out FILETIME userTime);

        /// <summary>FILETIME 是 100ns 单位的 64 位值，高低位拼起来用。</summary>
        internal static ulong ToUInt64(FILETIME t)
        {
            return ((ulong)t.HighDateTime << 32) | t.LowDateTime;
        }

        // ---------- 系统运行时长 (GetTickCount64) ----------
        // 返回开机以来的毫秒数（64 位，不会像 GetTickCount 那样 49.7 天回绕）。
        // 不含休眠/待机时间，与任务管理器「运行时间」口径略有差异，但足够判断“多久没重启”。
        [DllImport("kernel32.dll")]
        internal static extern ulong GetTickCount64();

        internal static double UptimeSeconds()
        {
            try { return GetTickCount64() / 1000.0; }
            catch { return 0; }
        }
    }
}
