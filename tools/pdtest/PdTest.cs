using System;
using System.Diagnostics;

internal static class PdTest
{
    private static void Main()
    {
        Stopwatch sw = Stopwatch.StartNew();
        try
        {
            using (PerformanceCounter c = new PerformanceCounter("Processor", "% Processor Time", "_Total"))
            {
                c.NextValue();
                Console.WriteLine("Processor ctor+first = " + sw.ElapsedMilliseconds + "ms");
            }
        }
        catch (Exception ex) { Console.WriteLine("Processor 失败: " + ex.Message); }

        sw.Restart();
        try
        {
            using (PerformanceCounter c = new PerformanceCounter("Processor Information", "% of Maximum Frequency", "_Total"))
            {
                c.NextValue();
                Console.WriteLine("ProcessorInformation ctor+first = " + sw.ElapsedMilliseconds + "ms");
            }
        }
        catch (Exception ex) { Console.WriteLine("ProcessorInformation 失败: " + ex.Message); }

        sw.Restart();
        try
        {
            using (PerformanceCounter c = new PerformanceCounter("Network Interface", "Bytes Received/sec", "Intel[R] Dual Band Wireless-AC 8265"))
            {
                c.NextValue();
                Console.WriteLine("NetworkInterface = " + sw.ElapsedMilliseconds + "ms");
            }
        }
        catch (Exception ex) { Console.WriteLine("NetworkInterface 失败: " + ex.GetType().Name); }
    }
}
