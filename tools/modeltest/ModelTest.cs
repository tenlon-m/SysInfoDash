using System;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

/// <summary>
/// 离屏回归工具：反射出「本地大模型占用清理」窗口，打印分组、模型条目与各按钮实际位置。
/// 用法：ModelTest.exe &lt;exe&gt; [model|proc] [holdSeconds]
/// 注意：窗口里有 ListView，DrawToBitmap 会崩，只截屏不画位图。
/// </summary>
internal static class ModelTest
{
    private static void Main(string[] args)
    {
        string exe = args[0];
        string mode = args.Length > 1 ? args[1].ToLowerInvariant() : "model";
        int hold = args.Length > 2 ? int.Parse(args[2]) : 6;

        Assembly asm = Assembly.LoadFrom(exe);
        Type t = asm.GetType("SysInfoDash.ZombieCleanerForm", true);
        Form form = (Form)Activator.CreateInstance(t, true);

        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(120, 120);
        form.TopMost = true;
        form.Show();
        Pump(1500);
        form.Location = new Point(120, 120);

        TabControl tabs = (TabControl)GetField(form, "_tabs");
        ListView mlist = (ListView)GetField(form, "_mlist");
        Label mstatus = (Label)GetField(form, "_mstatus");
        Button bMRefresh = (Button)GetField(form, "_btnMRefresh");
        Button bUnload = (Button)GetField(form, "_btnUnload");
        Button bAll = (Button)GetField(form, "_btnUnloadAll");

        Console.WriteLine("client=" + form.ClientSize.Width + "x" + form.ClientSize.Height
            + " tabs=" + tabs.TabPages[0].Text + " | " + tabs.TabPages[1].Text);
        Console.WriteLine("mstatus='" + mstatus.Text + "'");
        Console.WriteLine("mbtn refresh=" + P(form, bMRefresh) + " unload=" + P(form, bUnload) + " all=" + P(form, bAll));
        Console.WriteLine("groups=" + mlist.Groups.Count);
        foreach (ListViewGroup g in mlist.Groups)
            Console.WriteLine("  group '" + g.Header + "' items=" + g.Items.Count);

        Console.WriteLine("[模型页] items=" + mlist.Items.Count);
        foreach (ListViewItem it in mlist.Items)
        {
            string line = "  " + it.Text;
            for (int i = 1; i < it.SubItems.Count; i++) line += " | " + it.SubItems[i].Text;
            line += " | grp=" + (it.Group == null ? "(null)" : it.Group.Header.Substring(0, Math.Min(8, it.Group.Header.Length)));
            line += " | chk=" + it.Checked;
            Console.WriteLine(line);
        }

        if (mode == "filter")
        {
            ComboBox flt = (ComboBox)GetField(form, "_mfilter");
            for (int i = 0; i < flt.Items.Count; i++)
            {
                flt.SelectedIndex = i;
                Pump(400);
                Console.WriteLine("filter[" + i + "] '" + flt.Items[i] + "' → 行数 " + mlist.Items.Count
                    + "，首行='" + (mlist.Items.Count > 0 ? mlist.Items[0].Text : "") + "'");
            }
            flt.SelectedIndex = 0;
            Pump(400);
        }

        if (mode == "proc")
        {
            tabs.SelectedIndex = 1;
            Pump(2500);
            ListView list = (ListView)GetField(form, "_list");
            Label status = (Label)GetField(form, "_status");
            Button bS = (Button)GetField(form, "_btnRefresh");
            Button bK = (Button)GetField(form, "_btnKill");
            Button bC = (Button)GetField(form, "_btnClose");
            Console.WriteLine("status='" + status.Text + "'");
            Console.WriteLine("pbtn scan=" + P(form, bS) + " kill=" + P(form, bK) + " close=" + P(form, bC));
            Console.WriteLine("[进程页] items=" + list.Items.Count);
            int n = 0;
            foreach (ListViewItem it in list.Items)
            {
                Console.WriteLine("  " + it.Text + " pid=" + it.SubItems[1].Text + " 类型=" + it.SubItems[2].Text
                    + " 内存=" + it.SubItems[3].Text + " 显存=" + it.SubItems[4].Text + " cpu=" + it.SubItems[5].Text
                    + " | 用途=" + it.SubItems[7].Text + " | " + it.SubItems[8].Text);
                if (++n >= 8) break;
            }
        }

        form.Location = new Point(120, 120);
        Console.WriteLine("窗口停在 120,120，保持 " + hold + " 秒供截图…");
        Pump(hold * 1000);
        Environment.Exit(0);
    }

    private static string P(Form f, Control c)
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
