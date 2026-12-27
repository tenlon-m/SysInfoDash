using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace SysInfoDash
{
    /// <summary>主题配色。</summary>
    internal class Palette
    {
        public Color Bg, Border, Text, Dim, Slot, Warn;
        public Color NetDl;   // 把手/面板里的“下载”专用色：不能和显存（GpuMem）同色，否则把手上两条分不清
        public Color Cpu, Mem, Gpu, GpuMem, Net, Temp, Disk, ReadLed, WriteLed;
    }

    /// <summary>桌面小窗口：紧凑信息面板 + 贴边吸附 + 悬浮显隐 + 托盘。</summary>
    public class MainForm : Form
    {
        // ---------- 布局尺寸（随字号缩放，由 ComputeLayout 计算） ----------
        private int PanelW = 268;
        private int RowH = 20;
        private int RowGap = 5;
        private int PadX = 10;
        private int PadY = 10;
        private int LabelW = 56;
        private int BarW = 70;
        private int HandleLen = 120;      // 把手长度
        private int HandleThick = 14;     // 把手厚度（10 太细，贴到屏幕边缘时几乎看不出来，14 更明显）
        private int DockEdgePx = 14;     // 吸附判定阈值
        private float _s = 1f;           // 字号缩放系数 = FontSize / 9
        private int _barH = 8;           // 条形高度（随字号缩放）
        private int _textOffY = 3;       // 文字纵向偏移（随字号缩放）
        private int _ledOffY = 6;        // 指示灯纵向偏移（随字号缩放）
        private int SepH = 9;            // 类别分隔线的带宽（随字号缩放）

        private SysInfoCollector _collector;
        private AppConfig _config;
        private NotifyIcon _tray;
        private ContextMenuStrip _menu;
        private bool _menuBuilt;   // 菜单项是否已按需构建（见 EnsureMenuBuilt）
        private ZombieCleanerForm _cleaner;
        private System.Windows.Forms.Timer _uiTimer;
        private int _tick;
        private int _raiseMs = -100000;   // 上次把把手提到最前的时刻（TickCount）
        private int _hoverSince = -100000; // 开始悬停的时刻（TickCount），到点才展开
        private int _hoverArmed;          // 1=本次悬停还没展开过，避免展开后又反复触发
        private string _tipText = "";     // 气泡当前内容，用来避免同样的文字每 200ms 重弹一次
        private SysInfoSnapshot _lastSnap;   // 上次重绘时用的快照，用于“有新数据才重绘”

        private Palette _p;
        private Font _font;
        private Font _smallFont;
        private float _dpi = 1f;               // 实际DPI / 96，用于物理像素换算
        private int _dpiForFont = 96;          // 当前屏幕 DPI（100% = 96），用于重算字体

        // 贴边状态机（状态、几何、配置同步都在 DockController 里，窗口只负责鼠标与绘制）
        private DockLayout _dockLayout = new DockLayout();
        private DockController _dockCtl;

        private bool _dragging;
        private Point _dragScreenStart;   // 拖动起点（屏幕坐标，避免客户端坐标反馈导致滞后）
        private Point _winStart;

        // 把手悬停：延迟 400ms 才展开，避免鼠标扫过边缘时误展开；悬停时显示实时数值气泡
        private System.Windows.Forms.Timer _hoverTimer;
        private ToolTip _tip;
        private bool _hovering;

        // 菜单引用（用于刷新勾选状态）
        private ToolStripMenuItem _miToggle;
        private ToolStripMenuItem _miAuto;
        private ToolStripMenuItem _miStartHidden;
        private ToolStripMenuItem _miUndock;
        private Dictionary<string, ToolStripMenuItem> _itemChecks = new Dictionary<string, ToolStripMenuItem>();
        private Dictionary<string, ToolStripMenuItem[]> _modeChecks = new Dictionary<string, ToolStripMenuItem[]>();
        private ToolStripMenuItem[] _unitChecks = new ToolStripMenuItem[3];
        private ToolStripMenuItem[] _themeChecks = new ToolStripMenuItem[2];
        private ToolStripMenuItem[] _fontChecks;   // 字号菜单项（8~12）
        private ToolStripMenuItem _miTopMost;       // 置顶显示
        private ToolStripMenuItem _miClickThrough;  // 鼠标穿透
        private ToolStripMenuItem[] _opacityChecks = new ToolStripMenuItem[5];   // 透明度 100/80/60/40/20
        private Dictionary<string, ToolStripMenuItem> _dockMetricChecks = new Dictionary<string, ToolStripMenuItem>();   // 把手显示指标勾选项

        public MainForm()
        {
            Text = "SysInfoDash";
            Stopwatch csw = Stopwatch.StartNew();
            _config = AppConfig.Load();
            long mLoad = csw.ElapsedMilliseconds;
            ComputeLayout();
            ApplyTheme();
            long mCfg = csw.ElapsedMilliseconds;
            AppLog.Info("ctor: load=" + mLoad + " layout=" + (mCfg - mLoad));

            // 进程为 Per-Monitor DPI aware，所有窗口坐标均为物理像素；
            // 布局按 96 基准设计，这里取实际缩放系数（>1 放大，=1 不变）
            try { using (Graphics g = CreateGraphics()) _dpi = g.DpiX / 96f; } catch { }
            if (_dpi <= 0f) _dpi = 1f;

            // 字体用“像素”为单位：这样字号只跟逻辑布局有关，不会在 150%/200% 屏上
            // 被 GDI+ 按点值放大一次、再被 ScaleTransform 放大一次（双重放大）。
            _font = MakeFont(_config.FontSize);
            _smallFont = MakeFont(Math.Max(6f, _config.FontSize * 0.833f));
            long mFont = csw.ElapsedMilliseconds;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = _config.TopMost;          // 按配置决定是否置顶（默认置顶）
            Opacity = _config.Opacity;          // 按配置设置不透明度
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            AutoScaleMode = AutoScaleMode.None;

            // 贴边状态机：尺寸参数跟随字号（ComputeLayout 已算好），DPI 用委托实时读取，
            // 这样多显示器换屏（WM_DPICHANGED）后无需重建控制器。
            _dockLayout.HandleLen = HandleLen;
            _dockLayout.HandleThick = HandleThick;
            _dockLayout.EdgePx = DockEdgePx;
            _dockCtl = new DockController(this, _config, _dockLayout,
                delegate { return DesiredSize(); }, delegate { return (double)_dpi; });

            // 右键菜单有 20+ 项（还带多层子菜单），构造实测 25ms 左右，属于纯启动开销。
            // 这里先挂一个空菜单（几乎零成本），第一次右键或托盘点击时再按需填充。
            _menu = new ContextMenuStrip();
            _menu.ShowImageMargin = false;
            // 关键：ShowImageMargin=false 会让勾选标记没有绘制区域，
            // 必须开启 ShowCheckMargin 才会预留“勾选列”，否则 √ 永远不显示。
            _menu.ShowCheckMargin = true;
            _menu.Opening += delegate(object s, System.ComponentModel.CancelEventArgs e)
            {
                EnsureMenuBuilt();
                RefreshMenuChecks();
            };
            ContextMenuStrip = _menu;
            long mMenu = csw.ElapsedMilliseconds;

            // 悬停提示（把手上显示所选指标的实时数值）
            ActivateMessage();     // 提前注册“叫醒已有窗口”的消息号
            _tip = new ToolTip();
            _tip.InitialDelay = 500;
            _tip.ReshowDelay = 0;
            _tip.AutoPopDelay = 30000;
            _tip.ShowAlways = true;

            _hoverTimer = new System.Windows.Forms.Timer();
            _hoverTimer.Interval = 400;     // 悬停 0.4 秒再展开，避免鼠标扫过屏幕边缘就误展开
            _hoverTimer.Tick += delegate(object s, EventArgs e) { OnHoverElapsed(); };

            // 采集器不在这里创建：SysInfoCollector 的构造函数要建多个性能计数器、
            // 枚举网卡与磁盘实例（几十毫秒），放在窗口显示之后创建可以让首帧立刻出来。
            // 见 EnsureCollector()。

            _uiTimer = new System.Windows.Forms.Timer();
            _uiTimer.Interval = 200;
            _uiTimer.Tick += delegate(object s, EventArgs e) { OnUiTick(); };
            _uiTimer.Start();

            BuildTray();

            // 启动耗时分解：配置/字体/菜单/托盘各占多少。只有一行，用来指导后续提速。
            AppLog.Info("ctor: cfg=" + mCfg + " font=" + (mFont - mCfg) + " menu=" + (mMenu - mFont)
                + " tray=" + (csw.ElapsedMilliseconds - mMenu) + " total=" + csw.ElapsedMilliseconds + "ms");
        }

        // ================= 窗口生命周期 =================

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            SyncAutoStart();   // 自愈：使开机启动项与当前 exe 位置保持一致
            Size sz = DesiredSize();
            SetBounds(0, 0, sz.Width, sz.Height);

            // 恢复上次的贴边状态（展开/把手）与位置
            _dockCtl.RestoreFromConfig();
            if (!_dockCtl.IsDocked) ApplyStartupPosition();

            // 通过开机启动项（带 /tray 参数）拉起时，直接隐藏到托盘
            if (LaunchedToTray())
            {
                Hide();
                EnsureCollector();   // 隐藏时不会绘制，采集可以立刻开始
            }

            // 应用不透明度与鼠标穿透（需在窗口句柄创建后设置）
            this.Opacity = _config.Opacity;
            ApplyClickThrough();

            // 调试/快捷入口：带 /cleaner 启动时直接打开僵尸进程清理面板
            foreach (string a in Environment.GetCommandLineArgs())
                if (a.Equals("/cleaner", StringComparison.OrdinalIgnoreCase)) { ShowZombieCleaner(); break; }
        }

        private static bool LaunchedToTray()
        {
            foreach (string a in Environment.GetCommandLineArgs())
                if (a.Equals("/tray", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // 窗口已经显示出来（首帧画完）之后再启动采集：SysInfoCollector 构造要建
        // 多个性能计数器、枚举网卡与磁盘实例，把它挪出启动路径，窗口出现得更快。
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            AppLog.Info("window shown");
            EnsureCollector();
        }

        private void EnsureCollector()
        {
            if (_collector != null) return;
            try
            {
                _collector = new SysInfoCollector();
                AppLog.Info("collector started");
            }
            catch (Exception ex)
            {
                AppLog.Warn("collector-start", ex);
            }
        }

        // ================= 鼠标穿透（点击穿透到下层窗口） =================
        // 通过 WS_EX_TRANSPARENT 扩展样式实现：窗口照常显示，但鼠标点击会穿透到后面的窗口。
        // 适合做桌面挂件；开启后本窗口无法接收鼠标事件（不能拖动/右键），
        // 需通过托盘图标右键菜单关闭“鼠标穿透”后再操作窗口。
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        private void ApplyClickThrough()
        {
            if (IsDisposed) return;
            IntPtr h = this.Handle;
            if (h == IntPtr.Zero) return;
            int ex = GetWindowLong(h, GWL_EXSTYLE);
            if (_config.ClickThrough)
                ex |= WS_EX_TRANSPARENT;
            else
                ex &= ~WS_EX_TRANSPARENT;
            SetWindowLong(h, GWL_EXSTYLE, ex);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            Cleanup();
        }

        private void Cleanup()
        {
            try
            {
                if (_dockCtl != null) _dockCtl.SyncConfig();   // 贴边位置/折叠状态落盘
                if (_dockCtl == null || _dockCtl.State == DockState.Free)
                {
                    _config.PosX = Left;
                    _config.PosY = Top;
                }
                _config.Save();
                if (_collector != null) { _collector.Dispose(); _collector = null; }
                if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
                if (_uiTimer != null) { _uiTimer.Stop(); _uiTimer.Dispose(); _uiTimer = null; }
                if (_font != null) _font.Dispose();
                if (_smallFont != null) _smallFont.Dispose();
            }
            catch (Exception ex) { AppLog.Warn("cleanup", ex); }
        }

        private void ExitApp()
        {
            try
            {
                if (_dockCtl != null) _dockCtl.SyncConfig();
                if (_dockCtl == null || _dockCtl.State == DockState.Free)
                {
                    _config.PosX = Left;
                    _config.PosY = Top;
                }
                _config.Save();
                if (_collector != null) { _collector.Dispose(); _collector = null; }
                if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
                if (_uiTimer != null) { _uiTimer.Stop(); _uiTimer.Dispose(); _uiTimer = null; }
            }
            catch (Exception ex) { AppLog.Warn("exit-app", ex); }
            Application.Exit();
        }

        // ================= 高 DPI / 二次启动激活 =================

        private const int WM_DPICHANGED = 0x02E0;
        private static uint _activateMsg;

        /// <summary>以“像素”为单位构造字体，配合 OnPaint 里的 ScaleTransform 做统一逻辑缩放。</summary>
        private static Font MakeFont(float points)
        {
            return new Font("Segoe UI", points * 96f / 72f, FontStyle.Regular, GraphicsUnit.Pixel);
        }

        /// <summary>其它实例发来“显示已有窗口”消息时的消息号（同一个字符串全系统一致）。</summary>
        private static uint ActivateMessage()
        {
            if (_activateMsg == 0)
                _activateMsg = NativeMethods.RegisterWindowMessage("SysInfoDash_Activate");
            return _activateMsg;
        }

        // 从窗口句柄读实际 DPI（多显示器时每块屏可能不同）；拿不到就保持当前值
        private void RefreshDpiFromWindow()
        {
            try
            {
                if (!IsHandleCreated) return;
                uint dpi = NativeMethods.GetDpiForWindow(this.Handle);
                if (dpi >= 72 && dpi <= 480)
                {
                    _dpiForFont = (int)dpi;
                    _dpi = dpi / 96f;
                }
            }
            catch (Exception ex) { AppLog.Warn("dpi-refresh", ex); }
        }

        // DPI 变化后：重算贴边几何（把手尺寸以物理像素计），窗口回到正确尺寸
        private void OnDpiChangedInternal()
        {
            try
            {
                if (_dockCtl != null && _dockCtl.IsDocked)
                {
                    if (_dockCtl.State == DockState.DockedHandle) _dockCtl.Collapse();
                    else _dockCtl.Expand();
                }
                else
                {
                    ResizeToContent();
                }
                Invalidate();
            }
            catch (Exception ex) { AppLog.Warn("dpi-change", ex); }
        }

        // 被第二个实例唤醒：从托盘/隐藏状态显示出来并置顶一次，让用户“看得见反应”
        private void BringToFrontFromOtherInstance()
        {
            try
            {
                if (!Visible) Show();
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                TopMost = true;
                Activate();
                Invalidate();
            }
            catch (Exception ex) { AppLog.Warn("activate", ex); }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_DPICHANGED)
            {
                RefreshDpiFromWindow();
                OnDpiChangedInternal();
                base.WndProc(ref m);
                return;
            }
            if (_activateMsg != 0 && (uint)m.Msg == _activateMsg)
            {
                BringToFrontFromOtherInstance();
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // 句柄创建后才知道真正的屏幕 DPI（Per-Monitor 下每个窗口可能不同）
            RefreshDpiFromWindow();
        }

        // ================= 尺寸与位置 =================

        private bool Show(string id) { return _config.Show.ContainsKey(id) && _config.Show[id]; }
        private string Mode(string id) { return _config.Mode.ContainsKey(id) ? _config.Mode[id] : AppConfig.ModeBoth; }

        private int CountRows()
        {
            SysInfoSnapshot snap = (_collector != null) ? _collector.Current : null;
            int n = 0;
            if (Show(AppConfig.ItemCpu)) n++;
            if (Show(AppConfig.ItemCpuSpeed)) n++;
            if (Show(AppConfig.ItemCpuTemp)) n++;
            if (Show(AppConfig.ItemCpuFan)) n++;
            if (Show(AppConfig.ItemMem)) n++;
            if (Show(AppConfig.ItemCommit)) n++;
            if (Show(AppConfig.ItemGpu)) n++;
            if (Show(AppConfig.ItemGpuMem))
            {
                n++;
                if (snap != null && snap.GpuSharedTotalMB > 0) n++;
            }
            if (Show(AppConfig.ItemGpuPower)) n++;
            if (Show(AppConfig.ItemGpuFan)) n++;
            if (Show(AppConfig.ItemNet)) n++;
            if (Show(AppConfig.ItemNetTotal)) n++;
            if (Show(AppConfig.ItemDisk))
                n += (snap != null && snap.Disks.Count > 0) ? snap.Disks.Count : 1;
            if (Show(AppConfig.ItemDiskAct)) n++;
            if (Show(AppConfig.ItemDiskIo)) n++;
            if (Show(AppConfig.ItemUptime)) n++;
            // 没有电池的机器（台式机）不占这一行
            if (Show(AppConfig.ItemBattery) && snap != null && snap.HasBattery) n++;
            return n;
        }

        // ---------- 分组（类别之间画一条细分隔线） ----------
        // 组顺序：CPU → 内存 → GPU → 网络 → 磁盘 → 系统
        private bool HasCpuGroup()
        {
            return Show(AppConfig.ItemCpu) || Show(AppConfig.ItemCpuSpeed)
                || Show(AppConfig.ItemCpuTemp) || Show(AppConfig.ItemCpuFan);
        }

        private bool HasMemGroup() { return Show(AppConfig.ItemMem) || Show(AppConfig.ItemCommit); }

        private bool HasGpuGroup()
        {
            return Show(AppConfig.ItemGpu) || Show(AppConfig.ItemGpuMem)
                || Show(AppConfig.ItemGpuPower) || Show(AppConfig.ItemGpuFan);
        }

        private bool HasNetGroup() { return Show(AppConfig.ItemNet) || Show(AppConfig.ItemNetTotal); }

        private bool HasDiskGroup()
        {
            return Show(AppConfig.ItemDisk) || Show(AppConfig.ItemDiskAct) || Show(AppConfig.ItemDiskIo);
        }

        private bool HasSysGroup(SysInfoSnapshot snap)
        {
            return Show(AppConfig.ItemUptime) || (Show(AppConfig.ItemBattery) && snap != null && snap.HasBattery);
        }

        /// <summary>可见分组数 - 1 = 需要画的分隔线条数（用来算窗口高度）。</summary>
        private int SeparatorCount(SysInfoSnapshot snap)
        {
            int groups = 0;
            if (HasCpuGroup()) groups++;
            if (HasMemGroup()) groups++;
            if (HasGpuGroup()) groups++;
            if (HasNetGroup()) groups++;
            if (HasDiskGroup()) groups++;
            if (HasSysGroup(snap)) groups++;
            return (groups > 1) ? groups - 1 : 0;
        }

        private Size DesiredSize()
        {
            SysInfoSnapshot snap = (_collector != null) ? _collector.Current : null;
            int rows = CountRows();
            int seps = SeparatorCount(snap);
            int h = PadY * 2 + rows * RowH + (rows > 0 ? (rows - 1) * RowGap : 0) + seps * SepH;
            if (h < PadY * 2 + RowH) h = PadY * 2 + RowH;
            return new Size(ScalePx(PanelW), ScalePx(h));
        }

        // 依据字号计算所有布局尺寸，使整个窗口随字号整体缩放
        private void ComputeLayout()
        {
            _s = (_config != null && _config.FontSize > 0) ? _config.FontSize / 9f : 1f;
            if (_s <= 0) _s = 1f;
            PanelW = (int)Math.Round(268 * _s);
            RowH = (int)Math.Round(20 * _s);
            RowGap = (int)Math.Round(5 * _s);
            PadX = (int)Math.Round(10 * _s);
            PadY = (int)Math.Round(10 * _s);
            LabelW = (int)Math.Round(56 * _s);
            BarW = (int)Math.Round(70 * _s);
            HandleLen = (int)Math.Round(120 * _s);
            HandleThick = (int)Math.Round(14 * _s);
            DockEdgePx = (int)Math.Round(14 * _s);
            _barH = (int)Math.Round(8 * _s);
            _textOffY = (int)Math.Round(3 * _s);
            _ledOffY = (int)Math.Round(6 * _s);
            SepH = (int)Math.Round(9 * _s);   // 类别之间分隔线的带宽
        }

        // 96 基准逻辑像素 → 物理像素
        private int ScalePx(int logical) { return (int)Math.Round(logical * _dpi); }

        private void ResizeToContent()
        {
            Size want = DesiredSize();
            if (_dockCtl.State == DockState.Free)
            {
                if (Width != want.Width || Height != want.Height)
                    SetBounds(Left, Top, want.Width, want.Height);
            }
            else if (_dockCtl.State == DockState.DockedExpanded)
            {
                Rectangle r = _dockCtl.Rect(false);
                if (Width != r.Width || Height != r.Height)
                    SetBounds(r.X, r.Y, r.Width, r.Height);
            }
        }

        private static bool IsOnScreen(Point p)
        {
            foreach (Screen s in Screen.AllScreens)
                if (s.Bounds.Contains(p)) return true;
            return false;
        }

        private void ApplyStartupPosition()
        {
            if (_config.PosX >= 0 && _config.PosY >= 0 && IsOnScreen(new Point(_config.PosX, _config.PosY)))
            {
                Location = new Point(_config.PosX, _config.PosY);
            }
            else
            {
                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                Location = new Point(wa.Right - Width - 20, wa.Bottom - Height - 20);
            }
            // 左上角虽在屏幕内，窗口也可能大半在屏幕外，统一自愈
            EnsureWindowVisible();
        }

        // 把窗口左上角限制在虚拟桌面内，保证至少 48x24 像素可见
        private static Point ClampToVirtualScreen(Point pt, Size size)
        {
            Rectangle vs = SystemInformation.VirtualScreen;
            const int keepW = 48;
            const int keepH = 24;
            int minX = vs.Left - size.Width + keepW;
            int maxX = vs.Right - keepW;
            int minY = vs.Top - size.Height + keepH;
            int maxY = vs.Bottom - keepH;
            int x = Math.Max(minX, Math.Min(maxX, pt.X));
            int y = Math.Max(minY, Math.Min(maxY, pt.Y));
            return new Point(x, y);
        }

        // 窗口若基本落在所有屏幕之外，则拉回主屏右下角（兜底自愈）
        private void EnsureWindowVisible()
        {
            try
            {
                // 贴边（展开/把手）状态下位置由 DockController.Rect 依屏幕工作区计算，必然在屏内；
                // 把手宽度只有 8~10px，若按"可见面积"判定会被误判成出屏而强行重置位置
                if (_dockCtl.State != DockState.Free) return;
                Rectangle wr = new Rectangle(Location, Size);
                bool ok = false;
                foreach (Screen scr in Screen.AllScreens)
                {
                    Rectangle inter = Rectangle.Intersect(wr, scr.WorkingArea);
                    if (inter.Width >= 48 && inter.Height >= 24) { ok = true; break; }
                }
                if (ok) return;

                _dockCtl.Undock();
                Size want = DesiredSize();
                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                SetBounds(wa.Right - want.Width - 20, wa.Bottom - want.Height - 20, want.Width, want.Height);
            }
            catch (Exception ex) { AppLog.Warn("startup-position", ex); }
        }

        // 菜单"重置窗口位置"：拉回鼠标所在屏幕的右下角
        private void ResetWindowPosition()
        {
            try
            {
                _dockCtl.Undock();
                Size want = DesiredSize();
                Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
                SetBounds(wa.Right - want.Width - 20, wa.Bottom - want.Height - 20, want.Width, want.Height);
                if (!Visible) Show();
                Activate();
                Invalidate();
            }
            catch (Exception ex) { AppLog.Warn("ensure-visible", ex); }
        }

        // 打开清理面板：0=大模型占用页（显存/内存），1=僵尸进程页。
        // 只列候选 + 人工勾选 + 二次确认，绝不自动结束进程。
        private void ShowZombieCleaner()
        {
            ShowZombieCleaner(0);
        }

        private void ShowZombieCleaner(int page)
        {
            try
            {
                if (_cleaner != null && !_cleaner.IsDisposed)
                {
                    if (!_cleaner.Visible) _cleaner.Show();
                    _cleaner.Activate();
                    _cleaner.SelectPage(page);
                    return;
                }
                _cleaner = new ZombieCleanerForm();
                _cleaner.Show();
                _cleaner.SelectPage(page);
            }
            catch (Exception ex) { AppLog.Warn("zombie-cleaner", ex); }
        }

        // ================= 定时刷新 =================

        private void OnUiTick()
        {
            _tick++;

            // 重绘策略：采集线程每 500ms 生成一个新快照，UI 每 200ms 检查一次引用是否变化。
            // 只在“真的有新数据”时重绘，既不重复画同一帧，也不会跳过任何一帧。
            SysInfoSnapshot snap = (_collector != null) ? _collector.Current : null;
            if (!ReferenceEquals(snap, _lastSnap))
            {
                _lastSnap = snap;
                Invalidate();
                if (_hovering) ShowHandleTip();     // 悬停气泡跟着刷新
            }
            else if (_dockCtl.State == DockState.DockedHandle)
            {
                Invalidate();   // 折叠成把手时窗口只有几像素，重绘几乎无成本
            }

            if (_tick % 5 == 0)
                ResizeToContent();

            // 拖拽中丢失鼠标捕获（如 Alt+Tab 打断）时结束拖拽，避免窗口卡在屏幕外
            if (_dragging && !Capture)
            {
                _dragging = false;
                EnsureWindowVisible();
                TryDock();
            }

            // 位置自愈：窗口绝大部分落到屏幕外时自动拉回可见区域
            EnsureWindowVisible();

            // 悬浮托盘图标时显示系统信息：定期把最新快照写入托盘 ToolTip
            UpdateTrayTooltip();

            // 贴边状态自愈 + 悬停判定：不依赖 MouseEnter/MouseLeave 消息
            UpdateDockHover();
        }

        // ================= 贴边悬停（轮询判定） =================

        /// <summary>
        /// 用光标位置直接判定悬停，而不是只靠 MouseEnter/MouseLeave。
        /// 原因：窗口只有 6~10px 宽，鼠标消息很容易丢——窗口在光标下自动收合/展开、
        /// 分层窗口（半透明）重绘、其它置顶窗口覆盖、开了“鼠标穿透”时，都收不到 MouseEnter，
        /// 表现就是“偶尔悬停了也不展开、偶尔还卡住不收回”。每 200ms 用 Cursor.Position 判一次最稳。
        /// </summary>
        private void UpdateDockHover()
        {
            if (_dragging) return;
            if (_menu != null && _menu.Visible) return;   // 右键菜单打开时不抢

            Point cur = Cursor.Position;

            if (_dockCtl.State == DockState.DockedHandle)
            {
                EnsureHandleVisible();
                Rectangle hr = new Rectangle(PointToScreen(Point.Empty), Size);
                hr.Inflate(4, 4);   // 边缘几像素也算进去，手不必“正中”把手
                if (hr.Contains(cur))
                {
                    if (!_hovering) StartHover();
                    // 展开不依赖 MouseEnter / 计时器：每 200ms 轮询里按时间判定，
                    // 就算鼠标消息丢了、计时器被反复重启，也一定会在 0.4 秒后展开
                    else if (_hoverArmed == 1 && Environment.TickCount - _hoverSince >= 400)
                        ExpandFromHandle();
                }
                else if (_hovering) StopHover();
            }
            else if (_dockCtl.State == DockState.DockedExpanded)
            {
                Rectangle r = new Rectangle(PointToScreen(Point.Empty), Size);
                r.Inflate(2, 2);
                if (!r.Contains(cur)) CollapseToHandle();
            }
        }

        /// <summary>
        /// 把手自愈：尺寸被系统改成 0/位置与工作区不符时重新摆好；
        /// 每隔几秒把把手重新提到最前（不抢焦点），避免被别的置顶窗口压住而“看不见”。
        /// </summary>
        private void EnsureHandleVisible()
        {
            try
            {
                Rectangle want = _dockCtl.Rect(true);
                if (Width <= 0 || Height <= 0 || Bounds != want)
                {
                    _dockCtl.Reapply();
                    AppLog.Info("handle: reapplied bounds -> " + want.Width + "x" + want.Height
                        + " at " + want.X + "," + want.Y);
                    Invalidate();
                }

                // 置顶修复：仅当用户开启了“置顶显示”，且当前确实是 TopMost 窗口
                if (_config.TopMost && TopMost)
                {
                    int now = Environment.TickCount;
                    if (now - _raiseMs > 3000)
                    {
                        _raiseMs = now;
                        NativeMethods.SetWindowPos(Handle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                    }
                }
            }
            catch (Exception ex) { AppLog.Warn("handle-visible", ex); }
        }

        // ================= 贴边吸附 / 悬浮显隐 =================

        private void TryDock() { _dockCtl.TryDockFromBounds(); }

        private void ExpandFromHandle()
        {
            StopHover();
            _dockCtl.Expand();
            _hoverSince = Environment.TickCount;   // 展开后重新计时，离开判定用
            AppLog.Info("handle: expand from handle -> " + Width + "x" + Height);
            Invalidate();
        }

        private void CollapseToHandle()
        {
            _dockCtl.Collapse();
            RaiseTopMostNow();   // 收成把手的瞬间就提到最前，别等 3 秒轮询，否则刚收起来那一下会“看不见”
            Invalidate();
        }

        /// <summary>立刻把窗口重新提到置顶（不移动、不改尺寸、不抢焦点）。</summary>
        private void RaiseTopMostNow()
        {
            try
            {
                if (_config.TopMost && TopMost)
                {
                    _raiseMs = Environment.TickCount;
                    NativeMethods.SetWindowPos(Handle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                        NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                }
            }
            catch (Exception ex) { AppLog.Warn("raise-topmost", ex); }
        }

        private void UndockToFree()
        {
            _dockCtl.Undock();
            Invalidate();
        }

        // ================= 鼠标交互 =================

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                StopHover();
                if (_dockCtl.State != DockState.Free) _dockCtl.Undock();
                _dragging = true;
                _dragScreenStart = Cursor.Position;
                _winStart = new Point(Left, Top);
                Capture = true;   // 捕获鼠标，拖动时即使光标移出窗口也能持续收到 MouseMove，避免卡顿/不跟手
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging)
            {
                // 用屏幕坐标计算，避免客户端坐标随窗口移动产生反馈滞后
                Point p = Cursor.Position;
                Point target = new Point(_winStart.X + (p.X - _dragScreenStart.X),
                                         _winStart.Y + (p.Y - _dragScreenStart.Y));
                target = ClampToVirtualScreen(target, Size);   // 禁止把窗口拖出屏幕
                Left = target.X;
                Top = target.Y;
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragging)
            {
                _dragging = false;
                Capture = false;
                EnsureWindowVisible();
                TryDock();
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            // 鼠标碰到把手：不立即展开（避免扫过屏幕边缘就弹出来），
            // 先起 400ms 计时器，同时把所选指标的实时值显示在气泡里。
            if (_dockCtl.IsHandle) StartHover();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            // 把手状态交给 UpdateDockHover 轮询判定：气泡弹出、分层窗口重绘、
            // 别的置顶窗口掠过都会产生瞬态 Leave，若在这里就收起，
            // 悬停计时器会被反复重置，表现就是“悬停很久也不展开”。
            if (!_dockCtl.IsHandle) StopHover();
        }

        // ================= 把手悬停 =================

        private void StartHover()
        {
            if (_hovering) { ShowHandleTip(); return; }   // 已在悬停：只刷新气泡，绝不重启展开计时
            _hovering = true;
            _hoverSince = Environment.TickCount;
            _hoverArmed = 1;
            if (_hoverTimer != null)
            {
                _hoverTimer.Stop();
                _hoverTimer.Start();   // 快路径：正常情况 400ms 到点就展开
            }
            ShowHandleTip();
        }

        private void StopHover()
        {
            _hovering = false;
            _hoverArmed = 0;
            _tipText = "";
            if (_hoverTimer != null) _hoverTimer.Stop();
            if (_tip != null) _tip.RemoveAll();
        }

        private void OnHoverElapsed()
        {
            if (_hoverTimer != null) _hoverTimer.Stop();
            if (!_hovering || _hoverArmed != 1) return;
            if (Environment.TickCount - _hoverSince < 350) return;   // 计时器被提前重启过，等下一轮
            ExpandFromHandle();
        }

        // 把手上悬停时用气泡显示“选中指标”的实时数值；数据变化时刷新，但保持气泡可见
        private void ShowHandleTip()
        {
            if (_tip == null || !_hovering) return;
            List<string> ids = DockMetrics.Valid(_config);
            string text = DockMetrics.TooltipText(ids, (_collector != null) ? _collector.Current : null, _config.Unit);
            if (String.IsNullOrEmpty(text)) { _tip.RemoveAll(); _tipText = ""; return; }
            // 文字没变就不重新弹：每 200ms 重弹一次会让气泡闪，也会让鼠标悬停判定被打断
            if (text == _tipText) return;
            _tipText = text;
            _tip.Show(text, this, Width / 2 + 6, Height / 2);   // 不设时长：悬停期间常显，收起时 RemoveAll
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            // 最小化 / 被系统以 0 尺寸 DC 绘制 / 离屏 DrawToBitmap 时会画出无效矩形，
            // DrawString 会抛“参数无效”（历史 error.log 里 2026-12-02 那条就是这么来的）。
            // 这种帧直接跳过，其余异常也只记日志，绝不因为画坏一帧就弹框或崩掉。
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            try { PaintCore(e.Graphics); }
            catch (Exception ex) { AppLog.Warn("paint", ex); }
        }

        private void PaintCore(Graphics g)
        {
            // DPI 系数兜底：极小/极大值会让 ScaleTransform 与尺寸换算崩
            float dpi = (_dpi > 0.1f && _dpi < 8f) ? _dpi : 1f;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            // 把 96 基准逻辑坐标映射到物理像素（高DPI时放大，100%时不变）
            g.ScaleTransform(dpi, dpi);
            Palette p = _p;

            if (_dockCtl.IsHandle)
            {
                int hw = Math.Max(1, (int)Math.Round(ClientSize.Width / dpi));
                int hh = Math.Max(1, (int)Math.Round(ClientSize.Height / dpi));
                HandleRenderer.Draw(g, hw, hh, _dockCtl.Edge, p, HandleLen,
                    DockMetrics.Valid(_config), (_collector != null) ? _collector.Current : null);
                return;
            }

            // 客户区物理像素 → 逻辑像素
            int w = Math.Max(1, (int)Math.Round(ClientSize.Width / dpi));
            int h = Math.Max(1, (int)Math.Round(ClientSize.Height / dpi));
            using (GraphicsPath path = GraphicsUtil.RoundedPath(1, 1, w - 2, h - 2, 8))
            using (Brush bg = new SolidBrush(p.Bg))
            using (Pen border = new Pen(p.Border))
            {
                g.FillPath(bg, path);
                g.DrawPath(border, path);
            }

            SysInfoSnapshot s = (_collector != null) ? _collector.Current : null;
            int y = PadY;
            bool firstGroup = true;
            using (Brush text = new SolidBrush(p.Text))
            {
                // ---- CPU 组 ----
                if (HasCpuGroup())
                {
                    if (!firstGroup) y = DrawSeparator(g, y);
                    firstGroup = false;
                    if (Show(AppConfig.ItemCpu)) y = DrawCpuRow(g, s, y, text);
                    if (Show(AppConfig.ItemCpuSpeed)) y = DrawFreqRow(g, s, y, text);
                    if (Show(AppConfig.ItemCpuTemp)) y = DrawTempRow(g, s, y, text);
                    if (Show(AppConfig.ItemCpuFan)) y = DrawCpuFanRow(g, s, y, text);
                }

                // ---- 内存组 ----
                if (HasMemGroup())
                {
                    if (!firstGroup) y = DrawSeparator(g, y);
                    firstGroup = false;
                    if (Show(AppConfig.ItemMem)) y = DrawMemRow(g, s, y, text);
                    if (Show(AppConfig.ItemCommit)) y = DrawCommitRow(g, s, y, text);
                }

                // ---- GPU 组 ----
                if (HasGpuGroup())
                {
                    if (!firstGroup) y = DrawSeparator(g, y);
                    firstGroup = false;
                    if (Show(AppConfig.ItemGpu)) y = DrawGpuRow(g, s, y, text);
                    if (Show(AppConfig.ItemGpuMem))
                    {
                        y = DrawGpuMemRow(g, s, y, text);
                        if (s != null && s.GpuSharedTotalMB > 0)
                            y = DrawGpuSharedRow(g, s, y, text);
                    }
                    if (Show(AppConfig.ItemGpuPower)) y = DrawGpuPowerRow(g, s, y, text);
                    if (Show(AppConfig.ItemGpuFan)) y = DrawGpuFanRow(g, s, y, text);
                }

                // ---- 网络组 ----
                if (HasNetGroup())
                {
                    if (!firstGroup) y = DrawSeparator(g, y);
                    firstGroup = false;
                    if (Show(AppConfig.ItemNet)) y = DrawNetRow(g, s, y, text);
                    if (Show(AppConfig.ItemNetTotal)) y = DrawNetTotalRow(g, s, y, text);
                }

                // ---- 磁盘组 ----
                if (HasDiskGroup())
                {
                    if (!firstGroup) y = DrawSeparator(g, y);
                    firstGroup = false;
                    if (Show(AppConfig.ItemDisk))
                    {
                        if (s != null && s.Disks.Count > 0)
                            foreach (DiskInfo d in s.Disks)
                                y = DrawDiskRow(g, d, y, text);
                        else
                            y = DrawDiskRow(g, null, y, text);
                    }
                    if (Show(AppConfig.ItemDiskAct)) y = DrawDiskActRow(g, s, y, text);
                    if (Show(AppConfig.ItemDiskIo)) y = DrawIoRow(g, s, y, text);
                }

                // ---- 系统组 ----
                if (HasSysGroup(s))
                {
                    if (!firstGroup) y = DrawSeparator(g, y);
                    firstGroup = false;
                    if (Show(AppConfig.ItemUptime)) y = DrawUptimeRow(g, s, y, text);
                    if (Show(AppConfig.ItemBattery) && s != null && s.HasBattery)
                        y = DrawBatteryRow(g, s, y, text);
                }
            }
        }

        /// <summary>类别之间的细分隔线：占 SepH 的垂直空间，线画在正中间，不抢数据行的注意力。</summary>
        private int DrawSeparator(Graphics g, int y)
        {
            int ly = y - RowGap + SepH / 2;
            using (Pen pen = new Pen(Color.FromArgb(46, _p.Text)))
                g.DrawLine(pen, PadX + 2, ly, PanelW - PadX - 2, ly);
            return y + SepH;
        }


        private void DrawBar(Graphics g, int x, int y, int bw, Color color, double ratio)
        {
            int barH = _barH;
            int by = y + (RowH - barH) / 2;
            using (Brush slot = new SolidBrush(_p.Slot))
                GraphicsUtil.FillRoundedRect(g, slot, x, by, bw, barH, 3);
            if (ratio <= 0.01) return;
            if (ratio > 1) ratio = 1;
            int fw = (int)Math.Round(bw * ratio);
            if (fw < 4) fw = 4;
            if (fw > bw) fw = bw;
            Color c = (ratio > 0.9) ? _p.Warn : color;
            using (Brush fb = new SolidBrush(c))
                GraphicsUtil.FillRoundedRect(g, fb, x, by, fw, barH, 3);
        }

        private void DrawValue(Graphics g, int y, string value, Brush brush, string mode, Font font)
        {
            if (String.IsNullOrEmpty(value)) return;
            Rectangle r = new Rectangle(ValueX(mode), y, ValueW(mode), RowH);
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Far;
                sf.LineAlignment = StringAlignment.Center;
                g.DrawString(value, font, brush, r, sf);
            }
        }

        private void DrawRowCore(Graphics g, int y, string label, Color barColor, double ratio, string value, string mode, Brush text)
        {
            g.DrawString(label, _font, text, (float)PadX, (float)(y + _textOffY));
            if (mode == AppConfig.ModeBar || mode == AppConfig.ModeBoth)
                DrawBar(g, BarX(mode), y, BarW2(mode), barColor, ratio);
            if (mode == AppConfig.ModeNumber || mode == AppConfig.ModeBoth)
                DrawValue(g, y, value, text, mode, _font);
        }

        private int BarX(string mode) { return PadX + LabelW + 2; }

        private int BarW2(string mode)
        {
            return (mode == AppConfig.ModeBoth)
                ? BarW
                : (PanelW - PadX * 2 - LabelW - 4);
        }

        private int ValueX(string mode)
        {
            return (mode == AppConfig.ModeBoth)
                ? PadX + LabelW + BarW + 4
                : PadX + LabelW + 4;
        }

        private int ValueW(string mode)
        {
            return (mode == AppConfig.ModeBoth)
                ? PanelW - PadX * 2 - LabelW - BarW - 4
                : PanelW - PadX * 2 - LabelW - 4;
        }

        private static string GbTextBytes(ulong bytes)
        {
            return (bytes / 1073741824.0).ToString("0.0");
        }


        // ---------- 各信息行 ----------

        private int DrawCpuRow(Graphics g, SysInfoSnapshot s, int y, Brush text)
        {
            string mode = Mode(AppConfig.ItemCpu);
            // CpuValid=false 表示采集还没拿到有效的采样间隔，此时显示占位符，
            // 而不是把“还没量到”画成 0%（那是假的 0，用户会以为程序坏了）
            bool ok = (s != null && s.CpuValid);
            string val = ok ? s.CpuUsage.ToString("0") + "%" : "…";
            double ratio = ok ? s.CpuUsage / 100.0 : 0;
            DrawRowCore(g, y, "CPU", _p.Cpu, ratio, val, mode, text);
            return y + RowH + RowGap;
        }

        private int DrawFreqRow(Graphics g, SysInfoSnapshot s, int y, Brush text)
        {
            string mode = Mode(AppConfig.ItemCpuSpeed);
            string val = (s != null) ? (s.CpuMhz / 1000f).ToString("0.00") + "GHz" : "…";
            double ratio = (s != null && s.CpuMaxMhz > 0) ? s.CpuMhz / s.CpuMaxMhz : 0;
            DrawRowCore(g, y, "频率", _p.Cpu, ratio, val, mode, text);
            return y + RowH + RowGap;
        }

        private int DrawTempRow(Graphics g, SysInfoSnapshot s, int y, Brush text)
        {
            string mode = Mode(AppConfig.ItemCpuTemp);
            string val = "N/A";
            double ratio = 0;
            if (s != null && s.CpuTemp.HasValue)
            {
                val = s.CpuTemp.Value.ToString("0") + "°C";
                ratio = s.CpuTemp.Value / 90.0;
            }
            DrawRowCore(g, y, "温度", _p.Temp, ratio, val, mode, text);
            return y + RowH + RowGap;
        }

        private int DrawMemRow(Graphics g, SysInfoSnapshot s, int y, Brush text)
        {
            string mode = Mode(AppConfig.ItemMem);
            string val = "…";
            double ratio = 0;
            if (s != null && s.MemTotalMB > 0)
            {
                val = SysFormat.MemPair(s.MemUsedMB, s.MemTotalMB);
                ratio = s.MemUsedMB / (double)s.MemTotalMB;
            }
            DrawRowCore(g, y, "内存", _p.Mem, ratio, val, mode, text);
            return y + RowH + RowGap;
        }

        private int DrawCommitRow(Graphics g, SysInfoSnapshot s, int y, Brush text)
        {
            string mode = Mode(AppConfig.ItemCommit);
            string val = "…";
            double ratio = 0;
            if (s != null && s.CommitTotalMB > 0)
            {
                val = SysFormat.MemPair(s.CommitUsedMB, s.CommitTotalMB);
                ratio = s.CommitUsedMB / (double)s.CommitTotalMB;
            }
            DrawRowCore(g, y, "提交", _p.Mem, ratio, val, mode, text);
            return y + RowH + RowGap;
        }

        private int DrawGpuRow(Graphics g, SysInfoSnapshot s, int y, Brush text)
        {
            string mode = Mode(AppConfig.ItemGpu);
            string val = "N/A";
            double ratio = 0;
            if (s != null && s.GpuUsage.HasValue)
            {
                val = s.GpuUsage.Value.ToString("0") + "%";
                if (s.GpuTemp.HasValue)
                    val += " " + s.GpuTemp.Value.ToString("0") + "°C";
                ratio = s.GpuUsage.Value / 100.0;
            }
            DrawRowCore(g, y, "GPU", _p.Gpu, ratio, val, mode, text);
            return y + RowH + RowGap;
        }

        private int DrawGpuMemRow(Graphics g, SysInfoSnapshot s, int y, Brush text)
        {
            string mode = Mode(AppConfig.ItemGpuMem);
            string val = "N/A";
            double ratio = 0;
            if (s != null && s.GpuDedTotalMB > 0)
            {
                val = SysFormat.MemPair(s.GpuDedUsedMB, s.GpuDedTotalMB);
                ratio = s.GpuDedUsedMB / (double)s.GpuDedTotalMB;
            }
            DrawRowCore(g, y, "显存", _p.GpuMem, ratio, val, mode, text);
            return y + RowH + RowGap;
        }

        private int DrawGpuSharedRow(Graphics g, SysInfoSnapshot s, int y, Brush text)
        {
            string mode = Mode(AppConfig.ItemGpuMem);
            string val = "…";
            double ratio = 0;
            if (s != null && s.GpuSharedTotalMB > 0)
            {
                val = SysFormat.MemPair(s.GpuSharedUsedMB, s.GpuSharedTotalMB);
                ratio = s.GpuSharedUsedMB / (double)s.GpuSharedTotalMB;
            }
            DrawRowCore(g, y, "共享", _p.GpuMem, ratio, val, mode, text);
            return y + RowH + RowGap;
        }

        private int DrawGpuPowerRow(Graphics g, SysInfoSnapshot s, int y, Brush text)
        {
            string mode = Mode(AppConfig.ItemGpuPower);
            string val = "N/A";
            double ratio = 0;
            if (s != null && s.GpuPowerW.HasValue)
            {
                val = s.GpuPowerW.Value.ToString("0") + "W";
                if (s.GpuPowerLimitW > 1f)
                {
                    val += "/" + s.GpuPowerLimitW.ToString("0") + "W";
                    ratio = s.GpuPowerW.Value / s.GpuPowerLimitW;
                }
                if (s.GpuClockMhz.HasValue)
                    val += " " + (s.GpuClockMhz.Value / 1000f).ToString("0.0") + "G";
            }
            DrawRowCore(g, y, "功耗", _p.Temp, ratio, val, mode, text);
            return y + RowH + RowGap;
        }

        private int DrawCpuFanRow(Graphics g, SysInfoSnapshot s, int y, Brush text)
        {
            string val = "N/A";
            if (s != null && s.CpuFanRpm.HasValue)
                val = s.CpuFanRpm.Value.ToString("0") + "转";
            g.DrawString("CPU风扇", _font, text, (float)PadX, (float)(y + _textOffY));
            DrawValue(g, y, val, text, AppConfig.ModeBoth, _smallFont);
            return y + RowH + RowGap;
        }

        private int DrawGpuFanRow(Graphics g, SysInfoSnapshot s, int y, Brush text)
        {
            string val = "N/A";
            if (s != null && s.GpuFanPct.HasValue)
                val = s.GpuFanPct.Value.ToString("0") + "%";
            g.DrawString("GPU风扇", _font, text, (float)PadX, (float)(y + _textOffY));
            DrawValue(g, y, val, text, AppConfig.ModeBoth, _smallFont);
            return y + RowH + RowGap;
        }

        private int DrawNetTotalRow(Graphics g, SysInfoSnapshot s, int y, Brush text)
        {
            string val = "…";
            if (s != null)
                val = "↓" + SysFormat.Data(s.NetTotalRxBytes) + " ↑" + SysFormat.Data(s.NetTotalTxBytes);
            // 累计流量没有“上限”，所以固定只显示数字（不画条）
            g.DrawString("累计", _font, text, (float)PadX, (float)(y + _textOffY));
            DrawValue(g, y, val, text, AppConfig.ModeBoth, _smallFont);
            return y + RowH + RowGap;
        }

        private static string UptimeText(double sec)
        {
            if (sec <= 0) return "…";
            long t = (long)sec;
            long d = t / 86400;
            long h = (t % 86400) / 3600;
            long m = (t % 3600) / 60;
            if (d > 0) return d + "天" + h + "时";
            if (h > 0) return h + "时" + (m < 10 ? "0" + m : m.ToString()) + "分";
            return m + "分";
        }

        private int DrawUptimeRow(Graphics g, SysInfoSnapshot s, int y, Brush text)
        {
            string val = (s != null) ? UptimeText(s.UptimeSec) : "…";
            g.DrawString("运行", _font, text, (float)PadX, (float)(y + _textOffY));
            DrawValue(g, y, val, text, AppConfig.ModeBoth, _font);
            return y + RowH + RowGap;
        }

        private int DrawDiskActRow(Graphics g, SysInfoSnapshot s, int y, Brush text)
        {
            string mode = Mode(AppConfig.ItemDiskAct);
            string val = "N/A";
            double ratio = 0;
            if (s != null && s.DiskActiveValid)
            {
                val = s.DiskActivePct.ToString("0") + "%";
                ratio = s.DiskActivePct / 100.0;
            }
            DrawRowCore(g, y, "忙时", _p.Disk, ratio, val, mode, text);
            return y + RowH + RowGap;
        }

        private int DrawBatteryRow(Graphics g, SysInfoSnapshot s, int y, Brush text)
        {
            string mode = Mode(AppConfig.ItemBattery);
            string val = (s != null && s.BatteryText != "") ? s.BatteryText : "N/A";
            double ratio = (s != null && s.BatteryPercent >= 0) ? s.BatteryPercent / 100.0 : 0;
            DrawRowCore(g, y, "电池", _p.Net, ratio, val, mode, text);
            return y + RowH + RowGap;
        }

        private int DrawNetRow(Graphics g, SysInfoSnapshot s, int y, Brush text)
        {
            string mode = Mode(AppConfig.ItemNet);
            string unit = _config.Unit;
            string down = (s != null) ? SysFormat.Speed(s.NetDownBps, unit) : "…";
            string up = (s != null) ? SysFormat.Speed(s.NetUpBps, unit) : "…";

            g.DrawString("网络", _font, text, (float)PadX, (float)(y + _textOffY));

            if (mode == AppConfig.ModeBar || mode == AppConfig.ModeBoth)
            {
                int bx = BarX(mode);
                int bw = BarW2(mode);
                int half = (bw - 3) / 2;
                double rd = (s != null && s.NetDownPeak > 0) ? s.NetDownBps / s.NetDownPeak : 0;
                double ru = (s != null && s.NetUpPeak > 0) ? s.NetUpBps / s.NetUpPeak : 0;
                DrawBar(g, bx, y, half, _p.Net, rd);
                DrawBar(g, bx + half + 3, y, half, _p.Temp, ru);
            }
            if (mode == AppConfig.ModeNumber || mode == AppConfig.ModeBoth)
                DrawNetValue(g, y, mode, down, up);

            return y + RowH + RowGap;
        }

        // 下载箭头用 _p.Net（青）、上传箭头用 _p.Temp（橙），与条形颜色一致，
        // 且与数字分色，避免把 ↓/↑ 误看成数字 1。
        private void DrawNetValue(Graphics g, int y, string mode, string down, string up)
        {
            Font font = _smallFont;
            string aDown = "↓", aUp = "↑", space = " ";
            float wAD = g.MeasureString(aDown, font).Width;
            float wDown = g.MeasureString(down, font).Width;
            float wAU = g.MeasureString(aUp, font).Width;
            float wUp = g.MeasureString(up, font).Width;
            float wSp = g.MeasureString(space, font).Width;
            float total = wAD + wDown + wSp + wAU + wUp;
            float x = (ValueX(mode) + ValueW(mode)) - total;
            float yc = y + RowH / 2f;
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
            using (Brush bNet = new SolidBrush(_p.Net))
            using (Brush bTmp = new SolidBrush(_p.Temp))
            using (Brush bTxt = new SolidBrush(_p.Text))
            {
                g.DrawString(aDown, font, bNet, x, yc, sf); x += wAD;
                g.DrawString(down, font, bTxt, x, yc, sf); x += wDown;
                g.DrawString(space, font, bTxt, x, yc, sf); x += wSp;
                g.DrawString(aUp, font, bTmp, x, yc, sf); x += wAU;
                g.DrawString(up, font, bTxt, x, yc, sf);
            }
        }

        private int DrawDiskRow(Graphics g, DiskInfo d, int y, Brush text)
        {
            string mode = Mode(AppConfig.ItemDisk);
            string label = (d != null) ? d.Name : "磁盘";
            string val = "…";
            double ratio = 0;
            if (d != null && d.TotalBytes > 0)
            {
                double used = d.TotalBytes - d.FreeBytes;
                ratio = used / d.TotalBytes;
                val = GbTextBytes((ulong)used) + "/" + GbTextBytes(d.TotalBytes) + "GB";
            }
            DrawRowCore(g, y, label, _p.Disk, ratio, val, mode, text);

            // 每块盘自己的读写灯（画在标签区右侧空隙里，不挤条和图）：
            // 只有这一块盘在读写时才亮，一眼能看出到底是 C: 还是 D: 在动；
            // 底部「读写」那一行是全部磁盘的合计。
            if (d != null && (d.ReadActive || d.WriteActive))
            {
                int lx = PadX + LabelW - (int)Math.Round(11 * _s);
                DrawLed(g, lx, y + _ledOffY, true, d.WriteActive ? _p.WriteLed : _p.ReadLed);
            }
            return y + RowH + RowGap;
        }

        private void DrawLed(Graphics g, int x, int y, bool on, Color color)
        {
            int size = 8;
            using (Brush off = new SolidBrush(_p.Slot))
                g.FillEllipse(off, x, y, size, size);
            if (on)
            {
                using (Brush b = new SolidBrush(color))
                    g.FillEllipse(b, x, y, size, size);
            }
        }

        private int DrawIoRow(Graphics g, SysInfoSnapshot s, int y, Brush text)
        {
            g.DrawString("读写", _font, text, (float)PadX, (float)(y + _textOffY));
            bool readOn = (s != null) && s.DiskReadActive;
            bool writeOn = (s != null) && s.DiskWriteActive;

            DrawLed(g, PadX + LabelW + (int)(2 * _s), y + _ledOffY, readOn, _p.ReadLed);
            g.DrawString("读", _font, text, (float)(PadX + LabelW + (int)(16 * _s)), (float)(y + _textOffY));

            DrawLed(g, PadX + LabelW + (int)(34 * _s), y + _ledOffY, writeOn, _p.WriteLed);
            g.DrawString("写", _font, text, (float)(PadX + LabelW + (int)(48 * _s)), (float)(y + _textOffY));

            string val = "…";
            if (s != null)
                val = "读" + SysFormat.Bps(s.DiskReadBps) + " 写" + SysFormat.Bps(s.DiskWriteBps);
            DrawValue(g, y, val, text, AppConfig.ModeBoth, _smallFont);

            return y + RowH + RowGap;
        }

        // ================= 主题 =================

        private void ApplyTheme()
        {
            _p = new Palette();
            if (_config.Theme == "light")
            {
                _p.Bg = Color.FromArgb(247, 248, 250);
                _p.Border = Color.FromArgb(205, 211, 220);
                _p.Text = Color.FromArgb(43, 47, 54);
                _p.Dim = Color.FromArgb(120, 126, 136);
                _p.Slot = Color.FromArgb(226, 231, 237);
                _p.Warn = Color.FromArgb(229, 57, 53);
                _p.Cpu = Color.FromArgb(30, 136, 229);
                _p.Mem = Color.FromArgb(67, 160, 71);
                _p.Gpu = Color.FromArgb(142, 36, 170);
                _p.GpuMem = Color.FromArgb(0, 172, 193);
                _p.Net = Color.FromArgb(0, 172, 193);
                _p.NetDl = Color.FromArgb(38, 200, 170);     // 青绿：和显存的青蓝在把手上能分清
                _p.Temp = Color.FromArgb(230, 74, 25);
                _p.Disk = Color.FromArgb(245, 124, 0);
                _p.ReadLed = Color.FromArgb(67, 160, 71);
                _p.WriteLed = Color.FromArgb(230, 74, 25);
            }
            else
            {
                _p.Bg = Color.FromArgb(31, 34, 39);
                _p.Border = Color.FromArgb(62, 68, 78);
                _p.Text = Color.FromArgb(232, 234, 237);
                _p.Dim = Color.FromArgb(140, 147, 158);
                _p.Slot = Color.FromArgb(42, 47, 54);
                _p.Warn = Color.FromArgb(229, 115, 115);
                _p.Cpu = Color.FromArgb(79, 195, 247);
                _p.Mem = Color.FromArgb(129, 199, 132);
                _p.Gpu = Color.FromArgb(186, 104, 200);
                _p.GpuMem = Color.FromArgb(77, 208, 225);
                _p.Net = Color.FromArgb(77, 208, 225);
                _p.NetDl = Color.FromArgb(0, 150, 136);      // 深青绿：浅色主题下同样能区分
                _p.Temp = Color.FromArgb(255, 138, 101);
                _p.Disk = Color.FromArgb(255, 183, 77);
                _p.ReadLed = Color.FromArgb(129, 199, 132);
                _p.WriteLed = Color.FromArgb(255, 138, 101);
            }
            // 背景色必须与主题一致：窗口是无边框自绘，圆角外的像素由 Form 背景填充，
            // 默认的浅灰 Control 色会在把手/面板四角露出白点（半透明时尤其明显）。
            this.BackColor = _p.Bg;
        }

        // ================= 托盘 =================

        private void BuildTray()
        {
            _tray = new NotifyIcon();
            _tray.Icon = CreateAppIcon();
            _tray.Text = "SysInfoDash 系统信息";
            _tray.ContextMenuStrip = _menu;
            _tray.DoubleClick += delegate(object s, EventArgs e) { ToggleWindow(); };
            _tray.Visible = true;
            UpdateTrayTooltip();
        }

        // 把当前系统信息写入托盘图标 ToolTip（鼠标悬浮时显示）。
        // NotifyIcon.Text 经典限制为 63 个字符，超长会被截断/不显示，故裁剪到 63。
        private void UpdateTrayTooltip()
        {
            if (_tray == null) return;
            SysInfoSnapshot s = (_collector != null) ? _collector.Current : null;
            string t;
            if (s == null)
            {
                t = "SysInfoDash 系统信息（采集中…）";
            }
            else
            {
                System.Text.StringBuilder b = new System.Text.StringBuilder();
                b.Append("CPU ").Append(s.CpuValid ? s.CpuUsage.ToString("0") : "…").Append("% ")
                  .Append((s.CpuMhz / 1000f).ToString("0.0")).Append("GHz | 内存 ")
                  .Append(SysFormat.MemPair(s.MemUsedMB, s.MemTotalMB));
                if (s.NetDownBps >= 1024 || s.NetUpBps >= 1024)
                    b.Append(" | 网 ").Append(SysFormat.Bps(s.NetDownBps)).Append("/").Append(SysFormat.Bps(s.NetUpBps));
                if (s.GpuUsage.HasValue)
                    b.Append(" | GPU ").Append(s.GpuUsage.Value.ToString("0")).Append("%");
                t = b.ToString();
            }
            if (t.Length > 63) t = t.Substring(0, 63);
            if (_tray.Text != t) _tray.Text = t;
        }

        private static Icon CreateAppIcon()
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (GraphicsPath p = GraphicsUtil.RoundedPath(1, 1, 30, 30, 7))
                    using (Brush bg = new SolidBrush(Color.FromArgb(31, 34, 39)))
                        g.FillPath(bg, p);

                    using (Pen pen = new Pen(Color.FromArgb(79, 195, 247), 2f))
                        g.DrawRectangle(pen, 7, 7, 18, 18);
                    using (Brush chip = new SolidBrush(Color.FromArgb(79, 195, 247)))
                        g.FillRectangle(chip, 11, 11, 10, 10);
                    using (Brush pin = new SolidBrush(Color.FromArgb(129, 199, 132)))
                    {
                        g.FillRectangle(pin, 6, 9, 2, 3);
                        g.FillRectangle(pin, 24, 9, 2, 3);
                        g.FillRectangle(pin, 6, 20, 2, 3);
                        g.FillRectangle(pin, 24, 20, 2, 3);
                        g.FillRectangle(pin, 9, 6, 3, 2);
                        g.FillRectangle(pin, 20, 6, 3, 2);
                        g.FillRectangle(pin, 9, 24, 3, 2);
                        g.FillRectangle(pin, 20, 24, 3, 2);
                    }
                }
                using (Icon icon = Icon.FromHandle(bmp.GetHicon()))
                    return (Icon)icon.Clone();
            }
        }

        private void ToggleWindow()
        {
            if (Visible) Hide();
            else
            {
                if (_dockCtl.State == DockState.Free) ResizeToContent();
                Show();
                TopMost = true;
            }
        }

        // ================= 右键菜单 =================

        /// <summary>
        /// 按需构建菜单项（只在第一次打开菜单时执行一次）。
        /// 之前是在构造函数里建好，20+ 项 + 子菜单要 25ms，白白拖慢启动。
        /// </summary>
        private void EnsureMenuBuilt()
        {
            if (_menuBuilt) return;
            _menuBuilt = true;
            if (_menu == null) _menu = new ContextMenuStrip();
            _menu.ShowImageMargin = false;
            _menu.ShowCheckMargin = true;

            _miToggle = new ToolStripMenuItem("隐藏到托盘(&H)");
            _miToggle.Click += delegate(object s, EventArgs e) { ToggleWindow(); };
            _menu.Items.Add(_miToggle);
            _menu.Items.Add(new ToolStripSeparator());

            // ---- 显示项目 ----
            ToolStripMenuItem miItems = new ToolStripMenuItem("显示项目(&I)");
            AddShowItem(miItems, AppConfig.ItemCpu, "CPU利用率");
            AddShowItem(miItems, AppConfig.ItemCpuSpeed, "CPU频率");
            AddShowItem(miItems, AppConfig.ItemCpuTemp, "CPU温度");
            AddShowItem(miItems, AppConfig.ItemCpuFan, "CPU风扇");
            AddShowItem(miItems, AppConfig.ItemMem, "内存");
            AddShowItem(miItems, AppConfig.ItemCommit, "提交内存(含页面文件)");
            AddShowItem(miItems, AppConfig.ItemGpu, "GPU利用率");
            AddShowItem(miItems, AppConfig.ItemGpuMem, "显存(含共享)");
            AddShowItem(miItems, AppConfig.ItemGpuPower, "GPU功耗/频率");
            AddShowItem(miItems, AppConfig.ItemGpuFan, "GPU风扇");
            AddShowItem(miItems, AppConfig.ItemNet, "网络速度");
            AddShowItem(miItems, AppConfig.ItemNetTotal, "累计流量");
            AddShowItem(miItems, AppConfig.ItemDisk, "磁盘容量");
            AddShowItem(miItems, AppConfig.ItemDiskAct, "磁盘忙时(%)");
            AddShowItem(miItems, AppConfig.ItemDiskIo, "磁盘读写灯");
            AddShowItem(miItems, AppConfig.ItemUptime, "系统运行时长");
            AddShowItem(miItems, AppConfig.ItemBattery, "电池(笔记本)");
            _menu.Items.Add(miItems);

            // ---- 显示方式 ----
            ToolStripMenuItem miModes = new ToolStripMenuItem("显示方式(&M)");
            AddModeItem(miModes, AppConfig.ItemCpu, "CPU利用率");
            AddModeItem(miModes, AppConfig.ItemCpuSpeed, "CPU频率");
            AddModeItem(miModes, AppConfig.ItemCpuTemp, "CPU温度");
            AddModeItem(miModes, AppConfig.ItemMem, "内存");
            AddModeItem(miModes, AppConfig.ItemCommit, "提交内存");
            AddModeItem(miModes, AppConfig.ItemGpu, "GPU利用率");
            AddModeItem(miModes, AppConfig.ItemGpuMem, "显存(含共享)");
            AddModeItem(miModes, AppConfig.ItemGpuPower, "GPU功耗/频率");
            AddModeItem(miModes, AppConfig.ItemNet, "网络速度");
            AddModeItem(miModes, AppConfig.ItemDisk, "磁盘容量");
            AddModeItem(miModes, AppConfig.ItemDiskAct, "磁盘忙时");
            AddModeItem(miModes, AppConfig.ItemBattery, "电池");
            miModes.DropDownItems.Add(new ToolStripSeparator());
            AddModeAll(miModes, "全部：数字", AppConfig.ModeNumber);
            AddModeAll(miModes, "全部：条形", AppConfig.ModeBar);
            AddModeAll(miModes, "全部：数字+条形", AppConfig.ModeBoth);
            _menu.Items.Add(miModes);

            // ---- 网速单位 ----
            ToolStripMenuItem miUnit = new ToolStripMenuItem("网速单位(&U)");
            AddUnit(miUnit, "Mbps（兆比特/秒）", "Mbps");
            AddUnit(miUnit, "MBps（兆字节/秒）", "MBps");
            AddUnit(miUnit, "GBps（吉字节/秒）", "GBps");
            _menu.Items.Add(miUnit);

            // ---- 主题 ----
            ToolStripMenuItem miTheme = new ToolStripMenuItem("主题(&T)");
            AddTheme(miTheme, "深色", "dark");
            AddTheme(miTheme, "浅色", "light");
            _menu.Items.Add(miTheme);

            // ---- 字号（窗口随字号整体缩放） ----
            ToolStripMenuItem miFont = new ToolStripMenuItem("字号(&F)");
            AddFontSize(miFont, "极小 (6)", 6f);
            AddFontSize(miFont, "特小 (7)", 7f);
            AddFontSize(miFont, "小 (8)", 8f);
            AddFontSize(miFont, "标准 (9)", 9f);
            AddFontSize(miFont, "大 (10)", 10f);
            AddFontSize(miFont, "特大 (11)", 11f);
            AddFontSize(miFont, "超大 (12)", 12f);
            _menu.Items.Add(miFont);

            _menu.Items.Add(new ToolStripSeparator());

            _miAuto = new ToolStripMenuItem("开机启动(&A)");
            _miAuto.CheckOnClick = true;   // 点击自动切换勾选状态（√）
            _miAuto.Click += delegate(object s, EventArgs e) { SetAutoStart(_miAuto.Checked); };
            _menu.Items.Add(_miAuto);

            _miStartHidden = new ToolStripMenuItem("开机启动后隐藏到托盘(&T)");
            _miStartHidden.CheckOnClick = true;   // 点击自动切换勾选状态（√）
            _miStartHidden.Click += delegate(object s, EventArgs e)
            {
                _config.StartHidden = _miStartHidden.Checked;
                if (_config.StartHidden) _config.AutoStart = true;   // 隐藏启动必须以开机启动为前提
                ApplyAutoStartRegistration();   // 重新登记注册表（决定要不要带 /tray 参数）
                _config.Save();
                RefreshMenuChecks();   // 立即刷新，使“开机启动”同步勾选
            };
            _menu.Items.Add(_miStartHidden);

            _miUndock = new ToolStripMenuItem("解除贴边(&D)");
            _miUndock.Click += delegate(object s, EventArgs e) { UndockToFree(); };
            _menu.Items.Add(_miUndock);

            ToolStripMenuItem miReset = new ToolStripMenuItem("重置窗口位置(&R)");
            miReset.Click += delegate(object s, EventArgs e) { ResetWindowPosition(); };
            _menu.Items.Add(miReset);

            ToolStripMenuItem miClean = new ToolStripMenuItem("大模型占用清理（显存 / 内存）(&Z)");
            miClean.Click += delegate(object s, EventArgs e) { ShowZombieCleaner(); };
            _menu.Items.Add(miClean);

            // 进程清理是附带功能，单独给个入口，免得想结束时找不到
            ToolStripMenuItem miProc = new ToolStripMenuItem("清理僵尸进程(&K)");
            miProc.Click += delegate(object s, EventArgs e) { ShowZombieCleaner(1); };
            _menu.Items.Add(miProc);

            // ---- 置顶显示 ----
            _miTopMost = new ToolStripMenuItem("置顶显示(&W)");
            _miTopMost.CheckOnClick = true;
            _miTopMost.Click += delegate(object s, EventArgs e)
            {
                _config.TopMost = _miTopMost.Checked;
                this.TopMost = _config.TopMost;
                _config.Save();
            };
            _menu.Items.Add(_miTopMost);

            // ---- 鼠标穿透（点击穿透到下层窗口） ----
            _miClickThrough = new ToolStripMenuItem("鼠标穿透(&C)");
            _miClickThrough.CheckOnClick = true;
            _miClickThrough.Click += delegate(object s, EventArgs e)
            {
                _config.ClickThrough = _miClickThrough.Checked;
                ApplyClickThrough();
                _config.Save();
            };
            _menu.Items.Add(_miClickThrough);

            // ---- 透明度（窗口半透明百分比） ----
            ToolStripMenuItem miOpacity = new ToolStripMenuItem("透明度(&O)");
            int[] pcts = { 100, 80, 60, 40, 20 };
            for (int i = 0; i < pcts.Length; i++)
            {
                int p = pcts[i];
                ToolStripMenuItem mi = new ToolStripMenuItem(p + "%");
                mi.CheckOnClick = true;
                mi.Click += delegate(object s, EventArgs e)
                {
                    double op = p / 100.0;
                    _config.Opacity = op;
                    this.Opacity = op;
                    _config.Save();
                    RefreshMenuChecks();   // 立即刷新其它透明度项的勾选
                };
                miOpacity.DropDownItems.Add(mi);
                _opacityChecks[i] = mi;
            }
            _menu.Items.Add(miOpacity);

            // ---- 靠边把手显示指标（最多 2 个） ----
            ToolStripMenuItem miDock = new ToolStripMenuItem("把手显示（最多 2 项）(&M)");
            foreach (string id in DockMetrics.Candidates)
            {
                ToolStripMenuItem mi = new ToolStripMenuItem(DockMetrics.Label(id));
                mi.CheckOnClick = true;
                string cid = id;
                mi.Click += delegate(object s2, EventArgs e2) { ToggleDockMetric(cid, mi); };
                miDock.DropDownItems.Add(mi);
                _dockMetricChecks[id] = mi;
            }
            _menu.Items.Add(miDock);

            ToolStripMenuItem miExit = new ToolStripMenuItem("退出(&X)");
            miExit.Click += delegate(object s, EventArgs e) { ExitApp(); };
            _menu.Items.Add(miExit);

            // 防止菜单/子菜单在窗口靠屏幕边缘时弹出到屏幕之外
            GuardMenuScreens();
        }

        // ================= 菜单屏幕边界保护 =================

        private void GuardMenuScreens()
        {
            GuardDropDown(_menu);
        }

        private void GuardDropDown(ToolStripDropDown dd)
        {
            dd.Opening += delegate(object s, System.ComponentModel.CancelEventArgs e)
            {
                AdjustDropDownDirection(dd);
            };            dd.Opened += delegate(object s, EventArgs e) { ClampDropDownToScreen(dd); };
            foreach (ToolStripItem item in dd.Items)
            {
                ToolStripDropDownItem ddi = item as ToolStripDropDownItem;
                if (ddi != null) GuardDropDown(ddi.DropDown);
            }
        }

        // 弹出前按父菜单项与屏幕边界决定展开方向（右/左、下/上）。
        // 子菜单优先向顶层主菜单的外侧展开，避免盖住主菜单的其它选项。
        private void AdjustDropDownDirection(ToolStripDropDown dd)
        {
            try
            {
                ToolStripDropDownItem ownerItem = dd.OwnerItem as ToolStripDropDownItem;
                if (ownerItem == null || ownerItem.Owner == null) return;   // 顶层菜单交给系统定位
                Rectangle itemRect = new Rectangle(
                    ownerItem.Owner.PointToScreen(ownerItem.Bounds.Location), ownerItem.Bounds.Size);
                Rectangle wa = Screen.FromRectangle(itemRect).WorkingArea;
                Size pref = dd.PreferredSize;
                int gap = 2;

                bool rightOk = itemRect.Right + pref.Width + gap <= wa.Right;
                bool leftOk = itemRect.Left - pref.Width - gap >= wa.Left;
                bool belowOk = itemRect.Bottom + pref.Height + gap <= wa.Bottom;
                bool aboveOk = itemRect.Top - pref.Height - gap >= wa.Top;

                // 顶层主菜单显示在屏幕右半边（说明它是向左弹出的）时，子菜单继续向左，
                // 落在主菜单的另一侧，不会遮挡主菜单条目
                bool rootOnRight = false;
                if (_menu != null && _menu.Visible)
                {
                    Rectangle rb = _menu.Bounds;
                    rootOnRight = (rb.Left + rb.Width / 2) > (wa.Left + wa.Width / 2);
                }

                bool useLeft;
                if (rootOnRight && leftOk) useLeft = true;
                else if (!rightOk && leftOk) useLeft = true;
                else if (!rightOk && !leftOk) useLeft = true;   // 两侧都放不下，选屏幕内空间更宽的一侧
                else useLeft = false;

                bool useAbove = !belowOk && aboveOk;
                if (useLeft)
                    ownerItem.DropDownDirection = useAbove
                        ? ToolStripDropDownDirection.AboveLeft : ToolStripDropDownDirection.BelowLeft;
                else
                    ownerItem.DropDownDirection = useAbove
                        ? ToolStripDropDownDirection.AboveRight : ToolStripDropDownDirection.BelowRight;
            }
            catch (Exception ex) { AppLog.Warn("menu-dropdown", ex); }
        }

        // 显示后兜底平移：保证整个菜单位于所在屏幕的工作区内
        private static void ClampDropDownToScreen(ToolStripDropDown dd)
        {
            try
            {
                Rectangle b = dd.Bounds;
                if (b.Width <= 0 || b.Height <= 0) return;
                Rectangle wa = Screen.FromRectangle(b).WorkingArea;
                int dx = 0, dy = 0;
                if (b.Right > wa.Right) dx = wa.Right - b.Right;
                if (b.Left + dx < wa.Left) dx = wa.Left - b.Left;
                if (b.Bottom > wa.Bottom) dy = wa.Bottom - b.Bottom;
                if (b.Top + dy < wa.Top) dy = wa.Top - b.Top;
                if (dx != 0 || dy != 0) dd.Location = new Point(b.Left + dx, b.Top + dy);
            }
            catch (Exception ex) { AppLog.Warn("menu-guard", ex); }
        }

        private void AddShowItem(ToolStripMenuItem parent, string id, string label)
        {
            ToolStripMenuItem mi = new ToolStripMenuItem(label);
            mi.CheckOnClick = true;
            mi.Checked = Show(id);
            string itemId = id;
            mi.Click += delegate(object s, EventArgs e)
            {
                _config.Show[itemId] = mi.Checked;
                _config.Save();
                ResizeToContent();
                Invalidate();
            };
            parent.DropDownItems.Add(mi);
            _itemChecks[id] = mi;
        }

        private void AddModeItem(ToolStripMenuItem parent, string id, string label)
        {
            ToolStripMenuItem group = new ToolStripMenuItem(label);
            ToolStripMenuItem n = new ToolStripMenuItem("数字");
            ToolStripMenuItem b = new ToolStripMenuItem("条形");
            ToolStripMenuItem both = new ToolStripMenuItem("数字+条形");
            n.Tag = AppConfig.ModeNumber;
            b.Tag = AppConfig.ModeBar;
            both.Tag = AppConfig.ModeBoth;

            string itemId = id;
            ToolStripMenuItem[] items = new ToolStripMenuItem[] { n, b, both };
            foreach (ToolStripMenuItem mi in items)
            {
                string m = (string)mi.Tag;
                mi.Click += delegate(object s, EventArgs e)
                {
                    _config.Mode[itemId] = m;
                    _config.Save();
                    Invalidate();
                };
                group.DropDownItems.Add(mi);
            }
            parent.DropDownItems.Add(group);
            _modeChecks[id] = items;
        }

        private void AddModeAll(ToolStripMenuItem parent, string label, string mode)
        {
            ToolStripMenuItem mi = new ToolStripMenuItem(label);
            string m = mode;
            mi.Click += delegate(object s, EventArgs e)
            {
                List<string> keys = new List<string>(_config.Mode.Keys);
                foreach (string key in keys)
                {
                    if (key != AppConfig.ItemDiskIo) _config.Mode[key] = m;
                }
                _config.Save();
                Invalidate();
            };
            parent.DropDownItems.Add(mi);
        }

        private void AddUnit(ToolStripMenuItem parent, string label, string unit)
        {
            ToolStripMenuItem mi = new ToolStripMenuItem(label);
            string u = unit;
            mi.Click += delegate(object s, EventArgs e)
            {
                _config.Unit = u;
                _config.Save();
                Invalidate();
            };
            parent.DropDownItems.Add(mi);
            if (unit == "Mbps") _unitChecks[0] = mi;
            else if (unit == "MBps") _unitChecks[1] = mi;
            else _unitChecks[2] = mi;
        }

        private void AddTheme(ToolStripMenuItem parent, string label, string theme)
        {
            ToolStripMenuItem mi = new ToolStripMenuItem(label);
            string t = theme;
            mi.Click += delegate(object s, EventArgs e)
            {
                _config.Theme = t;
                _config.Save();
                ApplyTheme();
                Invalidate();
            };
            parent.DropDownItems.Add(mi);
            if (theme == "dark") _themeChecks[0] = mi;
            else _themeChecks[1] = mi;
        }

        private void AddFontSize(ToolStripMenuItem parent, string label, float size)
        {
            ToolStripMenuItem mi = new ToolStripMenuItem(label);
            float sz = size;
            mi.Click += delegate(object s, EventArgs e) { SetFontSize(sz); };
            parent.DropDownItems.Add(mi);
            if (_fontChecks == null) _fontChecks = new ToolStripMenuItem[7];   // 6~12
            int idx = (int)Math.Round(size) - 6;
            if (idx >= 0 && idx < _fontChecks.Length) _fontChecks[idx] = mi;
        }

        private void SetFontSize(float size)
        {
            _config.FontSize = size;
            ComputeLayout();
            if (_font != null) _font.Dispose();
            if (_smallFont != null) _smallFont.Dispose();
            _font = MakeFont(size);
            _smallFont = MakeFont(Math.Max(6f, size * 0.833f));
            ResizeToContent();
            Invalidate();
            _config.Save();
        }

        private void ToggleDockMetric(string id, ToolStripMenuItem mi)
        {
            List<string> list = new List<string>(_config.DockMetrics ?? new string[0]);
            list.Remove(id);   // 幂等：先移除再决定是否加回

            if (mi.Checked)
            {
                if (list.Count >= 2)
                {
                    // 不静默淘汰最早选择（那会让人误以为“选中了却没有生效”），直接拒绝并提示
                    mi.Checked = false;
                    if (_tray != null)
                        _tray.ShowBalloonTip(1500, "把手显示",
                            "把手最多显示 2 个指标，请先取消一个再选择。", ToolTipIcon.Info);
                    return;
                }
                list.Add(id);
            }

            _config.DockMetrics = list.ToArray();
            _config.Save();
            RefreshMenuChecks();
            Invalidate();   // 立即重绘把手，不必等下一次刷新
        }

        private void RefreshMenuChecks()
        {
            if (!_menuBuilt) return;   // 菜单还没构建，等 Opening 时统一刷新
            _miToggle.Text = Visible ? "隐藏到托盘(&H)" : "显示窗口(&H)";
            _miUndock.Enabled = (_dockCtl.State != DockState.Free);
            _miAuto.Checked = _config.AutoStart;          // 以配置为准，真实反映用户选择（不依赖注册表回读）
            _miStartHidden.Checked = _config.StartHidden;
            // 不再禁用“隐藏到托盘”：未开启开机启动时也可勾选，勾选时会自动连带开启开机启动

            _miTopMost.Checked = _config.TopMost;
            _miClickThrough.Checked = _config.ClickThrough;
            int curPct = (int)Math.Round(_config.Opacity * 100);
            for (int i = 0; i < _opacityChecks.Length; i++)
            {
                if (_opacityChecks[i] == null) continue;
                int p = 100 - i * 20;   // 100/80/60/40/20
                _opacityChecks[i].Checked = (p == curPct);
            }

            foreach (KeyValuePair<string, ToolStripMenuItem> kv in _dockMetricChecks)
                kv.Value.Checked = (_config.DockMetrics != null && Array.IndexOf(_config.DockMetrics, kv.Key) >= 0);

            foreach (KeyValuePair<string, ToolStripMenuItem> kv in _itemChecks)
                kv.Value.Checked = Show(kv.Key);

            foreach (KeyValuePair<string, ToolStripMenuItem[]> kv in _modeChecks)
            {
                if (kv.Value == null) continue;
                string cur = Mode(kv.Key);
                foreach (ToolStripMenuItem mi in kv.Value)
                    mi.Checked = (string.Equals((string)mi.Tag, cur, StringComparison.Ordinal));
            }

            for (int i = 0; i < 3; i++)
            {
                if (_unitChecks[i] == null) continue;
                string u = (i == 0) ? "Mbps" : (i == 1) ? "MBps" : "GBps";
                _unitChecks[i].Checked = (u == _config.Unit);
            }

            for (int i = 0; i < (_fontChecks == null ? 0 : _fontChecks.Length); i++)
            {
                if (_fontChecks[i] != null)
                    _fontChecks[i].Checked = (_config.FontSize == 6 + i);
            }
            for (int i = 0; i < 2; i++)
            {
                if (_themeChecks[i] == null) continue;
                string t = (i == 0) ? "dark" : "light";
                _themeChecks[i].Checked = (t == _config.Theme);
            }
        }

        // ================= 开机启动 =================

        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "SysInfoDash";
        private const string TaskName = "SysInfoDash-AutoStart";

        // 注册表项内容：当前 exe 路径；若开启“开机启动后隐藏到托盘”，附带 /tray 参数
        private string RunValueTarget
        {
            get
            {
                string p = "\"" + Application.ExecutablePath + "\"";
                if (_config.StartHidden) p += " /tray";
                return p;
            }
        }

        // 判断开机启动是否已登记（计划任务优先，兼容旧的注册表 Run 项）
        private static bool AutoStartEnabled()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("schtasks.exe", "/Query /TN \"" + TaskName + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return false;
                    p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    return p.WaitForExit(5000) && p.ExitCode == 0;
                }
            }
            catch { return false; }
        }

        private static void RunHidden(string file, string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(file, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                using (Process p = Process.Start(psi))
                {
                    if (p != null) p.WaitForExit(5000);
                }
            }
            catch (Exception ex) { AppLog.Warn("run-command", ex); }
        }

        // 统一登记/撤除开机启动。程序必须以管理员运行才读得到温度，注册表 Run 项每次登录都会弹 UAC，
        // 所以改用“登录时 + 最高权限”的计划任务；同时清掉旧的 Run 项，避免出现两个自启入口。
        private void ApplyAutoStartRegistration()
        {
            try
            {
                if (_config.AutoStart)
                {
                    if (!AutoStartEnabled())
                    {
                        string exe = Application.ExecutablePath;
                        string arg = _config.StartHidden ? " /tray" : "";
                        string cmdFile = Path.Combine(Path.GetTempPath(), "sysinfodash-autostart.cmd");
                        string content =
                            "@echo off\r\n" +
                            "schtasks /Create /TN \"" + TaskName + "\" /TR \"\\\"" + exe + "\\\"" + arg +
                            "\" /SC ONLOGON /RL HIGHEST /F >nul 2>&1\r\n";
                        File.WriteAllText(cmdFile, content, Encoding.GetEncoding(936));
                        RunHidden("cmd.exe", "/c \"" + cmdFile + "\"");
                        try { File.Delete(cmdFile); } catch { }
                    }
                    try
                    {
                        using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                        {
                            if (rk != null) rk.DeleteValue(RunValueName, false);
                        }
                    }
                    catch (Exception ex) { AppLog.Warn("autostart", ex); }
                }
                else
                {
                    RunHidden("schtasks.exe", "/Delete /TN \"" + TaskName + "\" /F");
                    try
                    {
                        using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                        {
                            if (rk != null) rk.DeleteValue(RunValueName, false);
                        }
                    }
                    catch (Exception ex) { AppLog.Warn("autostart", ex); }
                }
            }
            catch (Exception ex) { AppLog.Warn("autostart", ex); }
        }

        // 启动自愈：保证注册表里的开机启动项与当前 exe 位置/参数一致。
        private void SyncAutoStart()
        {
            ApplyAutoStartRegistration();
        }

        private void SetAutoStart(bool enable)
        {
            _config.AutoStart = enable;
            if (!enable) _config.StartHidden = false;   // 关闭开机启动时一并关闭“隐藏到托盘”
            ApplyAutoStartRegistration();
            _config.Save();
        }
    }
}

