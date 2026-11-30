using System;
using System.Collections.Generic;
using System.Reflection;

/// <summary>配置读写自检：加载 SysInfoDash.exe，反射调用 AppConfig.Load/Save，打印读到的值。</summary>
internal static class CfgTest
{
    private static void Main(string[] args)
    {
        Assembly asm = Assembly.LoadFrom(args[0]);
        Type t = asm.GetType("SysInfoDash.AppConfig", true);
        object cfg = t.GetMethod("Load", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);

        Dump(cfg, "Load");

        // 改一个值再 Save，然后重新 Load 看是否一致（验证新 JSON 写入器）
        t.GetField("FontSize").SetValue(cfg, 9f);
        t.GetMethod("Save").Invoke(cfg, null);
        object cfg2 = t.GetMethod("Load", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
        Dump(cfg2, "Reload");
        Console.WriteLine("roundtrip FontSize=" + t.GetField("FontSize").GetValue(cfg2));

        // 还原成 8
        t.GetField("FontSize").SetValue(cfg2, 8f);
        t.GetMethod("Save").Invoke(cfg2, null);
        Console.WriteLine("已还原 FontSize=8");
    }

    private static void Dump(object cfg, string tag)
    {
        Type t = cfg.GetType();
        Console.WriteLine("[" + tag + "] Theme=" + t.GetField("Theme").GetValue(cfg)
            + " Unit=" + t.GetField("Unit").GetValue(cfg)
            + " FontSize=" + t.GetField("FontSize").GetValue(cfg)
            + " Opacity=" + t.GetField("Opacity").GetValue(cfg)
            + " TopMost=" + t.GetField("TopMost").GetValue(cfg)
            + " Pos=" + t.GetField("PosX").GetValue(cfg) + "," + t.GetField("PosY").GetValue(cfg)
            + " Edge=" + t.GetField("DockEdgeName").GetValue(cfg)
            + " Collapsed=" + t.GetField("DockCollapsed").GetValue(cfg));
        string[] dm = (string[])t.GetField("DockMetrics").GetValue(cfg);
        Console.WriteLine("  DockMetrics=" + String.Join(",", dm));
        Dictionary<string, bool> show = (Dictionary<string, bool>)t.GetField("Show").GetValue(cfg);
        Console.WriteLine("  Show: cpu=" + show["cpu"] + " cputemp=" + show["cputemp"] + " net=" + show["net"]);
        Dictionary<string, string> mode = (Dictionary<string, string>)t.GetField("Mode").GetValue(cfg);
        Console.WriteLine("  Mode: disk=" + mode["disk"] + " cpu=" + mode["cpu"]);
    }
}
