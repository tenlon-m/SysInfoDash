using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SysInfoDash
{
    /// <summary>程序配置，持久化到 %APPDATA%\SysInfoDash\config.json。</summary>
    public class AppConfig
    {
        // 显示项 ID 常量
        public const string ItemCpu = "cpu";
        public const string ItemCpuSpeed = "cpumhz";
        public const string ItemCpuTemp = "cputemp";
        public const string ItemMem = "mem";
        public const string ItemGpu = "gpu";
        public const string ItemGpuMem = "gpuram";
        public const string ItemNet = "net";
        public const string ItemDisk = "disk";
        public const string ItemDiskIo = "diskio";
        public const string ItemCommit = "commit";     // 提交内存（物理+页面文件）
        public const string ItemUptime = "uptime";     // 系统运行时长
        public const string ItemDiskAct = "diskact";   // 最忙磁盘的活动时间 %
        public const string ItemGpuPower = "gpupower"; // GPU 功耗 / 频率
        public const string ItemCpuFan = "fancpu";     // CPU 风扇转速（跟着 CPU 组，放在温度下面）
        public const string ItemGpuFan = "gpufan";     // GPU 风扇百分比（跟着 GPU 组，放在功耗下面）
        public const string ItemNetTotal = "nettotal"; // 开机以来累计流量
        public const string ItemBattery = "battery";   // 电池（笔记本才有）

        // 显示模式
        public const string ModeNumber = "number";
        public const string ModeBar = "bar";
        public const string ModeBoth = "both";

        public string Theme = "dark";          // dark / light
        public string Unit = "Mbps";           // Mbps / MBps / GBps
        public float FontSize = 9f;            // 字号（基准 9，窗口随字号整体缩放）
        public bool AutoStart = false;
        public bool StartHidden = false;     // 开机启动后是否直接隐藏到托盘
        public bool TopMost = true;          // 是否置顶显示（默认总是置顶）
        public double Opacity = 1.0;         // 窗口不透明度 0.2~1.0
        public bool ClickThrough = false;    // 鼠标穿透：点击穿透到下层窗口（桌面挂件模式）
        public string[] DockMetrics = new string[] { "cpu", "netdown" };   // 靠边把手上显示的指标（最多 2 个）
        public string DockEdgeName = "none";   // 贴边位置：none / left / right / top / bottom（重启后恢复）
        public bool DockCollapsed = false;     // 上次退出时是否处于“把手折叠”状态
        public int PosX = -1;
        public int PosY = -1;

        public Dictionary<string, bool> Show = new Dictionary<string, bool>();
        public Dictionary<string, string> Mode = new Dictionary<string, string>();

        public AppConfig()
        {
            Show[ItemCpu] = true;
            Show[ItemCpuSpeed] = true;
            Show[ItemCpuTemp] = true;
            Show[ItemMem] = true;
            Show[ItemGpu] = true;
            Show[ItemGpuMem] = true;
            Show[ItemNet] = true;
            Show[ItemDisk] = true;
            Show[ItemDiskIo] = true;
            Show[ItemCommit] = true;
            Show[ItemUptime] = true;
            Show[ItemDiskAct] = false;   // 读写灯已经能反映磁盘活动，忙时默认不显示（右键可开）
            Show[ItemGpuPower] = true;
            Show[ItemCpuFan] = false;    // 多数台式机主板不报 Fan 传感器，读不到就别占一行（右键可开）
            Show[ItemGpuFan] = true;
            Show[ItemNetTotal] = true;
            Show[ItemBattery] = true;

            Mode[ItemCpu] = ModeBoth;
            Mode[ItemCpuSpeed] = ModeBoth;
            Mode[ItemCpuTemp] = ModeBoth;
            Mode[ItemMem] = ModeBoth;
            Mode[ItemGpu] = ModeBoth;
            Mode[ItemGpuMem] = ModeBoth;
            Mode[ItemNet] = ModeBoth;
            Mode[ItemDisk] = ModeBar;   // 磁盘按需求默认横向条形图
            Mode[ItemDiskIo] = ModeBoth;
            Mode[ItemCommit] = ModeBoth;
            Mode[ItemUptime] = ModeNumber;
            Mode[ItemDiskAct] = ModeBoth;
            Mode[ItemGpuPower] = ModeBoth;
            Mode[ItemCpuFan] = ModeNumber;
            Mode[ItemGpuFan] = ModeNumber;
            Mode[ItemNetTotal] = ModeNumber;
            Mode[ItemBattery] = ModeBoth;
        }

        public static string ConfigPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "SysInfoDash", "config.json");
            }
        }

        public static AppConfig Load()
        {
            AppConfig c = new AppConfig();
            try
            {
                if (File.Exists(ConfigPath))
                {
                    // 用自带的 JsonMini 而不是 JavaScriptSerializer：
                    // 后者要额外加载 System.Web.Extensions 程序集并反射建类型，
                    // 实测占掉了启动里 40ms 左右（配置本身只有 450 字节）。
                    Dictionary<string, object> root =
                        JsonMini.ParseObject(File.ReadAllText(ConfigPath, Encoding.UTF8));
                    if (root != null)
                    {
                        string s;
                        s = JsonMini.GetString(root, "Theme", "");
                        if (s != "") c.Theme = s;
                        s = JsonMini.GetString(root, "Unit", "");
                        if (s != "") c.Unit = s;
                        double fs = JsonMini.GetNumber(root, "FontSize", 0);
                        if (fs > 0) c.FontSize = (float)fs;
                        c.AutoStart = JsonMini.GetBool(root, "AutoStart", c.AutoStart);
                        c.StartHidden = JsonMini.GetBool(root, "StartHidden", c.StartHidden);
                        c.TopMost = JsonMini.GetBool(root, "TopMost", c.TopMost);
                        double op = JsonMini.GetNumber(root, "Opacity", 0);
                        if (op > 0.05 && op <= 1.0) c.Opacity = op;
                        c.ClickThrough = JsonMini.GetBool(root, "ClickThrough", c.ClickThrough);

                        List<object> dm = JsonMini.GetArray(root, "DockMetrics");
                        if (dm != null)
                        {
                            List<string> ids = new List<string>();
                            foreach (object o in dm) if (o is string) ids.Add((string)o);
                            if (ids.Count > 0) c.DockMetrics = ids.ToArray();
                        }
                        s = JsonMini.GetString(root, "DockEdgeName", "");
                        if (s != "") c.DockEdgeName = s;
                        c.DockCollapsed = JsonMini.GetBool(root, "DockCollapsed", c.DockCollapsed);
                        c.PosX = (int)JsonMini.GetNumber(root, "PosX", c.PosX);
                        c.PosY = (int)JsonMini.GetNumber(root, "PosY", c.PosY);

                        Dictionary<string, object> show = JsonMini.GetObject(root, "Show");
                        if (show != null)
                            foreach (KeyValuePair<string, object> kv in show)
                                if (kv.Value is bool) c.Show[kv.Key] = (bool)kv.Value;

                        Dictionary<string, object> mode = JsonMini.GetObject(root, "Mode");
                        if (mode != null)
                            foreach (KeyValuePair<string, object> kv in mode)
                                if (kv.Value is string) c.Mode[kv.Key] = (string)kv.Value;

                        // 旧配置兼容：v1.2.0 之前“风扇”是一个合并项（键名 fan），
                        // 现在拆成 CPU 风扇（fancpu）和 GPU 风扇（gpufan），旧键同时映射到两项
                        bool legacyFan;
                        if (c.Show.TryGetValue("fan", out legacyFan))
                        {
                            c.Show[ItemCpuFan] = legacyFan;
                            c.Show[ItemGpuFan] = legacyFan;
                            c.Show.Remove("fan");
                        }

                        // 一次性迁移（Schema < 2）：v1.2.2 起默认不再显示「CPU风扇」和「磁盘忙时」，
                        // 老配置里这两项是 true，如果不覆盖，默认值改了也白改。
                        if ((int)JsonMini.GetNumber(root, "Schema", 0) < 2)
                        {
                            c.Show[ItemCpuFan] = false;
                            c.Show[ItemDiskAct] = false;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // 配置损坏时退回默认值，但要留证据（以前这里静默吞掉，排查时无从下手）
                AppLog.Warn("config-load", ex);
            }
            return c;
        }

        public void Save()
        {
            try
            {
                string dir = Path.GetDirectoryName(ConfigPath);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

                StringBuilder sb = new StringBuilder();
                sb.Append("{\"Theme\":").Append(JsonMini.Quote(Theme));
                sb.Append(",\"Unit\":").Append(JsonMini.Quote(Unit));
                sb.Append(",\"FontSize\":").Append(JsonMini.Number(FontSize));
                sb.Append(",\"AutoStart\":").Append(JsonMini.Bool(AutoStart));
                sb.Append(",\"StartHidden\":").Append(JsonMini.Bool(StartHidden));
                sb.Append(",\"TopMost\":").Append(JsonMini.Bool(TopMost));
                sb.Append(",\"Opacity\":").Append(JsonMini.Number(Opacity));
                sb.Append(",\"ClickThrough\":").Append(JsonMini.Bool(ClickThrough));
                sb.Append(",\"DockMetrics\":[");
                for (int i = 0; i < DockMetrics.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(JsonMini.Quote(DockMetrics[i]));
                }
                sb.Append(']');
                sb.Append(",\"DockEdgeName\":").Append(JsonMini.Quote(DockEdgeName));
                sb.Append(",\"DockCollapsed\":").Append(JsonMini.Bool(DockCollapsed));
                sb.Append(",\"PosX\":").Append(PosX.ToString());
                sb.Append(",\"PosY\":").Append(PosY.ToString());
                sb.Append(",\"Schema\":2");   // 配置结构版本：2 = 已迁移到“默认不显示 CPU风扇/磁盘忙时”
                AppendMap(sb, "Show", Show);
                AppendStringMap(sb, "Mode", Mode);
                sb.Append('}');
                string json = sb.ToString();

                // 原子写：先写临时文件再替换，避免断电/崩溃时留下半截 JSON 导致配置全丢
                string tmp = ConfigPath + ".tmp";
                File.WriteAllText(tmp, json, Encoding.UTF8);
                try
                {
                    if (File.Exists(ConfigPath))
                    {
                        File.Replace(tmp, ConfigPath, null);
                        return;
                    }
                }
                catch
                {
                    // File.Replace 在个别文件系统上不可用，退回“复制覆盖”
                }
                File.Copy(tmp, ConfigPath, true);
                try { File.Delete(tmp); } catch { }
            }
            catch (Exception ex)
            {
                AppLog.Warn("config-save", ex);
            }
        }

        private static void AppendMap(StringBuilder sb, string name, Dictionary<string, bool> map)
        {
            sb.Append(",\"").Append(name).Append("\":{");
            bool first = true;
            foreach (KeyValuePair<string, bool> kv in map)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append(JsonMini.Quote(kv.Key)).Append(':').Append(JsonMini.Bool(kv.Value));
            }
            sb.Append('}');
        }

        private static void AppendStringMap(StringBuilder sb, string name, Dictionary<string, string> map)
        {
            sb.Append(",\"").Append(name).Append("\":{");
            bool first = true;
            foreach (KeyValuePair<string, string> kv in map)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append(JsonMini.Quote(kv.Key)).Append(':').Append(JsonMini.Quote(kv.Value));
            }
            sb.Append('}');
        }
    }
}
