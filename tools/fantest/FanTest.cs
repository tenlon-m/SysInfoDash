using System;
using System.Reflection;

// 一次性排查工具：列出 LibreHardwareMonitor 报出的所有风扇/温度传感器名字，
// 用来判断某块主板到底能不能拿到“CPU 风扇”这一项。
// 用法：FanTest.exe <LibreHardwareMonitorLib.dll 路径>
internal static class FanTest
{
    private static void Main(string[] args)
    {
        string dll = (args.Length > 0) ? args[0] : "LibreHardwareMonitorLib.dll";
        Assembly asm = Assembly.LoadFrom(dll);
        Type t = asm.GetType("LibreHardwareMonitor.Hardware.Computer", true);
        object c = Activator.CreateInstance(t);
        foreach (string p in new string[] { "IsCpuEnabled", "IsGpuEnabled", "IsMotherboardEnabled", "IsControllerEnabled" })
        {
            PropertyInfo pi = t.GetProperty(p);
            if (pi != null && pi.CanWrite) pi.SetValue(c, true, null);
        }
        t.GetMethod("Open", Type.EmptyTypes).Invoke(c, null);

        System.Collections.IEnumerable hws = (System.Collections.IEnumerable)t.GetProperty("Hardware").GetValue(c, null);
        foreach (object h in hws)
        {
            h.GetType().GetMethod("Update", Type.EmptyTypes).Invoke(h, null);
            Console.WriteLine("HW " + h.GetType().GetProperty("HardwareType").GetValue(h, null)
                + " / " + h.GetType().GetProperty("Name").GetValue(h, null));
            DumpSensors(h);
            System.Collections.IEnumerable subs = (System.Collections.IEnumerable)h.GetType().GetProperty("SubHardware").GetValue(h, null);
            if (subs == null) continue;
            foreach (object sub in subs)
            {
                sub.GetType().GetMethod("Update", Type.EmptyTypes).Invoke(sub, null);
                Console.WriteLine("  SUB " + sub.GetType().GetProperty("HardwareType").GetValue(sub, null)
                    + " / " + sub.GetType().GetProperty("Name").GetValue(sub, null));
                DumpSensors(sub);
            }
        }
        t.GetMethod("Close", Type.EmptyTypes).Invoke(c, null);
    }

    private static void DumpSensors(object hw)
    {
        System.Collections.IEnumerable ss = (System.Collections.IEnumerable)hw.GetType().GetProperty("Sensors").GetValue(hw, null);
        if (ss == null) return;
        foreach (object s in ss)
        {
            Type st = s.GetType();
            string kind = st.GetProperty("SensorType").GetValue(s, null).ToString();
            if (kind != "Fan" && kind != "Temperature" && kind != "Control") continue;
            object v = st.GetProperty("Value").GetValue(s, null);
            Console.WriteLine("    " + kind + " : " + st.GetProperty("Name").GetValue(s, null) + " = " + v);
        }
    }
}
