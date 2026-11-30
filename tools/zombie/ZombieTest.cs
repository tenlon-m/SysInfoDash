using System;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

/// <summary>
/// 离屏回归工具：反射出“清理僵尸进程 / 模型占用”窗口，打印扫描结果与控件实际位置。
/// 用法：ZombieTest.exe &lt;exe&gt; [proc|all|model] [holdSeconds]
///   proc  = 进程页·候选模式（默认）
///   all   = 进程页·显示全部进程（含类型列视图）
///   model = 模型占用页（打印已加载模型）
/// 注意：窗口里有 ListView，DrawToBitmap 会 0xC0000005 崩溃，所以只截屏不画位图。
/// </summary>
internal static class ZombieTest
{
    private static void Main(string[] args)
    {
        string exe = args[0];
        string mode = args.Length > 1 ? args[1].ToLowerInvariant() : "proc";
        int hold = args.Length > 2 ? int.Parse(args[2]) : 5;

        Assembly asm = Assembly.LoadFrom(exe);
        Type t = asm.GetType("SysInfoDash.ZombieCleanerForm", true);
        Form form = (Form)Activator.CreateInstance(t, true);

        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(120, 120);
        form.TopMost = true;
        form.Show();
        Pump(1000);
        form.Location = new Point(120, 120);

        Console.WriteLine("form client: " + form.ClientSize.Width + "x" + form.ClientSize.Height);

        TabControl tabs = (TabControl)GetField(form, "_tabs");
        ListView list = (ListView)GetField(form, "_list");
        Label status = (Label)GetField(form, "_status");
        ComboBox filter = (ComboBox)GetField(form, "_filter");
        Button btnRefresh = (Button)GetField(form, "_btnRefresh");
        Button btnKill = (Button)GetField(form, "_btnKill");
        Button btnClose = (Button)GetField(form, "_btnClose");
        CheckBox chkAll = (CheckBox)GetField(form, "_chkAll");

        ListView mlist = (ListView)GetField(form, "_mlist");
        Label mstatus = (Label)GetField(form, "_mstatus");
        Button btnMRefresh = (Button)GetField(form, "_btnMRefresh");
        Button btnUnload = (Button)GetField(form, "_btnUnload");

        Console.WriteLine("tabs: " + tabs.TabPages[0].Text + " / " + tabs.TabPages[1].Text
            + "  selected=" + tabs.SelectedIndex);
        Console.WriteLine("proc columns=" + list.Columns.Count + " model columns=" + mlist.Columns.Count);
        Console.WriteLine("list bounds=" + list.Bounds + " items=" + list.Items.Count);
        Console.WriteLine("filter mode=" + filter.SelectedIndex + " '" + filter.SelectedItem + "'");
        Console.WriteLine("status='" + status.Text + "'");
        Console.WriteLine("buttons: refresh=" + PointToForm(form, btnRefresh) + " kill=" + PointToForm(form, btnKill)
            + " close=" + PointToForm(form, btnClose));
        Console.WriteLine("model buttons: refresh=" + PointToForm(form, btnMRefresh) + " unload=" + PointToForm(form, btnUnload));
        Console.WriteLine("mstatus='" + mstatus.Text + "'");

        if (mode == "all")
        {
            chkAll.Checked = true;
            Pump(800);
            Console.WriteLine("status(全部)='" + status.Text + "'");
            DumpProc(list, "全部进程");
        }
        else if (mode == "model")
        {
            tabs.SelectedIndex = 1;
            Pump(1200);
            Console.WriteLine("mstatus='" + mstatus.Text + "'");
            DumpModel(mlist, "模型占用");
        }
        else
        {
            DumpProc(list, "候选");
            // 顺带验一下类型过滤：只看“有显存占用”
            filter.SelectedIndex = 1;
            Pump(300);
            Console.WriteLine("filter=有显存占用 items=" + list.Items.Count);
            filter.SelectedIndex = 2;
            Pump(300);
            Console.WriteLine("filter=仅内存占用 items=" + list.Items.Count);
            filter.SelectedIndex = 0;
            Pump(300);
        }

        form.Location = new Point(120, 120);
        Console.WriteLine("窗口停在 120,120，保持 " + hold + " 秒供截图…");
        Pump(hold * 1000);
        Environment.Exit(0);
    }

    private static void DumpProc(ListView list, string tag)
    {
        Console.WriteLine("[" + tag + "] items=" + list.Items.Count);
        int n = 0;
        foreach (ListViewItem it in list.Items)
        {
            Console.WriteLine("  " + it.Text + " | pid=" + it.SubItems[1].Text
                + " | 类型=" + it.SubItems[2].Text
                + " | mem=" + it.SubItems[3].Text + " | vram=" + it.SubItems[4].Text
                + " | cpu=" + it.SubItems[5].Text + " | run=" + it.SubItems[6].Text
                + " | " + it.SubItems[7].Text + " | chk=" + it.Checked
                + " | killable=" + (it.Tag != null));
            if (++n >= 10) { Console.WriteLine("  …（其余省略）"); break; }
        }
    }

    private static void DumpModel(ListView list, string tag)
    {
        Console.WriteLine("[" + tag + "] items=" + list.Items.Count);
        foreach (ListViewItem it in list.Items)
        {
            string line = "  " + it.Text;
            for (int i = 1; i < it.SubItems.Count; i++) line += " | " + it.SubItems[i].Text;
            Console.WriteLine(line + " | chk=" + it.Checked + " | tag=" + (it.Tag == null ? "(null)" : it.Tag.ToString()));
        }
    }

    private static string PointToForm(Form f, Control c)
    {
        Point p = c.Parent.PointToScreen(c.Location);
        p = f.PointToClient(p);
        return "(" + p.X + "," + p.Y + ")";
    }

    private static void Pump(int ms)
    {
        int end = Environment.TickCount + ms;
        while (Environment.TickCount < end) { Application.DoEvents(); Thread.Sleep(20); }
    }

    private static object GetField(object o, string name)
    {
        FieldInfo f = o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        return f == null ? null : f.GetValue(o);
    }
}
