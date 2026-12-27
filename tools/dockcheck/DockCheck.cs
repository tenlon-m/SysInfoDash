using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

/// <summary>
/// 贴边把手全量自检：把已编译的 SysInfoDash.exe 反射进来，逐个贴边方向 × 逐个把手指标
/// 真的走一遍“贴边 → 收成把手 → 悬停展开 → 离开收合”，并统计每次渲染出来的彩色条长度，
/// 用像素数据判断“条有没有画出来、画了多长、是否明显”。
/// 不参与正式构建（build.ps1 只编译 src\*.cs）。
/// 用法：DockCheck.exe &lt;SysInfoDash.exe&gt; &lt;输出目录&gt;
/// </summary>
internal static class DockCheck
{
    private static Type _formType;
    private static Assembly _asm;
    private static Form _form;
    private static object _ctl;
    private static object _cfg;
    private static object _palette;
    private static Type _ctlType;
    private static Type _edgeType;
    private static MethodInfo _miColor;
    private static int _failures;

    private static void Main(string[] args)
    {
        string exe = args[0];
        string outDir = args[1];
        if (!System.IO.Directory.Exists(outDir)) System.IO.Directory.CreateDirectory(outDir);

        _asm = Assembly.LoadFrom(exe);
        _formType = _asm.GetType("SysInfoDash.MainForm", true);
        _edgeType = _asm.GetType("SysInfoDash.DockEdge", true);
        Type metricsType = _asm.GetType("SysInfoDash.DockMetrics", true);
        _miColor = metricsType.GetMethod("Color", BindingFlags.Public | BindingFlags.Static);

        _form = (Form)Activator.CreateInstance(_formType);
        _form.StartPosition = FormStartPosition.Manual;

        // 采集器：正式版在显示后创建，这里手动塞进去并等几轮采样
        Type collType = _asm.GetType("SysInfoDash.SysInfoCollector", true);
        object coll = Activator.CreateInstance(collType);
        SetField(_form, "_collector", coll);

        _ctl = GetField(_form, "_dockCtl");
        _ctlType = _ctl.GetType();
        _cfg = GetField(_form, "_config");
        _palette = GetField(_form, "_p");

        AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
        {
            Log("UNHANDLED: " + e.ExceptionObject);
        };
        _form.Show();
        Pump(6000);
        // 关掉 200ms 的 UI 轮询：它会按“真实光标不在把手上”立刻把面板收回去，
        // 干扰“悬停 → 展开”这一段的自检（正式运行时两者本来就配合工作）。
        object ui = GetField(_form, "_uiTimer");
        System.Windows.Forms.Timer uit = ui as System.Windows.Forms.Timer;
        if (uit != null) { uit.Stop(); Log("ui timer stopped for test"); }
        Log("stage: form shown");

        int handleLen = (int)GetField(_form, "HandleLen");
        int handleThick = (int)GetField(_form, "HandleThick");
        Console.WriteLine("== 基准尺寸 ==  把手 长=" + handleLen + " 厚=" + handleThick
            + "  屏工作区=" + Screen.FromControl(_form).WorkingArea);

        string[] single = { "cpu", "mem", "gpu", "gpumem", "netdown", "netup" };
        string[] duals = { "gpumem|netdown", "cpu|netup", "mem|gpu", "gpu|gpumem" };
        string[] edges = { "Left", "Right", "Top", "Bottom" };

        // ---------- 1. 四个方向的把手几何 ----------
        Console.WriteLine();
        Console.WriteLine("== 1. 把手几何（贴边 / 尺寸 / 是否完全在屏幕内）==");
        foreach (string e in edges)
        {
            SetEdge(e);
            CollapseToHandle();
            Pump(300);
            Rectangle wa = Screen.FromControl(_form).WorkingArea;
            Rectangle b = _form.Bounds;
            bool vertical = (e == "Left" || e == "Right");
            bool flush, centered, sizeOk, inside;

            if (e == "Left") flush = (b.Left == wa.Left);
            else if (e == "Right") flush = (b.Right == wa.Right);
            else if (e == "Top") flush = (b.Top == wa.Top);
            else flush = (b.Bottom == wa.Bottom);

            if (vertical)
            {
                int cy = wa.Top + (wa.Height - handleLen) / 2;
                centered = Math.Abs(b.Top - cy) <= 1;
                sizeOk = (b.Width == handleThick && b.Height == handleLen);
            }
            else
            {
                int cx = wa.Left + (wa.Width - handleLen) / 2;
                centered = Math.Abs(b.Left - cx) <= 1;
                sizeOk = (b.Width == handleLen && b.Height == handleThick);
            }
            inside = wa.Contains(b);

            Report("边=" + e + " 矩形=" + Fmt(b) + " 贴边=" + flush + " 居中=" + centered
                + " 尺寸=" + sizeOk + " 全在屏幕内=" + inside,
                flush && centered && sizeOk && inside);
            Save(outDir + "\\edge-" + e + ".png");
        }

        // ---------- 2. 每个指标在把手上的渲染 ----------
        Console.WriteLine();
        Console.WriteLine("== 2. 把手指标渲染（单指标 6 种 / 双指标 4 组）==");
        SetEdge("Right");
        List<string> all = new List<string>(single);
        all.AddRange(duals);
        foreach (string spec in all)
        {
            string[] ids = spec.Split('|');
            SetMetrics(ids, "both");
            CollapseToHandle();
            Pump(600);
            string path = outDir + "\\metric-" + spec.Replace('|', '+') + ".png";
            Save(path);
            AnalyzeBars(path, ids, spec);
        }

        // ---------- 2b. 同一组双指标在四个方向 ----------
        Console.WriteLine();
        Console.WriteLine("== 2b. 双指标 gpumem|netdown 在四个方向 ==");
        foreach (string e in edges)
        {
            SetEdge(e);
            SetMetrics(new string[] { "gpumem", "netdown" }, "both");
            CollapseToHandle();
            Pump(600);
            string path = outDir + "\\edge-metric-" + e + ".png";
            Save(path);
            AnalyzeBars(path, new string[] { "gpumem", "netdown" }, "gpumem|netdown@" + e);
        }
        SetEdge("Right");

        // ---------- 3. 悬停展开 / 离开收合 的完整链路 ----------
        Console.WriteLine();
        Console.WriteLine("== 3. 悬停展开 / 离开收合（走真实代码路径）==");
        SetMetrics(new string[] { "gpumem", "netdown" }, "both");
        foreach (string e in edges)
        {
            SetEdge(e);
            CollapseToHandle();
            Pump(300);
            Rectangle handleRect = _form.Bounds;
            bool okCycle = true;
            for (int i = 0; i < 2; i++)
            {
                // 真实链路：光标进入把手 → UpdateDockHover 调 StartHover → 400ms 计时器到期 → ExpandFromHandle
                Invoke("StartHover");
                Pump(600);                       // 期间 _hoverTimer 自己会到期并展开，这才是正式路径
                Rectangle exp = RectOf(false);
                bool expanded = (StateName() == "DockedExpanded") && (Math.Abs(_form.Width - exp.Width) <= 1
                    && Math.Abs(_form.Height - exp.Height) <= 1 && Math.Abs(_form.Left - exp.Left) <= 1);
                // 面板要贴在原来那条边上
                Rectangle wa = Screen.FromControl(_form).WorkingArea;
                bool aligned = (e == "Left") ? (_form.Left == wa.Left)
                    : (e == "Right") ? (_form.Right == wa.Right)
                    : (e == "Top") ? (_form.Top == wa.Top) : (_form.Bottom == wa.Bottom);
                // 展开后必须是“面板”而不是空白：统计非背景像素占比
                string shot = outDir + "\\hover-" + e + "-" + (i + 1) + ".png";
                Save(shot);
                double ink = InkRatio(shot);
                bool hasPanel = ink > 0.02;

                Invoke("CollapseToHandle");
                Pump(300);
                bool back = (StateName() == "DockedHandle") && (_form.Bounds == handleRect);

                if (!(expanded && aligned && back && hasPanel))
                {
                    okCycle = false;
                    Console.WriteLine("   ↳ 第" + (i + 1) + "轮失败：展开=" + expanded + " 贴边对齐=" + aligned
                        + " 收回原样=" + back + " 面板有内容=" + hasPanel + "(ink=" + ink.ToString("0.000") + ")"
                        + " 当前=" + Fmt(_form.Bounds));
                }
            }
            Report("边=" + e + " 悬停展开→收成把手 循环 2 轮", okCycle);
        }

        // ---------- 4. 反复进出（状态机不能错乱） ----------
        Console.WriteLine();
        Console.WriteLine("== 4. 反复展开/收合 6 轮（状态机稳定性）==");
        SetEdge("Right");
        CollapseToHandle();
        Pump(300);
        Rectangle h0 = _form.Bounds;
        bool stable = true;
        for (int i = 0; i < 6; i++)
        {
            Invoke("StartHover");
            Pump(500);
            Invoke("CollapseToHandle");
            Pump(150);
            if (StateName() != "DockedHandle" || _form.Bounds != h0) { stable = false; break; }
        }
        Report("6 轮展开/收合后仍回到同一把手矩形", stable);

        Console.WriteLine();
        Console.WriteLine(_failures == 0 ? "结论：全部通过（0 项失败）" : "结论：有 " + _failures + " 项失败");
        Environment.Exit(_failures == 0 ? 0 : 2);
    }

    // ================= 分析 =================

    /// <summary>统计渲染图里每个指标颜色的像素数与延伸长度，判断条是否画出来、够不够明显。</summary>
    private static void AnalyzeBars(string path, string[] ids, string spec)
    {
        using (Bitmap bmp = new Bitmap(path))
        {
            bool vertical = bmp.Height > bmp.Width;
            int len = vertical ? bmp.Height : bmp.Width;
            int full = (vertical ? bmp.Width : bmp.Height);
            bool ok = true;
            List<string> parts = new List<string>();
            List<int> longMin = new List<int>(); List<int> longMax = new List<int>();

            Color bg = BgOf(bmp);            // 把手底色：圆角在“朝屏幕内”的一侧，那一侧才有把手之外的像素
            if (!TrackVisible(bmp, ids.Length, 0, bg, vertical, len)) ok = false;      // 第 1 段的底轨
            if (ids.Length > 1 && !TrackVisible(bmp, ids.Length, 1, bg, vertical, len)) ok = false;

            foreach (string id in ids)
            {
                Color want = ColorOf(id);
                int count = 0, minPos = int.MaxValue, maxPos = -1, sumPerp = 0;
                for (int y = 0; y < bmp.Height; y++)
                    for (int x = 0; x < bmp.Width; x++)
                    {
                        Color c = bmp.GetPixel(x, y);
                        if (Math.Abs(c.R - want.R) < 40 && Math.Abs(c.G - want.G) < 40 && Math.Abs(c.B - want.B) < 40)
                        {
                            count++;
                            int pos = vertical ? y : x;
                            if (pos < minPos) minPos = pos;
                            if (pos > maxPos) maxPos = pos;
                            sumPerp += vertical ? x : y;
                        }
                    }
                int extent = (maxPos >= 0) ? (maxPos - minPos + 1) : 0;
                longMin.Add(minPos); longMax.Add(maxPos);   // 记录长轴区间：双指标时两条必须各占半段、互不重叠
                double segLen = (ids.Length == 1) ? (len - 4) : (len / 2 - 3);
                double pct = segLen > 0 ? extent / segLen * 100.0 : 0;
                parts.Add(id + ": 像素=" + count + " 长度=" + extent + "/" + (int)segLen + "px(" + pct.ToString("0") + "%)");
                double ratio = RatioOf(id);
                if (count < 12 && ratio > 0.0) ok = false;   // 有数值就必须画出条；数值为 0 时只要求底轨可见
                if (full < 6) ok = false;                 // 把手太薄

            }
            if (ids.Length == 2)
            {
                // 双指标是把长轴一分为二：两条各占半段，区间不能重叠（重叠说明画串了）
                bool disjoint = (longMax[0] < longMin[1]) || (longMax[1] < longMin[0]);
                if (!disjoint) ok = false;
                parts.Add("两段区间=" + longMin[0] + "~" + longMax[0] + " / " + longMin[1] + "~" + longMax[1] + (disjoint ? " 不重叠" : " 重叠!"));
            }
            Report("指标 " + spec + " → " + string.Join(" | ", parts.ToArray()) + "   [实测值] " + SnapshotLine(), ok);
        }
    }

    /// <summary>某一段区域内“和背景不同”的像素占比，用来验证底轨在数值为 0 时也画出来了。</summary>
    private static bool TrackVisible(Bitmap bmp, int n, int idx, Color bg, bool vertical, int len)
    {
        int center = len / 2;
        int from = (n == 1) ? 2 : (idx == 0 ? 2 : center + 2);
        int to = (n == 1) ? (len - 2) : (idx == 0 ? center - 3 : len - 2);
        int thick = vertical ? bmp.Width : bmp.Height;
        int hit = 0, total = 0;
        for (int y = 0; y < bmp.Height; y++)
            for (int x = 0; x < bmp.Width; x++)
            {
                int pos = vertical ? y : x;
                int perp = vertical ? x : y;
                if (pos < from || pos > to) continue;
                if (perp < 3 || perp > thick - 4) continue;   // 只算底轨真正覆盖的中间带（厚-6）
                total++;
                Color c = bmp.GetPixel(x, y);
                if (Math.Abs(c.R - bg.R) > 6 || Math.Abs(c.G - bg.G) > 6 || Math.Abs(c.B - bg.B) > 6) hit++;
            }
        double fill = total > 0 ? (double)hit / total : 0;
        if (fill < 0.6) { Console.WriteLine("      · 第 " + (idx + 1) + " 段底轨可见率偏低 fill=" + fill.ToString("0.00")); return false; }
        return true;
    }

    /// <summary>取图里出现最多的颜色（就是把手/面板底色）。</summary>
    private static int MostCommon(Bitmap bmp)
    {
        Dictionary<int, int> hist = new Dictionary<int, int>();
        for (int y = 0; y < bmp.Height; y++)
            for (int x = 0; x < bmp.Width; x++)
            {
                int k = bmp.GetPixel(x, y).ToArgb();
                if (hist.ContainsKey(k)) hist[k]++; else hist[k] = 1;
            }
        int best = 0, bestN = -1;
        foreach (KeyValuePair<int, int> kv in hist) if (kv.Value > bestN) { bestN = kv.Value; best = kv.Key; }
        return best;
    }

    /// <summary>反射调 DockMetrics.Ratio，拿到该指标的原始比例（0 = 当前确实没数值）。</summary>
    private static double RatioOf(string id)
    {
        try
        {
            object coll = GetField(_form, "_collector");
            object s = coll.GetType().GetProperty("Current").GetValue(coll, null);
            Type t = _form.GetType().Assembly.GetType("SysInfoDash.DockMetrics");
            System.Reflection.MethodInfo m = t.GetMethod("Ratio", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            return Convert.ToDouble(m.Invoke(null, new object[] { id, s }));
        }
        catch { return 1.0; }
    }

    /// <summary>把当前快照里各指标的原始值打出来，便于和条长度对照，验证“条长度 = 数值比例”。</summary>
    private static string SnapshotLine()
    {
        object coll = GetField(_form, "_collector");
        if (coll == null) return "collector=null";
        object s = coll.GetType().GetProperty("Current").GetValue(coll, null);
        if (s == null) return "snapshot=null";
        Type t = s.GetType();
        return "cpu=" + Fld(s, t, "CpuUsage") + "% mem=" + Fld(s, t, "MemUsedMB") + "/" + Fld(s, t, "MemTotalMB")
            + " gpu=" + Fld(s, t, "GpuUsage") + "% vram=" + Fld(s, t, "GpuDedUsedMB") + "/" + Fld(s, t, "GpuDedTotalMB")
            + " down=" + Fld(s, t, "NetDownBps") + "B/s up=" + Fld(s, t, "NetUpBps") + "B/s";
    }

    private static object Fld(object o, Type t, string name)
    {
        FieldInfo f = t.GetField(name, BindingFlags.Instance | BindingFlags.Public);
        return f == null ? "?" : f.GetValue(o);
    }

    /// <summary>统计图片里“和最常见颜色不同”的像素占比，用来判断面板是不是画出了内容。</summary>
    private static double InkRatio(string path)
    {
        using (Bitmap bmp = new Bitmap(path))
        {
            Dictionary<int, int> hist = new Dictionary<int, int>();
            for (int y = 0; y < bmp.Height; y++)
                for (int x = 0; x < bmp.Width; x++)
                {
                    int k = bmp.GetPixel(x, y).ToArgb();
                    if (hist.ContainsKey(k)) hist[k]++;
                    else hist[k] = 1;
                }
            int total = bmp.Width * bmp.Height;
            int max = 0;
            foreach (KeyValuePair<int, int> kv in hist) if (kv.Value > max) max = kv.Value;
            return total > 0 ? (total - max) / (double)total : 0;
        }
    }

    private static Color ColorOf(string id)
    {
        return (Color)_miColor.Invoke(null, new object[] { id, _palette });
    }

    // ================= 辅助 =================

    private static string StateName()
    {
        return _ctlType.GetProperty("State").GetValue(_ctl, null).ToString();
    }

    private static Rectangle RectOf(bool handle)
    {
        return (Rectangle)_ctlType.GetMethod("Rect").Invoke(_ctl, new object[] { handle });
    }

    private static string _lastEdge = "Right";

    /// <summary>把手底色只能从“圆角那一侧”的角落取：贴边侧的角是直角，取到的是边框色。</summary>
    private static Color BgOf(Bitmap bmp)
    {
        switch (_lastEdge)
        {
            case "Left": return bmp.GetPixel(bmp.Width - 1, 1);
            case "Top": return bmp.GetPixel(1, bmp.Height - 1);
            case "Bottom": return bmp.GetPixel(1, 0);
            default: return bmp.GetPixel(0, 1);
        }
    }

    private static void SetEdge(string name)
    {
        _lastEdge = name;
        object edge = Enum.Parse(_edgeType, name);
        _ctlType.GetMethod("DockTo").Invoke(_ctl, new object[] { edge });
        Pump(120);
    }

    private static void SetMetrics(string[] ids, string mode)
    {
        FieldInfo f = _cfg.GetType().GetField("DockMetrics", BindingFlags.Instance | BindingFlags.Public);
        if (f == null) { Console.WriteLine("  !! 找不到 DockMetrics 字段"); _failures++; return; }
        f.SetValue(_cfg, ids);
        Pump(60);
    }

    private static void CollapseToHandle()
    {
        // 直接调 MainForm.CollapseToHandle（和鼠标离开 / 收合时走的同一个方法）
        Invoke("CollapseToHandle");
    }

    private static void Invoke(string method)
    {
        MethodInfo mi = _formType.GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic);
        if (mi == null) { Console.WriteLine("  !! 找不到方法 " + method); _failures++; return; }
        mi.Invoke(_form, null);
    }

    private static void Log(string s)
    {
        Console.WriteLine("  . " + s);
        Console.Out.Flush();
    }

    private static void Report(string text, bool ok)
    {
        if (!ok) _failures++;
        Console.WriteLine((ok ? "  [OK]   " : "  [FAIL] ") + text);
    }

    private static string Fmt(Rectangle r)
    {
        return r.Width + "x" + r.Height + "@" + r.Left + "," + r.Top;
    }

    private static void Pump(int ms)
    {
        int end = Environment.TickCount + ms;
        while (Environment.TickCount < end)
        {
            Application.DoEvents();
            Thread.Sleep(15);
        }
    }

    private static object GetField(object o, string name)
    {
        FieldInfo f = o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        return f == null ? null : f.GetValue(o);
    }

    private static void SetField(object o, string name, object v)
    {
        FieldInfo f = o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        if (f != null) f.SetValue(o, v);
    }

    private static void Save(string path)
    {
        if (_form.Opacity < 1.0) _form.Opacity = 1.0;
        using (Bitmap bmp = new Bitmap(Math.Max(1, _form.Width), Math.Max(1, _form.Height)))
        {
            _form.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
            bmp.Save(path, ImageFormat.Png);
        }
    }
}
