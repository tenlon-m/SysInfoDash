using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

/// <summary>
/// 离屏回归工具：加载已编译的 SysInfoDash.exe，反射出 MainForm，
/// 分别把“面板态”和“贴边把手态”渲染成 PNG，并打印采集到的实时数值。
/// 只为验证自绘结果，不参与正式构建（build.ps1 只编译 src\*.cs）。
/// </summary>
internal static class Preview
{
    private static void Main(string[] args)
    {
        string exe = args[0];
        string outDir = args[1];
        if (!System.IO.Directory.Exists(outDir)) System.IO.Directory.CreateDirectory(outDir);

        Assembly asm = Assembly.LoadFrom(exe);
        Type formType = asm.GetType("SysInfoDash.MainForm", true);

        Form form = (Form)Activator.CreateInstance(formType);
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(0, 0);

        // 采集器：正式版在 OnShown 里创建，这里手动建好并塞进私有字段，等几轮采样
        Type collType = asm.GetType("SysInfoDash.SysInfoCollector", true);
        object coll = Activator.CreateInstance(collType);
        SetField(form, "_collector", coll);

        form.Show();
        Pump(12000);

        Console.WriteLine("window: " + form.Width + "x" + form.Height);
        DumpSnapshot(coll);

        // 懒加载菜单：构造时应为空，触发 EnsureMenuBuilt 后才应有 20+ 项，且勾选刷新不报错
        object menu = GetField(form, "_menu");
        Console.WriteLine("menu items before build = " + (menu == null ? -1 : ((ToolStrip)menu).Items.Count));
        formType.GetMethod("EnsureMenuBuilt", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(form, null);
        formType.GetMethod("RefreshMenuChecks", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(form, null);
        Console.WriteLine("menu items after build  = " + ((ToolStrip)menu).Items.Count);

        Save(form, outDir + "\\panel.png");

        // 贴边把手态：右边缘 + 折叠
        object ctl = GetField(form, "_dockCtl");
        Type ctlType = ctl.GetType();
        string stateName = ctlType.GetProperty("State").GetValue(ctl, null).ToString();
        Console.WriteLine("state(before dock)=" + stateName);

        Type edgeType = asm.GetType("SysInfoDash.DockEdge", true);
        object right = Enum.Parse(edgeType, "Right");
        ctlType.GetMethod("DockTo").Invoke(ctl, new object[] { right });
        Pump(500);
        Console.WriteLine("state(after dock)=" + ctlType.GetProperty("State").GetValue(ctl, null)
            + " size=" + form.Width + "x" + form.Height);

        ctlType.GetMethod("Collapse").Invoke(ctl, null);
        Pump(2000);

        Console.WriteLine("state(handle)=" + ctlType.GetProperty("State").GetValue(ctl, null)
            + " size=" + form.Width + "x" + form.Height + " at " + form.Left + "," + form.Top);
        DumpSnapshot(coll);
        Save(form, outDir + "\\handle.png");

        // 把手像素统计：看看彩色动态条到底画了多长
        Analyze(outDir + "\\handle.png");

        // 展开态（贴边但显示面板）
        ctlType.GetMethod("Expand").Invoke(ctl, null);
        Pump(800);
        Save(form, outDir + "\\docked.png");
        Console.WriteLine("docked: " + form.Width + "x" + form.Height
            + " state=" + ctlType.GetProperty("State").GetValue(ctl, null));

        Environment.Exit(0);
    }

    private static void Pump(int ms)
    {
        int end = Environment.TickCount + ms;
        while (Environment.TickCount < end)
        {
            Application.DoEvents();
            Thread.Sleep(20);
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

    private static void DumpSnapshot(object coll)
    {
        object s = coll.GetType().GetProperty("Current").GetValue(coll, null);
        if (s == null) { Console.WriteLine("snapshot: null"); return; }
        Console.WriteLine("snapshot: cpu=" + s.GetType().GetField("CpuUsage").GetValue(s)
            + "% mem=" + s.GetType().GetField("MemUsedMB").GetValue(s)
            + "/" + s.GetType().GetField("MemTotalMB").GetValue(s)
            + "MB downBps=" + s.GetType().GetField("NetDownBps").GetValue(s)
            + " linkBits=" + s.GetType().GetField("NetLinkBits").GetValue(s)
            + " downRatio=" + s.GetType().GetField("NetDownRatio").GetValue(s)
            + " upRatio=" + s.GetType().GetField("NetUpRatio").GetValue(s));
    }

    private static void Save(Form form, string path)
    {
        // 分层窗口（Opacity < 100%）上 DrawToBitmap 会直接抛异常，截图前先恢复为不透明
        if (form.Opacity < 1.0) form.Opacity = 1.0;
        Bitmap bmp = new Bitmap(Math.Max(1, form.Width), Math.Max(1, form.Height));
        try
        {
            form.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
            bmp.Save(path, ImageFormat.Png);
            Console.WriteLine("saved " + path + " (" + bmp.Width + "x" + bmp.Height + ")");
        }
        finally { bmp.Dispose(); }
    }

    /// <summary>统计把手图里“非背景色”的像素数量，用来判断动态条有没有真的画出来。</summary>
    private static void Analyze(string path)
    {
        using (Bitmap bmp = new Bitmap(path))
        {
            Color bg = bmp.GetPixel(bmp.Width / 2, bmp.Height / 2);
            int colored = 0;
            for (int y = 0; y < bmp.Height; y++)
                for (int x = 0; x < bmp.Width; x++)
                {
                    Color c = bmp.GetPixel(x, y);
                    if (Math.Abs(c.R - bg.R) > 12 || Math.Abs(c.G - bg.G) > 12 || Math.Abs(c.B - bg.B) > 12)
                        colored++;
                }
            Console.WriteLine("handle pixels: bg=" + bg.R + "," + bg.G + "," + bg.B
                + " non-bg=" + colored + " of " + (bmp.Width * bmp.Height));
        }
    }
}
