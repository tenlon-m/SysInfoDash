using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace SysInfoDash
{
    internal static class Program
    {
        private static Mutex _mutex;

        [STAThread]
        private static void Main()
        {
            // 启动耗时打点（写进 diagnose.log，便于判断“慢在哪一段”）
            Stopwatch sw = Stopwatch.StartNew();

            bool elevatedRetry = false;
            List<string> passArgs = new List<string>();
            string[] raw = Environment.GetCommandLineArgs();
            for (int i = 1; i < raw.Length; i++)
            {
                if (string.Equals(raw[i], "/elevated", StringComparison.OrdinalIgnoreCase))
                {
                    elevatedRetry = true;
                    continue;
                }
                passArgs.Add(raw[i]);
            }

            // 尽早声明 Per-Monitor V2（必须在任何窗口/控件创建之前），
            // 这样多显示器不同缩放时窗口不会被系统位图拉伸而发虚。
            try { NativeMethods.SetProcessDpiAwarenessContext(NativeMethods.DPI_AWARENESS_CONTEXT_PER_MONITOR_V2); }
            catch { try { NativeMethods.SetProcessDPIAware(); } catch { } }

            // 读取 CPU / 主板真实温度要走 MSR / EC，必须有内核驱动（需管理员权限）。
            // 但若没带传感器库（例如只拷走了 exe），不申请提权也能正常运行，只是温度显示 N/A。
            bool sensorLib = SysInfoCollector.SensorLibraryPresent();
            if (sensorLib && !IsAdministrator())
            {
                if (!RestartAsAdministrator(passArgs))
                {
                    MessageBox.Show(
                        "读取 CPU 温度需要管理员权限。\r\n已取消授权，程序将不启动。",
                        "SysInfoDash", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                return;
            }

            if (!sensorLib)
            {
                bool traySilent = false;
                for (int i = 0; i < passArgs.Count; i++)
                {
                    if (string.Equals(passArgs[i], "/tray", StringComparison.OrdinalIgnoreCase))
                    {
                        traySilent = true;
                        break;
                    }
                }
                if (!traySilent)
                {
                    MessageBox.Show(
                        "未找到 LibreHardwareMonitorLib.dll 及其依赖。\r\n" +
                        "程序仍可正常运行，但 CPU 温度会显示 N/A。\r\n\r\n" +
                        "补全依赖的方法：\r\n" +
                        "1) 下载 LibreHardwareMonitor v0.9.6 压缩包：\r\n" +
                        "   https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/releases/download/v0.9.6/LibreHardwareMonitor.zip\r\n" +
                        "2) 解压后，把其中的所有 *.dll（LibreHardwareMonitorLib.dll、HidSharp.dll 等）\r\n" +
                        "   复制到本程序所在目录：\r\n" +
                        "   " + AppDomain.CurrentDomain.BaseDirectory + "\r\n" +
                        "3) 以管理员身份重新启动本程序，即可显示真实 CPU 温度。\r\n\r\n" +
                        "（也可直接从完整版程序目录复制这些 dll，效果相同）",
                        "SysInfoDash", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }

            // 提权重启时，上一次（未提权）的实例刚退出，要稍等它把互斥体放掉，否则会误判“已在运行”
            // 而不显示窗口。这里改成每 25ms 轮询抢一次（通常 25~50ms 就成功），
            // 不再固定死等 700ms —— 那是提权重启路径上前 700ms 启动延迟的全部来源。
            bool createdNew;
            _mutex = new Mutex(true, "SysInfoDash_SingleInstance", out createdNew);
            if (!createdNew && elevatedRetry)
            {
                try { _mutex.Close(); } catch { }
                Stopwatch waitSw = Stopwatch.StartNew();
                while (true)
                {
                    Thread.Sleep(25);
                    _mutex = new Mutex(true, "SysInfoDash_SingleInstance", out createdNew);
                    if (createdNew) break;
                    try { _mutex.Close(); } catch { }
                    if (waitSw.ElapsedMilliseconds > 1500) break;   // 真的已有实例在跑
                }
            }
            if (!createdNew)
            {
                // 已经有实例在跑：不再弹“已经在运行”对话框，而是把它叫到前面来。
                // 这样用户双击图标时总能看到反应（之前的弹窗在托盘模式下很容易被当成没启动）。
                ActivateRunningInstance();
                return;
            }

            AppLog.Info("startup: precheck done in " + sw.ElapsedMilliseconds + "ms"
                + (elevatedRetry ? " (elevated relaunch)" : ""));

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e)
            {
                LogError(e.Exception);
                MessageBox.Show("程序发生异常：" + e.Exception.Message, "SysInfoDash",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                Exception ex = e.ExceptionObject as Exception;
                if (ex != null) LogError(ex);
            };

            long beforeForm = sw.ElapsedMilliseconds;
            MainForm form = new MainForm();
            AppLog.Info("startup: form constructed in " + (sw.ElapsedMilliseconds - beforeForm) + "ms (total "
                + sw.ElapsedMilliseconds + "ms)");

            Application.Run(form);

            AppLog.Info("startup: message loop exited at " + sw.ElapsedMilliseconds + "ms");
        }

        /// <summary>把已在运行的实例叫到前台（含从托盘显示）。</summary>
        private static void ActivateRunningInstance()
        {
            try
            {
                uint msg = NativeMethods.RegisterWindowMessage("SysInfoDash_Activate");
                IntPtr hwnd = FindExistingWindow();
                if (hwnd != IntPtr.Zero && msg != 0)
                    NativeMethods.PostMessage(hwnd, msg, IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception ex)
            {
                AppLog.Warn("activate-instance", ex);
            }
        }

        // 按窗口标题找已有实例的窗口（标题固定为 SysInfoDash，且已用互斥体保证只有一个）。
        // 托盘模式下窗口只是 Hide()，句柄仍在，PostMessage 依然能送达。
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        private static IntPtr FindExistingWindow()
        {
            try
            {
                IntPtr h = FindWindow(null, "SysInfoDash");
                if (h != IntPtr.Zero) return h;

                // 兜底：枚举进程名匹配的窗口
                Process[] ps = Process.GetProcessesByName("SysInfoDash");
                foreach (Process p in ps)
                {
                    try
                    {
                        if (p.MainWindowHandle != IntPtr.Zero) return p.MainWindowHandle;
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("find-window", ex);
            }
            return IntPtr.Zero;
        }

        private static bool IsAdministrator()
        {
            try
            {
                System.Security.Principal.WindowsIdentity identity =
                    System.Security.Principal.WindowsIdentity.GetCurrent();
                System.Security.Principal.WindowsPrincipal principal =
                    new System.Security.Principal.WindowsPrincipal(identity);
                return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        private static bool RestartAsAdministrator(List<string> passArgs)
        {
            try
            {
                string arguments = "/elevated";
                for (int i = 0; i < passArgs.Count; i++)
                {
                    arguments += " " + QuoteArg(passArgs[i]);
                }

                ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath);
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                psi.Arguments = arguments;
                Process.Start(psi);
                return true;
            }
            catch
            {
                // UAC 被取消时抛 Win32Exception(1223)
                return false;
            }
        }

        private static string QuoteArg(string a)
        {
            if (a == null) return "";
            if (a.IndexOf(' ') < 0) return a;
            return "\"" + a + "\"";
        }

        private static void LogError(Exception ex)
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SysInfoDash");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.AppendAllText(
                    Path.Combine(dir, "error.log"),
                    "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + ex + Environment.NewLine);
            }
            catch { }
        }
    }
}
