using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace SysInfoDash
{
    /// <summary>
    /// 清理"僵尸"进程 + 本地大模型占用。
    /// 安全原则：只做"列出 + 用户勾选 + 二次确认"，绝不自动结束任何进程；
    /// 系统关键进程、当前程序自身、常见前台应用、模型服务本体一律不列为可结束候选。
    /// 模型页只调用 ollama 的卸载接口释放权重，不结束进程。
    /// </summary>
    internal sealed class ZombieCleanerForm : Form
    {
        // ---------- 进程页 ----------
        private readonly ListView _list;
        private readonly Label _status;
        private readonly ComboBox _filter;
        private readonly Button _btnRefresh;
        private readonly Button _btnKill;
        private readonly Button _btnClose;
        private readonly CheckBox _chkAll;

        // ---------- 模型页 ----------
        private readonly ListView _mlist;
        private readonly Label _mstatus;
        private readonly Button _btnMRefresh;
        private readonly Button _btnUnload;
        private readonly Button _btnUnloadAll;
        private readonly ComboBox _mfilter;
        private List<OllamaClient.LoadedModel> _models = new List<OllamaClient.LoadedModel>();
        private string _mErr;
        private bool _procScanned;

        private readonly TabControl _tabs;

        private List<Row> _rows = new List<Row>();
        private bool _vramOk;
        private int _total;
        private int _protectedCount;
        private int _suspicious;
        private int _autoChecked;
        private int _modelProcCount;

        // 系统关键进程与常见正常应用：永不列入可结束候选
        private static readonly string[] ProtectedNames = new string[]
        {
            "system", "system idle process", "idle", "registry", "memory compression",
            "secure system", "csrss", "wininit", "winlogon", "services", "lsass", "smss", "svchost",
            "dwm", "explorer", "conhost", "taskhostw", "sihost", "fontdrvhost", "audiodg",
            "spoolsv", "wudfhost", "msmpeng", "nissrv", "searchapp", "searchui", "searchhost",
            "ctfmon", "dllhost", "sppsvc", "runtimebroker", "applicationframehost",
            "shellexperiencehost", "startmenuexperiencehost", "textinputhost", "systemsettings",
            "securityhealthservice", "securityhealthsystray", "winbrand", "logonui", "lsaiso",
            "sysinfodash", "doubao", "powershell", "pwsh", "python", "pythonw", "cmd", "conhost"
        };

        private static readonly string[] VramCounterNames = new string[] { "Dedicated Usage", "Shared Usage" };

        private const long MB = 1024L * 1024L;

        // 一行扫描结果：rank 越小越可疑；Kind 说明这条是吃内存、吃显存还是都吃
        private sealed class Row
        {
            public int Rank;
            public string Kind = "内存";
            public bool Killable;
            public ListViewItem Item;
        }

        internal ZombieCleanerForm()
        {
            Text = "大模型占用清理（显存 / 内存） / 僵尸进程";
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(900, 520);
            MinimumSize = new Size(840, 440);
            TopMost = true;
            ShowInTaskbar = true;
            Font = new Font("Microsoft YaHei UI", 9f);

            _tabs = new TabControl();
            _tabs.Dock = DockStyle.Fill;

            // ======================= Tab1：进程 =======================
            TabPage tabProc = new TabPage("进程");

            Panel header = new Panel();
            header.Dock = DockStyle.Top;
            header.Height = 84;

            Label tip = new Label();
            tip.Dock = DockStyle.Top;
            tip.Height = 58;
            tip.Padding = new Padding(12, 8, 12, 4);
            tip.Text = "「用途」列说明这个程序是干什么的，「能不能清理」列直接给结论：" +
                       "可以清理 / 可清理，需你确认 / 不用清理 / 不可清理（附原因）。" +
                       "真正无响应的会自动勾选，其余需你自己判断；系统关键进程与常见前台应用不在候选内。" +
                       "内存按“提交大小”统计（工作集被系统回收后仍能看出占用）。";
            tip.ForeColor = Color.FromArgb(80, 80, 80);

            _chkAll = new CheckBox();
            _chkAll.AutoSize = true;
            _chkAll.Location = new Point(12, 62);
            _chkAll.Text = "显示全部进程（含正常运行 / 系统进程，仅供参考，不可结束）";
            _chkAll.CheckedChanged += delegate(object s, EventArgs e) { RefreshList(); RefreshStatus(); };

            Label fltLabel = new Label();
            fltLabel.AutoSize = true;
            fltLabel.Location = new Point(440, 63);
            fltLabel.Text = "只看：";

            _filter = new ComboBox();
            _filter.DropDownStyle = ComboBoxStyle.DropDownList;
            _filter.Location = new Point(482, 59);
            _filter.Width = 130;
            _filter.Items.Add("全部类型");
            _filter.Items.Add("有显存占用");
            _filter.Items.Add("仅内存占用");
            _filter.SelectedIndex = 0;
            _filter.SelectedIndexChanged += delegate(object s, EventArgs e) { RefreshList(); };

            header.Controls.Add(tip);
            header.Controls.Add(_chkAll);
            header.Controls.Add(fltLabel);
            header.Controls.Add(_filter);

            _list = new ListView();
            _list.Dock = DockStyle.Fill;
            _list.View = View.Details;
            _list.CheckBoxes = true;
            _list.FullRowSelect = true;
            _list.HideSelection = false;
            _list.ShowItemToolTips = true;
            _list.Columns.Add("进程", 140);
            _list.Columns.Add("PID", 50, HorizontalAlignment.Right);
            _list.Columns.Add("类型", 70);
            _list.Columns.Add("内存 MB", 62, HorizontalAlignment.Right);
            _list.Columns.Add("显存 MB", 62, HorizontalAlignment.Right);
            _list.Columns.Add("CPU %", 52, HorizontalAlignment.Right);
            _list.Columns.Add("运行时长", 62, HorizontalAlignment.Right);
            _list.Columns.Add("用途", 150);
            _list.Columns.Add("能不能清理", 230);

            Panel bottom = new Panel();
            bottom.Dock = DockStyle.Bottom;
            bottom.Height = 52;

            _status = new Label();
            _status.Dock = DockStyle.Fill;
            _status.TextAlign = ContentAlignment.MiddleLeft;
            _status.Padding = new Padding(12, 0, 8, 0);
            _status.AutoEllipsis = true;
            _status.Text = "正在扫描…";

            _btnRefresh = new Button();
            _btnRefresh.Text = "重新扫描(&S)";
            _btnRefresh.Size = new Size(110, 30);
            _btnRefresh.Margin = new Padding(4, 11, 4, 0);
            _btnRefresh.Click += delegate(object s, EventArgs e) { Scan(); };

            _btnKill = new Button();
            _btnKill.Text = "结束选中进程(&K)";
            _btnKill.Size = new Size(130, 30);
            _btnKill.Margin = new Padding(4, 11, 4, 0);
            _btnKill.Click += delegate(object s, EventArgs e) { KillSelected(); };

            _btnClose = new Button();
            _btnClose.Text = "关闭";
            _btnClose.Size = new Size(80, 30);
            _btnClose.Margin = new Padding(4, 11, 10, 0);
            _btnClose.Click += delegate(object s, EventArgs e) { Close(); };

            FlowLayoutPanel btnBar = new FlowLayoutPanel();
            btnBar.Dock = DockStyle.Right;
            btnBar.FlowDirection = FlowDirection.LeftToRight;
            btnBar.WrapContents = false;
            btnBar.AutoSize = true;
            btnBar.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            btnBar.Controls.Add(_btnRefresh);
            btnBar.Controls.Add(_btnKill);
            btnBar.Controls.Add(_btnClose);

            bottom.Controls.Add(_status);
            bottom.Controls.Add(btnBar);

            tabProc.Controls.Add(_list);
            tabProc.Controls.Add(bottom);
            tabProc.Controls.Add(header);

            // ======================= Tab1：大模型占用（显存 / 内存） =======================
            TabPage tabModel = new TabPage("大模型占用（显存 / 内存）");

            Panel mHeader = new Panel();
            mHeader.Dock = DockStyle.Top;
            mHeader.Height = 84;

            Label mTip = new Label();
            mTip.Dock = DockStyle.Top;
            mTip.Height = 58;
            mTip.Padding = new Padding(12, 8, 12, 4);
            mTip.Text = "不用本地大模型时，这里把仍然占着显存 / 内存的模型权重卸掉：走 ollama 官方卸载接口，不结束任何进程。" +
                        "「显存 MB」与「内存 MB」分列统计，底部汇总个数与容量；卸载后显存立刻回落，下次提问会自动重新加载（首次响应慢几秒）。";
            mTip.ForeColor = Color.FromArgb(80, 80, 80);

            Label mFltLabel = new Label();
            mFltLabel.AutoSize = true;
            mFltLabel.Location = new Point(12, 64);
            mFltLabel.Text = "显示：";

            _mfilter = new ComboBox();
            _mfilter.DropDownStyle = ComboBoxStyle.DropDownList;
            _mfilter.Location = new Point(54, 60);
            _mfilter.Width = 150;
            _mfilter.Items.Add("全部模型");
            _mfilter.Items.Add("只看占显存的");
            _mfilter.Items.Add("只看占内存的");
            _mfilter.SelectedIndex = 0;
            _mfilter.SelectedIndexChanged += delegate(object s, EventArgs e) { RefreshModelList(); };

            mHeader.Controls.Add(mTip);
            mHeader.Controls.Add(mFltLabel);
            mHeader.Controls.Add(_mfilter);

            _mlist = new ListView();
            _mlist.Dock = DockStyle.Fill;
            _mlist.View = View.Details;
            _mlist.CheckBoxes = true;
            _mlist.FullRowSelect = true;
            _mlist.HideSelection = false;
            _mlist.ShowItemToolTips = true;
            _mlist.Columns.Add("模型", 195);
            _mlist.Columns.Add("参数", 70, HorizontalAlignment.Right);
            _mlist.Columns.Add("量化", 78);
            _mlist.Columns.Add("显存 MB", 82, HorizontalAlignment.Right);
            _mlist.Columns.Add("内存 MB", 82, HorizontalAlignment.Right);
            _mlist.Columns.Add("合计 MB", 82, HorizontalAlignment.Right);
            _mlist.Columns.Add("位置", 92);
            _mlist.Columns.Add("到期", 145);

            Panel mBottom = new Panel();
            mBottom.Dock = DockStyle.Bottom;
            mBottom.Height = 52;

            _mstatus = new Label();
            _mstatus.Dock = DockStyle.Fill;
            _mstatus.TextAlign = ContentAlignment.MiddleLeft;
            _mstatus.Padding = new Padding(12, 0, 8, 0);
            _mstatus.AutoEllipsis = true;
            _mstatus.Text = "正在查询本地模型服务…";

            _btnMRefresh = new Button();
            _btnMRefresh.Text = "刷新(&R)";
            _btnMRefresh.Size = new Size(90, 30);
            _btnMRefresh.Margin = new Padding(4, 11, 4, 0);
            _btnMRefresh.Click += delegate(object s, EventArgs e) { ScanModels(); };

            _btnUnload = new Button();
            _btnUnload.Text = "卸载选中(&U)";
            _btnUnload.Size = new Size(120, 30);
            _btnUnload.Margin = new Padding(4, 11, 4, 0);
            _btnUnload.Click += delegate(object s, EventArgs e) { UnloadSelected(); };

            _btnUnloadAll = new Button();
            _btnUnloadAll.Text = "全部卸载(&A)";
            _btnUnloadAll.Size = new Size(120, 30);
            _btnUnloadAll.Margin = new Padding(4, 11, 10, 0);
            _btnUnloadAll.Click += delegate(object s, EventArgs e) { UnloadAll(); };

            FlowLayoutPanel mBtnBar = new FlowLayoutPanel();
            mBtnBar.Dock = DockStyle.Right;
            mBtnBar.FlowDirection = FlowDirection.LeftToRight;
            mBtnBar.WrapContents = false;
            mBtnBar.AutoSize = true;
            mBtnBar.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            mBtnBar.Controls.Add(_btnMRefresh);
            mBtnBar.Controls.Add(_btnUnload);
            mBtnBar.Controls.Add(_btnUnloadAll);

            mBottom.Controls.Add(_mstatus);
            mBottom.Controls.Add(mBtnBar);

            tabModel.Controls.Add(_mlist);
            tabModel.Controls.Add(mBottom);
            tabModel.Controls.Add(mHeader);

            // 模型页放第一页：这个窗口的主用途是“不用大模型时把显存 / 内存里的权重卸掉”，
            // 进程清理是附带功能。
            _tabs.TabPages.Add(tabModel);
            _tabs.TabPages.Add(tabProc);
            _tabs.SelectedIndexChanged += delegate(object s, EventArgs e)
            {
                // 进程扫描要 500ms 采样，切到进程页才做，别拖慢窗口首帧
                if (_tabs.SelectedIndex == 1 && !_procScanned) Scan();
            };
            Controls.Add(_tabs);
        }

        // 扫描放到窗口显示之后：模型页要发 HTTP、进程页要 500ms 采样间隔，
        // 放在构造函数里会让窗口迟迟不出现。
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            BeginInvoke(new MethodInvoker(InitialScan));
        }

        private void InitialScan()
        {
            ScanModels();
        }

        /// <summary>由主程序菜单指定打开哪一页：0 = 大模型占用，1 = 僵尸进程。</summary>
        internal void SelectPage(int page)
        {
            try
            {
                if (page == 1 && _tabs.TabPages.Count > 1) _tabs.SelectedIndex = 1;
                else if (_tabs.TabPages.Count > 0) _tabs.SelectedIndex = 0;
            }
            catch { }
        }

        // ==================== 进程：扫描 ====================

        private void Scan()
        {
            _procScanned = true;
            _status.Text = "正在扫描…";
            Cursor = Cursors.WaitCursor;

            Dictionary<int, long> vram = QueryProcessVram();
            _vramOk = vram.Count > 0;

            // 第一遍：记录 CPU 时间基线。取不到的进程（跨会话 / 权限不足）也要保留，
            // 否则它们会被整条丢出统计，导致“共 N 个进程”看起来比实际少一大截。
            List<Process> procs = new List<Process>();
            Dictionary<int, TimeSpan> cpuBase = new Dictionary<int, TimeSpan>();
            foreach (Process p in Process.GetProcesses())
            {
                try { cpuBase[p.Id] = p.TotalProcessorTime; }
                catch { }
                procs.Add(p);
            }

            System.Threading.Thread.Sleep(500);

            int cpuCount = Environment.ProcessorCount;
            _total = procs.Count;
            _protectedCount = 0;
            _suspicious = 0;
            _autoChecked = 0;
            _modelProcCount = 0;
            List<Row> rows = new List<Row>();

            foreach (Process p in procs)
            {
                try
                {
                    string name = p.ProcessName;
                    int pid = p.Id;
                    bool isProtected = IsProtected(name, pid);
                    if (isProtected) _protectedCount++;

                    // 内存口径：工作集与提交大小取大者。只用工作集不行——被系统回收过的进程
                    // （UWP 挂起、闲置服务）工作集会掉到几 MB，明明还占着几个 G 却判不出来。
                    long wsMB = 0, memMB = 0;
                    try
                    {
                        wsMB = p.WorkingSet64 / MB;
                        long privateMB = p.PrivateMemorySize64 / MB;
                        memMB = Math.Max(wsMB, privateMB);
                    }
                    catch { }

                    // CPU：拿不到基线的（系统服务）标记为未知（-1），不参与“空转”判定
                    double cpuPct = -1;
                    if (cpuBase.ContainsKey(pid))
                    {
                        try
                        {
                            TimeSpan now = p.TotalProcessorTime;
                            double ms = (now - cpuBase[pid]).TotalMilliseconds;
                            cpuPct = ms / (500.0 * cpuCount) * 100.0;
                        }
                        catch { cpuPct = -1; }
                    }

                    TimeSpan run = TimeSpan.Zero;
                    bool runOk = true;
                    try { run = DateTime.Now - p.StartTime; }
                    catch { runOk = false; }

                    IntPtr hwnd = IntPtr.Zero;
                    try { hwnd = p.MainWindowHandle; } catch { }
                    bool hasWindow = hwnd != IntPtr.Zero;
                    bool hung = false;
                    if (hasWindow)
                    {
                        try { hung = !p.Responding; } catch { hung = false; }
                    }

                    long vramMB = 0;
                    if (vram.ContainsKey(pid)) vramMB = vram[pid];

                    // 占用类型：让用户一眼看出这条是内存型还是显存型
                    string kind;
                    if (vramMB >= 1 && memMB >= 200) kind = "显存+内存";
                    else if (vramMB >= 1) kind = "显存";
                    else kind = "内存";

                    bool idle = (cpuPct >= 0 && cpuPct < 1.0) && runOk && run.TotalMinutes >= 10;

                    string verdict;
                    bool autoCheck = false;
                    bool killable = false;
                    int rank = 9;

                    if (IsModelService(name))
                    {
                        verdict = "不可清理 · 模型服务（去模型页卸载）";
                        rank = 6;
                        _modelProcCount++;
                    }
                    else if (isProtected)
                    {
                        verdict = "不可清理 · 系统/正常应用";
                        rank = 8;
                    }
                    else if (hung && wsMB <= 4 && memMB <= 32)
                    {
                        // 工作集被修剪到接近 0 的挂起态（UWP 常见）：系统已在回收，结束没有收益
                        verdict = "不用清理 · 已挂起（系统已回收）";
                        rank = 5;
                    }
                    else if (hung)
                    {
                        verdict = "可清理 · 无响应（已挂起）";
                        autoCheck = true;
                        killable = true;
                        rank = 0;
                    }
                    else if (vramMB >= 512 && idle)
                    {
                        verdict = "可清理需确认 · 占显存多但空转";
                        killable = true;
                        rank = 1;
                    }
                    else if (vramMB >= 512)
                    {
                        verdict = "暂不清理 · 占显存多，可能正在用";
                        rank = 4;
                    }
                    else if (vramMB >= 128 && !hasWindow && idle)
                    {
                        verdict = "可清理需确认 · 占显存、无窗口且空转";
                        killable = true;
                        rank = 2;
                    }
                    else if (!hasWindow && memMB >= 200 && idle)
                    {
                        verdict = "可清理需确认 · 占内存多、无窗口且空转";
                        killable = true;
                        rank = 3;
                    }
                    else
                    {
                        verdict = "不用清理 · 正常使用中";
                        rank = 7;
                    }

                    if (killable) _suspicious++;

                    string purpose = PurposeOf(name);

                    ListViewItem it = new ListViewItem(name);
                    it.SubItems.Add(pid.ToString());
                    it.SubItems.Add(kind);
                    it.SubItems.Add(memMB > 0 ? memMB.ToString() : "-");
                    it.SubItems.Add(_vramOk ? vramMB.ToString() : "-");
                    it.SubItems.Add(cpuPct >= 0 ? cpuPct.ToString("0.0") : "-");
                    it.SubItems.Add(runOk && run > TimeSpan.Zero ? FormatSpan(run) : "-");
                    it.SubItems.Add(purpose);
                    it.SubItems.Add(verdict);
                    it.ToolTipText = name + "（" + purpose + "）\r\n" + verdict;
                    it.Tag = killable ? (object)pid : null;   // Tag 为空 = 不可结束，KillSelected 会跳过
                    it.Checked = autoCheck;
                    if (autoCheck) { _autoChecked++; it.ForeColor = Color.FromArgb(160, 40, 40); }
                    else if (killable) it.ForeColor = Color.FromArgb(70, 70, 70);
                    else it.ForeColor = Color.FromArgb(140, 140, 140);

                    Row row = new Row();
                    row.Rank = rank;
                    row.Kind = kind;
                    row.Killable = killable;
                    row.Item = it;
                    rows.Add(row);
                }
                catch (Exception ex) { AppLog.Warn("zombie-list", ex); }
            }
            foreach (Process p in procs) { try { p.Dispose(); } catch { } }

            rows.Sort(delegate(Row a, Row b)
            {
                int c = a.Rank.CompareTo(b.Rank);
                if (c != 0) return c;
                return String.Compare(a.Item.Text, b.Item.Text, StringComparison.OrdinalIgnoreCase);
            });

            _rows = rows;
            RefreshList();
            RefreshStatus();
            Cursor = Cursors.Default;
        }

        /// <summary>按“显示全部进程 / 类型过滤”两个开关重填列表，不重新扫描。</summary>
        private void RefreshList()
        {
            _list.Items.Clear();
            bool showAll = _chkAll.Checked;
            int mode = _filter.SelectedIndex;   // 0 全部类型 1 有显存占用 2 仅内存占用
            int n = 0;
            foreach (Row r in _rows)
            {
                // 模型服务即使不可结束也放进候选页：它们是内存/显存的"大户"，
                // 用户需要看到它们并知道去「模型占用」页卸载，而不是在这里点结束。
                if (!showAll && !r.Killable && r.Rank != 6) continue;
                if (mode == 1 && r.Kind.IndexOf("显存") < 0) continue;
                if (mode == 2 && r.Kind != "内存") continue;
                _list.Items.Add(r.Item);
                n++;
            }
            if (n == 0)
            {
                ListViewItem info = new ListViewItem("（没有需要处理的进程）");
                info.SubItems.Add("-");
                info.SubItems.Add("-");
                info.SubItems.Add("-");
                info.SubItems.Add("-");
                info.SubItems.Add("-");
                info.SubItems.Add("-");
                info.SubItems.Add("已扫描 " + _total + " 个进程，当前筛选条件下没有候选");
                info.Tag = null;
                info.ForeColor = Color.FromArgb(120, 120, 120);
                _list.Items.Add(info);
            }
        }

        private void RefreshStatus()
        {
            string text = "共 " + _total + " 进程 · 排除系统/自身 " + _protectedCount + " · ";
            if (_suspicious == 0) text += "可清理候选 0";
            else text += "可清理候选 " + _suspicious + "，已勾选 " + _autoChecked;
            if (_modelProcCount > 0) text += " · 模型服务 " + _modelProcCount + "（见模型页）";
            if (!_vramOk) text += " · 显存数据不可用";
            _status.Text = text;
        }

        // ==================== 模型：扫描 / 筛选 / 卸载 ====================

        // 只在真正需要查询服务时才发请求。筛选切换只重绘列表（走缓存），不重扫。
        private void ScanModels()
        {
            _mstatus.Text = "正在查询 " + OllamaClient.BaseUrl + " …";   // 先定文案，再刷列表，避免残留“正在查询…”
            _mlist.Items.Clear();
            Cursor = Cursors.WaitCursor;

            string err;
            try { _models = OllamaClient.ListLoaded(out err, 1500); }
            catch (Exception ex) { _models = new List<OllamaClient.LoadedModel>(); err = "查询失败：" + ex.Message; }
            _mErr = err;
            Cursor = Cursors.Default;

            RefreshModelList();
        }

        // 把 _models 渲染到列表，并算“显存中几个 / 内存中几个 / 合计几 MB”。
        // 汇总永远按全部模型统计，不受筛选影响 —— 用户要的是真实数量，不是当前显示行数。
        private void RefreshModelList()
        {
            _mlist.Items.Clear();

            if (_mErr != null)
            {
                _mstatus.Text = _mErr;
                AddMInfoRow(_mErr);
                return;
            }

            int filter = _mfilter == null ? 0 : _mfilter.SelectedIndex;

            int nVram = 0, nMem = 0;
            double totVram = 0, totMem = 0, totAll = 0;

            foreach (OllamaClient.LoadedModel m in _models)
            {
                double vram = m.VramMB;
                double mem = m.SizeMB - m.VramMB;
                if (mem < 0) mem = 0;
                bool hasVram = vram >= 0.5;
                bool hasMem = mem >= 0.5;

                totAll += m.SizeMB;
                if (hasVram) { nVram++; totVram += vram; }
                if (hasMem) { nMem++; totMem += mem; }

                if (filter == 1 && !hasVram) continue;
                if (filter == 2 && !hasMem) continue;

                string place;
                if (hasVram && hasMem) place = "显存+内存";
                else if (hasVram) place = "全部在显存";
                else place = "纯内存";

                ListViewItem it = new ListViewItem(m.Name);
                it.SubItems.Add(String.IsNullOrEmpty(m.Param) ? "-" : m.Param);
                it.SubItems.Add(String.IsNullOrEmpty(m.Quant) ? "-" : m.Quant);
                it.SubItems.Add(((long)Math.Round(vram)).ToString());
                it.SubItems.Add(((long)Math.Round(mem)).ToString());
                it.SubItems.Add(((long)Math.Round(m.SizeMB)).ToString());
                it.SubItems.Add(place);
                it.SubItems.Add(ExpireText(m.Expires));
                it.Tag = m.Name;
                it.Checked = false;
                it.ForeColor = Color.FromArgb(40, 40, 40);
                _mlist.Items.Add(it);
            }

            if (_models.Count == 0)
            {
                _mstatus.Text = "当前没有已加载的模型：显存中 0 个、内存中 0 个，占用 0 MB（无需清理）";
                AddMInfoRow("没有已加载的模型，显存 / 内存里没有模型权重占用");
                return;
            }

            string tail = filter == 0 ? "" : "（筛选后显示 " + _mlist.Items.Count + " 行）";
            _mstatus.Text = "显存中 " + nVram + " 个 " + ((long)Math.Round(totVram)) + " MB · 内存中 "
                + nMem + " 个 " + ((long)Math.Round(totMem)) + " MB · 共 " + _models.Count + " 个模型 "
                + ((long)Math.Round(totAll)) + " MB" + tail;

            if (filter != 0 && _mlist.Items.Count == 0)
                AddMInfoRow(filter == 1 ? "当前没有模型占用显存（模型都在内存里）" : "当前没有模型占用内存（模型都在显存里）");
        }

        private static string ExpireText(DateTime expires)
        {
            if (expires == DateTime.MinValue) return "到期未知";
            if (expires.Year >= DateTime.Now.Year + 1) return "常驻不释放";
            if (expires <= DateTime.Now) return "即将释放";
            return expires.ToString("HH:mm") + " 自动释放";
        }

        // 提示行：占满 8 列（末列放说明），Tag=null 因此不参与卸载
        private void AddMInfoRow(string text)
        {
            ListViewItem info = new ListViewItem("—");
            for (int i = 0; i < 6; i++) info.SubItems.Add("-");
            info.SubItems.Add(text);
            info.Tag = null;
            info.ForeColor = Color.FromArgb(120, 120, 120);
            _mlist.Items.Add(info);
        }

        private void UnloadSelected()
        {
            List<string> names = new List<string>();
            foreach (ListViewItem it in _mlist.Items)
            {
                if (it.Tag == null || !it.Checked) continue;
                string name = (string)it.Tag;
                if (!names.Contains(name)) names.Add(name);
            }
            if (names.Count == 0)
            {
                MessageBox.Show("请先勾选要卸载的模型（列表左侧复选框）。", "卸载模型",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            UnloadModels(names);
        }

        private void UnloadAll()
        {
            if (_mErr != null) return;
            List<string> names = new List<string>();
            foreach (OllamaClient.LoadedModel m in _models)
                if (!names.Contains(m.Name)) names.Add(m.Name);
            if (names.Count == 0)
            {
                MessageBox.Show("当前没有已加载的模型，无需卸载。", "卸载模型",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            UnloadModels(names);
        }

        private void UnloadModels(List<string> names)
        {
            // 先按“显存 / 内存”分别统计这次要释放多少，确认框和结果框都给真实数字
            int nVram = 0, nMem = 0;
            double vramMB = 0, memMB = 0;
            foreach (OllamaClient.LoadedModel m in _models)
            {
                if (!names.Contains(m.Name)) continue;
                double vram = m.VramMB;
                double mem = m.SizeMB - m.VramMB;
                if (mem < 0) mem = 0;
                if (vram >= 0.5) { nVram++; vramMB += vram; }
                if (mem >= 0.5) { nMem++; memMB += mem; }
            }

            string brief = names.Count <= 5 ? string.Join("、", names.ToArray())
                : string.Join("、", names.GetRange(0, 5).ToArray()) + " 等 " + names.Count + " 个";
            DialogResult dr = MessageBox.Show(
                "将让 ollama 卸载以下模型：\r\n\r\n" + brief +
                "\r\n\r\n涉及：占显存 " + nVram + " 个（约 " + ((long)Math.Round(vramMB)) + " MB）、占内存 "
                + nMem + " 个（约 " + ((long)Math.Round(memMB)) + " MB）。" +
                "\r\n\r\n只释放模型权重，不结束 ollama / llama-server 进程；" +
                "下次提问会自动重新加载（首次响应慢几秒）。是否继续？",
                "确认卸载模型", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (dr != DialogResult.Yes) return;

            Cursor = Cursors.WaitCursor;
            int ok = 0, fail = 0;
            string lastErr = "";
            foreach (string name in names)
            {
                string err;
                if (OllamaClient.Unload(name, out err, 20000)) ok++;
                else
                {
                    fail++;
                    lastErr = err;
                    if (!String.IsNullOrEmpty(err)) AppLog.Warn("model-unload", new Exception(err));
                }
            }
            Cursor = Cursors.Default;

            ScanModels();   // 重新查询，拿到释放后的真实占用

            int nV2 = 0, nM2 = 0;
            double v2 = 0, m2 = 0;
            foreach (OllamaClient.LoadedModel m in _models)
            {
                double vram = m.VramMB;
                double mem = m.SizeMB - m.VramMB;
                if (mem < 0) mem = 0;
                if (vram >= 0.5) { nV2++; v2 += vram; }
                if (mem >= 0.5) { nM2++; m2 += mem; }
            }

            MessageBox.Show("已卸载 " + ok + " 个模型" + (fail > 0 ? "，" + fail + " 个失败（" + lastErr + "）" : "")
                + "。\r\n当前剩余：显存中 " + nV2 + " 个 " + ((long)Math.Round(v2)) + " MB、内存中 "
                + nM2 + " 个 " + ((long)Math.Round(m2)) + " MB。",
                "卸载模型", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private static string FormatSpan(TimeSpan t)
        {
            if (t.TotalHours >= 1) return ((int)t.TotalHours) + "h" + t.Minutes + "m";
            if (t.TotalMinutes >= 1) return ((int)t.TotalMinutes) + "m" + t.Seconds + "s";
            return ((int)t.TotalSeconds) + "s";
        }

        private static bool IsModelService(string name)
        {
            string lower = name.ToLowerInvariant();
            return lower == "ollama" || lower == "ollama app" || lower == "llama-server"
                || lower == "ollama_llama_server" || lower.StartsWith("lmstudio") || lower == "lms";
        }

        // 常见进程「用途」词典：按关键词匹配、取最长命中，只回答“这程序是干什么的”，
        // 免得用户对着一堆 exe 名字瞎猜该不该结束。命中不到再按名字特征归类。
        private static readonly string[][] Purposes = new string[][]
        {
            new string[] { "ollama app", "本地大模型服务的外壳" },
            new string[] { "ollama", "本地大模型服务（跑模型用）" },
            new string[] { "llama-server", "大模型推理进程（真正装载模型权重）" },
            new string[] { "lmstudio", "本地大模型工作台" },
            new string[] { "koboldcpp", "本地大模型推理" },
            new string[] { "comfyui", "本地 AI 生图 / 生视频工作台" },
            new string[] { "doubao", "豆包（本助手）" },
            new string[] { "cursor", "Cursor 编辑器（AI 编程）" },
            new string[] { "chrome", "Chrome 浏览器" },
            new string[] { "msedge", "Edge 浏览器" },
            new string[] { "firefox", "Firefox 浏览器" },
            new string[] { "opera", "Opera 浏览器" },
            new string[] { "brave", "Brave 浏览器" },
            new string[] { "360se", "360 安全浏览器" },
            new string[] { "360chrome", "360 极速浏览器" },
            new string[] { "qqbrowser", "QQ 浏览器" },
            new string[] { "sogouexplorer", "搜狗浏览器" },
            new string[] { "iexplore", "IE 浏览器" },
            new string[] { "wechatappex", "微信小程序进程" },
            new string[] { "wechat", "微信" },
            new string[] { "weixin", "微信" },
            new string[] { "wxwork", "企业微信" },
            new string[] { "qqmusic", "QQ 音乐" },
            new string[] { "qqpctray", "腾讯电脑管家（托盘）" },
            new string[] { "qq", "QQ / 腾讯系程序" },
            new string[] { "tim", "TIM（办公版 QQ）" },
            new string[] { "dingtalk", "钉钉" },
            new string[] { "feishu", "飞书" },
            new string[] { "lark", "飞书" },
            new string[] { "wemeetapp", "腾讯会议" },
            new string[] { "zoom", "Zoom 会议" },
            new string[] { "teams", "Teams" },
            new string[] { "wps", "WPS Office" },
            new string[] { "winword", "Word 文档" },
            new string[] { "excel", "Excel 表格" },
            new string[] { "powerpnt", "PowerPoint 演示" },
            new string[] { "outlook", "Outlook 邮件" },
            new string[] { "onenote", "OneNote 笔记" },
            new string[] { "acrord32", "Acrobat 阅读 PDF" },
            new string[] { "foxitreader", "福昕阅读器（PDF）" },
            new string[] { "devenv", "Visual Studio" },
            new string[] { "code", "VS Code 编辑器" },
            new string[] { "idea64", "IntelliJ IDEA" },
            new string[] { "pycharm64", "PyCharm" },
            new string[] { "webstorm64", "WebStorm" },
            new string[] { "goland64", "GoLand" },
            new string[] { "clion64", "CLion" },
            new string[] { "rider64", "Rider" },
            new string[] { "studio64", "Android Studio" },
            new string[] { "sublime_text", "Sublime Text" },
            new string[] { "notepad++", "Notepad++ 文本编辑" },
            new string[] { "notepad", "记事本" },
            new string[] { "navicat", "Navicat 数据库工具" },
            new string[] { "dbeaver", "DBeaver 数据库工具" },
            new string[] { "ssms", "SQL Server 管理工具" },
            new string[] { "postman", "Postman 接口调试" },
            new string[] { "fiddler", "Fiddler 抓包" },
            new string[] { "wireshark", "Wireshark 抓包" },
            new string[] { "vmmem", "WSL / 虚拟机的内存占用" },
            new string[] { "vmcompute", "Hyper-V 虚拟机服务" },
            new string[] { "docker", "Docker 容器" },
            new string[] { "powershell", "PowerShell 命令行" },
            new string[] { "pwsh", "PowerShell 7 命令行" },
            new string[] { "windowsterminal", "Windows 终端" },
            new string[] { "conhost", "命令行宿主窗口" },
            new string[] { "cmd", "cmd 命令行" },
            new string[] { "fastgithub", "GitHub 访问加速工具" },
            new string[] { "steam++", "Steam 加速 / 网络工具" },
            new string[] { "watt toolkit", "网络加速工具箱" },
            new string[] { "git", "Git 版本控制" },
            new string[] { "pythonw", "Python 脚本（无窗口）" },
            new string[] { "python", "Python 脚本 / 程序" },
            new string[] { "node", "Node.js 程序" },
            new string[] { "javaw", "Java 程序（无窗口）" },
            new string[] { "java", "Java 程序" },
            new string[] { "dotnet", ".NET 程序" },
            new string[] { "ffmpeg", "音视频转码" },
            new string[] { "nginx", "Web 服务（nginx）" },
            new string[] { "mysqld", "MySQL 数据库" },
            new string[] { "postgres", "PostgreSQL 数据库" },
            new string[] { "sqlservr", "SQL Server 数据库" },
            new string[] { "mongod", "MongoDB 数据库" },
            new string[] { "redis", "Redis 缓存服务" },
            new string[] { "photoshop", "Photoshop 图像处理" },
            new string[] { "illustrator", "Illustrator 矢量绘图" },
            new string[] { "premiere", "Premiere 视频剪辑" },
            new string[] { "afterfx", "After Effects 特效" },
            new string[] { "jianying", "剪辑（视频编辑）" },
            new string[] { "capcut", "剪辑（视频编辑）" },
            new string[] { "resolve", "达芬奇调色 / 剪辑" },
            new string[] { "blender", "Blender 三维建模" },
            new string[] { "potplayer", "PotPlayer 播放器" },
            new string[] { "vlc", "VLC 播放器" },
            new string[] { "mpc-hc64", "MPC-HC 播放器" },
            new string[] { "cloudmusic", "网易云音乐" },
            new string[] { "spotify", "Spotify 音乐" },
            new string[] { "foobar2000", "foobar2000 音乐" },
            new string[] { "thunder", "迅雷下载" },
            new string[] { "baidunetdisk", "百度网盘" },
            new string[] { "aliyundrive", "阿里云盘" },
            new string[] { "onedrive", "OneDrive 云同步" },
            new string[] { "dropbox", "Dropbox 云同步" },
            new string[] { "qbittorrent", "qBittorrent 下载" },
            new string[] { "idman", "IDM 下载器" },
            new string[] { "bandizip", "Bandizip 压缩工具" },
            new string[] { "7zfm", "7-Zip 压缩工具" },
            new string[] { "winrar", "WinRAR 压缩工具" },
            new string[] { "steamwebhelper", "Steam 内置浏览器" },
            new string[] { "steam", "Steam 游戏平台" },
            new string[] { "epicgameslauncher", "Epic 游戏平台" },
            new string[] { "wegame", "WeGame 游戏平台" },
            new string[] { "battle.net", "暴雪战网" },
            new string[] { "nvcontainer", "NVIDIA 驱动服务" },
            new string[] { "nvsphelper64", "NVIDIA 显卡驱动组件" },
            new string[] { "nvidia overlay", "NVIDIA 游戏内覆盖层（录屏 / 滤镜）" },
            new string[] { "nvspcaps64", "NVIDIA 录屏组件" },
            new string[] { "nvtelemetry", "NVIDIA 遥测上传" },
            new string[] { "igfxem", "Intel 核显管理" },
            new string[] { "obs64", "OBS 录屏 / 直播" },
            new string[] { "msmpeng", "Windows Defender 杀毒引擎" },
            new string[] { "securityhealthservice", "Windows 安全中心" },
            new string[] { "avp", "卡巴斯基杀毒" },
            new string[] { "huorong", "火绒安全" },
            new string[] { "360tray", "360 安全卫士（托盘）" },
            new string[] { "sunloginclient", "向日葵远程控制" },
            new string[] { "todesk", "ToDesk 远程控制" },
            new string[] { "anydesk", "AnyDesk 远程控制" },
            new string[] { "teamviewer", "TeamViewer 远程控制" },
            new string[] { "rustdesk", "RustDesk 远程控制" },
            new string[] { "clash", "代理客户端（Clash 系）" },
            new string[] { "v2ray", "代理客户端（V2Ray）" },
            new string[] { "sing-box", "代理客户端" },
            new string[] { "openvpn", "VPN 客户端" },
            new string[] { "wireguard", "VPN 客户端" },
            new string[] { "explorer", "资源管理器（桌面 / 文件窗口）" },
            new string[] { "systemsettings", "Windows 设置" },
            new string[] { "taskmgr", "任务管理器" },
            new string[] { "regedit", "注册表编辑器" },
            new string[] { "mmc", "Windows 管理控制台" },
            new string[] { "searchhost", "开始菜单搜索" },
            new string[] { "runtimebroker", "UWP 应用代理（系统）" },
            new string[] { "shellexperiencehost", "桌面外壳（系统）" },
            new string[] { "startmenuexperiencehost", "开始菜单（系统）" },
            new string[] { "textinputhost", "输入法候选窗（系统）" },
            new string[] { "ctfmon", "输入法框架（系统）" },
            new string[] { "audiodg", "音频设备（系统）" },
            new string[] { "spoolsv", "打印后台（系统）" },
            new string[] { "dwm", "桌面窗口管理（系统）" },
            new string[] { "svchost", "Windows 服务宿主（系统）" },
            new string[] { "lsass", "本地安全认证（系统）" },
            new string[] { "csrss", "Windows 子系统（系统）" },
            new string[] { "winlogon", "登录管理（系统）" },
            new string[] { "dllhost", "COM 组件宿主（系统）" },
            new string[] { "sihost", "系统托盘宿主（系统）" },
            new string[] { "hwinfo", "硬件监控工具" },
            new string[] { "aida64", "硬件检测工具" },
            new string[] { "gpuz", "GPU-Z 显卡检测" },
            new string[] { "cpuz", "CPU-Z 处理器检测" },
            new string[] { "crystaldiskinfo", "硬盘健康检测" },
            new string[] { "ccleaner", "系统清理工具" },
            new string[] { "cleanmgr", "Windows 磁盘清理" },
            new string[] { "msiexec", "安装 / 卸载程序（Windows Installer）" },
            new string[] { "officeclicktorun", "Office 更新组件" },
            new string[] { "googleupdate", "Google 更新程序" },
            new string[] { "wuauclt", "Windows 更新" },
            new string[] { "usoclient", "Windows 更新" }
        };

        private static string PurposeOf(string name)
        {
            if (String.IsNullOrEmpty(name)) return "未知";
            string lower = name.ToLowerInvariant();
            string best = null;
            int bestLen = 0;
            foreach (string[] e in Purposes)
            {
                if (e[0].Length <= bestLen) continue;
                if (KeywordHit(lower, e[0]))
                {
                    best = e[1];
                    bestLen = e[0].Length;
                }
            }
            if (best != null) return best;

            // 没收录/没命中关键词的按名字特征给个方向，别只写“未知”
            if (lower.IndexOf("service", StringComparison.Ordinal) >= 0) return "某个软件的后台服务";
            if (lower.IndexOf("update", StringComparison.Ordinal) >= 0) return "某个软件的更新程序";
            if (lower.IndexOf("helper", StringComparison.Ordinal) >= 0) return "某个软件的辅助进程";
            if (lower.IndexOf("setup", StringComparison.Ordinal) >= 0
                || lower.IndexOf("install", StringComparison.Ordinal) >= 0) return "安装 / 升级程序";
            if (lower.IndexOf("host", StringComparison.Ordinal) >= 0) return "某个软件的宿主进程";
            return "未收录的程序（看它有没有窗口、是否空转再判断）";
        }

        // 关键词必须“整词开头”命中：等于、以它开头，或前面紧挨空格 / - _ . ，
        // 否则 "fastgithub" 会因为含 "git" 被错标成 Git。（纯 contains 太容易误判）
        private static bool KeywordHit(string lowerName, string kw)
        {
            if (lowerName == kw) return true;
            if (lowerName.StartsWith(kw, StringComparison.Ordinal)) return true;
            int idx = lowerName.IndexOf(kw, StringComparison.Ordinal);
            while (idx > 0)
            {
                char prev = lowerName[idx - 1];
                if (prev == ' ' || prev == '-' || prev == '_' || prev == '.' || prev == '\\' || prev == '/')
                    return true;
                idx = lowerName.IndexOf(kw, idx + 1, StringComparison.Ordinal);
            }
            return false;
        }

        private static bool IsProtected(string name, int pid)
        {
            if (pid <= 4) return true;
            int self = Process.GetCurrentProcess().Id;
            if (pid == self) return true;
            string lower = name.ToLowerInvariant();
            if (lower.StartsWith("sysinfodash")) return true;
            foreach (string s in ProtectedNames)
            {
                if (lower == s) return true;
            }
            return false;
        }

        // 读取每个进程的显存占用（MB）。使用 "GPU Process Memory" 类别（实例名形如 pid_1234_luid_...），
        // 注意不能用 "GPU Adapter Memory"——那是按适配器统计的，没有 pid 实例。
        private static Dictionary<int, long> QueryProcessVram()
        {
            Dictionary<int, long> map = new Dictionary<int, long>();
            try
            {
                PerformanceCounterCategory cat = new PerformanceCounterCategory("GPU Process Memory");
                string[] insts = cat.GetInstanceNames();
                Regex re = new Regex(@"pid_(\d+)");
                foreach (string inst in insts)
                {
                    Match m = re.Match(inst);
                    if (!m.Success) continue;
                    int pid = int.Parse(m.Groups[1].Value);
                    long bytes = 0;
                    foreach (string counter in VramCounterNames)
                    {
                        try
                        {
                            using (PerformanceCounter pc = new PerformanceCounter("GPU Process Memory", counter, inst, true))
                            {
                                pc.NextValue();
                                bytes += (long)pc.NextValue();
                            }
                        }
                        catch (Exception ex) { AppLog.Warn("gpu-mem-counter", ex); }
                    }
                    if (bytes <= 0) continue;
                    long mb = bytes / MB;
                    if (map.ContainsKey(pid)) map[pid] += mb; else map[pid] = mb;
                }
            }
            catch (Exception ex) { AppLog.Warn("gpu-mem-scan", ex); }
            return map;
        }

        // ==================== 结束进程 ====================

        private void KillSelected()
        {
            List<int> pids = new List<int>();
            List<string> names = new List<string>();
            int skipped = 0;
            foreach (ListViewItem it in _list.Items)
            {
                if (!it.Checked) continue;
                if (it.Tag == null) { skipped++; continue; }   // 系统/正常/模型服务，不允许结束
                pids.Add((int)it.Tag);
                names.Add(it.Text + "(" + it.SubItems[1].Text + ")");
            }
            if (pids.Count == 0)
            {
                MessageBox.Show(skipped > 0
                    ? "选中的 " + skipped + " 个进程属于系统 / 正常应用 / 模型服务，不在可结束范围内。\r\n（模型占用请到「模型占用」页卸载）"
                    : "当前没有勾选任何进程。",
                    "清理僵尸进程", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string brief = names.Count <= 5 ? string.Join("、", names.ToArray())
                : string.Join("、", names.GetRange(0, 5).ToArray()) + " 等 " + names.Count + " 个";
            DialogResult dr = MessageBox.Show(
                "即将强制结束以下进程：\r\n\r\n" + brief +
                "\r\n\r\n未保存的数据可能丢失，请确认这些进程确实已无用途。是否继续？",
                "确认结束进程", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (dr != DialogResult.Yes) return;

            int ok = 0, fail = 0;
            foreach (int pid in pids)
            {
                try
                {
                    Process p = Process.GetProcessById(pid);
                    p.Kill();
                    p.WaitForExit(3000);
                    ok++;
                }
                catch (Exception ex) { fail++; AppLog.Warn("zombie-kill", ex); }
            }
            MessageBox.Show("已结束 " + ok + " 个进程" + (fail > 0 ? "，" + fail + " 个失败（可能已退出或权限不足）" : "")
                + (skipped > 0 ? "；另有 " + skipped + " 个系统进程已跳过" : "") + "。",
                "清理僵尸进程", MessageBoxButtons.OK, MessageBoxIcon.Information);
            Scan();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // 关闭不影响主程序
            base.OnFormClosing(e);
        }
    }
}

