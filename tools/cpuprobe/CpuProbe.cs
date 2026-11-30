using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

/// <summary>
/// CPU 利用率对照探针：
/// 同时打印「程序快照里的 CpuUsage」「直接用 GetSystemTimes 算出的系统 CPU%」
/// 「同一时刻 PerformanceCounter 的原始值」，用来判断 0% 到底是取值问题还是显示取整问题。
/// 可选参数 load=1 表示先在后台制造约 50% 的 CPU 负载。
/// </summary>
internal static class CpuProbe
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME { public uint Low; public uint High; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

    private static long ToLong(FILETIME t) { return ((long)t.High << 32) | (uint)t.Low; }

    private static volatile bool _spinStop;
    private static double _spinDuty = 0.5;

    private static void Main(string[] args)
    {
        object coll = null;
        Type collType = null;
        if (args.Length > 0 && args[0].EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            Assembly asm = Assembly.LoadFrom(args[0]);
            collType = asm.GetType("SysInfoDash.SysInfoCollector", true);
            coll = Activator.CreateInstance(collType);
        }

        bool load = false;
        foreach (string a in args)
            if (a == "load=1") load = true;

        if (load) StartSpin(2);

        // 对照口径 1：GetSystemTimes 差值
        FILETIME i0, k0, u0;
        GetSystemTimes(out i0, out k0, out u0);
        long pIdle = ToLong(i0), pTotal = ToLong(k0) + ToLong(u0);

        // 对照口径 2：独立建一个和程序同名的计数器
        PerformanceCounter raw = null;
        try
        {
            raw = new PerformanceCounter("Processor", "% Processor Time", "_Total");
            raw.NextValue();
        }
        catch (Exception ex) { Console.WriteLine("raw 计数器失败: " + ex.Message); }

        Console.WriteLine("t(ms) | snapshot | GetSystemTimes | rawCounter");

        for (int n = 0; n < 20; n++)
        {
            Thread.Sleep(500);

            float snap = float.NaN;
            if (coll != null)
            {
                object s = collType.GetProperty("Current").GetValue(coll, null);
                if (s != null) snap = (float)s.GetType().GetField("CpuUsage").GetValue(s);
            }

            FILETIME i1, k1, u1;
            GetSystemTimes(out i1, out k1, out u1);
            long idle = ToLong(i1) - pIdle;
            long total = (ToLong(k1) + ToLong(u1)) - pTotal;
            pIdle = ToLong(i1); pTotal = ToLong(k1) + ToLong(u1);
            double sysPct = (total > 0) ? (total - idle) * 100.0 / total : 0;

            double rawVal = double.NaN;
            if (raw != null) { try { rawVal = raw.NextValue(); } catch { } }

            Console.WriteLine((n * 500 + 500).ToString().PadLeft(5) + " | "
                + (float.IsNaN(snap) ? "null" : snap.ToString("0.000")).PadLeft(8)
                + " | " + sysPct.ToString("0.00").PadLeft(6) + " | "
                + (double.IsNaN(rawVal) ? "n/a" : rawVal.ToString("0.00")));
        }

        _spinStop = true;
        Environment.Exit(0);
    }

    /// <summary>制造 CPU 负载：threads 个线程按 duty 占比忙等。</summary>
    private static void StartSpin(int threads)
    {
        for (int i = 0; i < threads; i++)
        {
            Thread t = new Thread(delegate()
            {
                while (!_spinStop)
                {
                    long until = Environment.TickCount + (int)(10 * _spinDuty);
                    while (Environment.TickCount < until && !_spinStop) { }
                    Thread.Sleep((int)(10 * (1 - _spinDuty)));
                }
            });
            t.IsBackground = true;
            t.Start();
        }
    }
}
