using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;
using System.Reflection;

namespace SysInfoDash
{
    /// <summary>单个磁盘的容量信息（含该盘自己的读写速率，便于分辨是哪块盘在动）。</summary>
    public class DiskInfo
    {
        public string Name;
        public ulong TotalBytes;
        public ulong FreeBytes;
        public double ReadBps;          // 本盘读字节/秒
        public double WriteBps;         // 本盘写字节/秒
        public bool ReadActive;         // 本盘正在读（灯亮）
        public bool WriteActive;        // 本盘正在写（灯亮）
    }

    /// <summary>一次采集得到的不可变快照。</summary>
    public class SysInfoSnapshot
    {
        public float CpuUsage = 0f;          // %
        public bool CpuValid = false;        // false 表示这一轮还没取到有效的 CPU 间隔，UI 应显示占位而不是 0%
        public float CpuMhz = 0f;            // 当前频率 MHz
        public float CpuMaxMhz = 0f;         // 标称最大频率 MHz
        public float? CpuTemp = null;        // °C
        public ulong MemTotalMB = 0;
        public ulong MemUsedMB = 0;
        // 提交内存（= 物理内存 + 页面文件）：任务管理器里的“已提交 x/y”。
        // 物理内存看着还有空余、提交已接近上限时，程序会开始失败，这一行能提前看出来。
        public ulong CommitTotalMB = 0;
        public ulong CommitUsedMB = 0;
        // 系统已运行秒数（GetTickCount64，不含休眠/待机时长）
        public double UptimeSec = 0;
        public float? GpuUsage = null;       // %
        public float? GpuTemp = null;        // °C
        public ulong GpuDedTotalMB = 0;      // 专用显存
        public ulong GpuDedUsedMB = 0;
        public ulong GpuSharedTotalMB = 0;   // 共享内存（非本地段）
        public ulong GpuSharedUsedMB = 0;
        public double NetDownBps = 0;        // 接收字节/秒
        public double NetUpBps = 0;          // 发送字节/秒
        public double NetDownPeak = 0;
        public double NetUpPeak = 0;
        public long NetLinkBits = 0;         // 参与统计的物理网卡中最高链路速率（bit/s），仅供兼容/兜底
        public double NetDownRatio = 0;      // 0~1：各物理网卡“接收链路利用率”的最大值
        public double NetUpRatio = 0;        // 0~1：各物理网卡“发送链路利用率”的最大值
        public ulong NetTotalRxBytes = 0;    // 本次开机以来累计接收字节（物理网卡合计）
        public ulong NetTotalTxBytes = 0;    // 本次开机以来累计发送字节
        // GPU 功耗 / 频率 / 风扇：nvidia-smi 顺手就能查到，不必额外装东西
        public float? GpuPowerW = null;
        public float GpuPowerLimitW = 0f;
        public float? GpuClockMhz = null;
        public float? GpuFanPct = null;      // GPU 风扇转速百分比（nvidia-smi 报的是 %，不是 RPM）
        // CPU 风扇转速（主板 Super I/O，需管理员 + 传感器库）
        public float? CpuFanRpm = null;
        // 电池（只有笔记本等带电池的机器才有值）
        public bool HasBattery = false;
        public int BatteryPercent = -1;
        public string BatteryText = "";
        public List<DiskInfo> Disks = new List<DiskInfo>();
        public double DiskReadBps = 0;
        public double DiskWriteBps = 0;
        public bool DiskReadActive = false;
        public bool DiskWriteActive = false;
        // 最忙那块盘的“活动时间百分比”（PhysicalDisk\% Disk Time 的实例最大值）
        public float DiskActivePct = 0f;
        public bool DiskActiveValid = false;
    }

    /// <summary>
    /// 后台线程持续采集系统信息，UI 通过 Current 读取最近一次快照。
    /// </summary>
    public class SysInfoCollector : IDisposable
    {
        private PerformanceCounter _cpuPerf;      // 只在 GetSystemTimes 不可用时才按需创建
        private bool _countersReady;      // 性能计数器是否已在后台初始化完成
        private PerformanceCounter _cpuFreqPct;

        // CPU 利用率用 GetSystemTimes 两次差分（稳定、零 PDH 开销）
        private ulong _prevCpuIdle;
        private ulong _prevCpuTotal;
        private bool _cpuTimesInit;
        private float _lastCpuUsage;
        private bool _hasValidCpu;
        // 网络流量改用 NetworkInterface 累计字节数做差值，避免 PerformanceCounter 取不到值导致数字不变
        private DateTime _netPrevTime = DateTime.MinValue;
        private ulong _netPrevDown = 0;
        private ulong _netPrevUp = 0;
        private Dictionary<string, PerformanceCounter> _diskRead = new Dictionary<string, PerformanceCounter>();
        private Dictionary<string, PerformanceCounter> _diskWrite = new Dictionary<string, PerformanceCounter>();
        private Dictionary<string, PerformanceCounter> _diskBusy = new Dictionary<string, PerformanceCounter>();
        private Dictionary<string, PerformanceCounter> _gpuEng = new Dictionary<string, PerformanceCounter>();
        private Dictionary<string, PerformanceCounter> _gpuDedUsed = new Dictionary<string, PerformanceCounter>();
        private Dictionary<string, PerformanceCounter> _gpuShUsed = new Dictionary<string, PerformanceCounter>();

        private string[] _netInstances = new string[0];
        private string[] _diskInstances = new string[0];

        private float _cpuMaxMhz;
        private int _lastGpuMs = -100000;
        private int _lastTempMs = -100000;
        private bool _nvidiaAvailable;
        private bool _gpuAdapterMemAvailable;
        private bool _gpuEngineAvailable;

        // 最近一次有效值缓存：采集周期之间的快照沿用缓存，避免 UI 在 N/A 与数值间跳动
        private float? _lastCpuTemp;            // 最近有效 CPU 温度
        private int _lastCpuTempOkMs = -100000; // 该值获取时刻
        private float? _lastGpuUsage;           // 最近有效 GPU 利用率
        private float? _lastGpuTemp;            // 最近有效 GPU 温度
        private int _lastGpuOkMs = -100000;     // GPU 利用率获取时刻
        private float? _lastCpuFan;             // 最近有效 CPU 风扇转速
        private int _lastFanOkMs = -100000;
        private float? _lastGpuPower;           // 最近有效 GPU 功耗
        private float _lastGpuPowerLimit;       // 功耗上限（W）
        private float? _lastGpuClock;           // 显卡当前频率（MHz）
        private float? _lastGpuFan;             // 显卡风扇百分比
        private int _lastGpuPowerOkMs = -100000;

        // 显存容量（专用/共享总量），由后台线程一次性获取
        private ulong _gpuDedTotalMB;
        private ulong _gpuSharedTotalMB;
        // 显存当前用量缓存：2 秒采集一次，但每秒都生成快照，
        // 必须缓存上次采集值，否则奇数秒快照里用量为 0，导致条状图/数值每秒闪烁
        private ulong _gpuDedUsedMB;
        private ulong _gpuSharedUsedMB;
        private double _peakDown, _peakUp;

        // 采样间隔：500ms。CPU/内存/网络/磁盘这类指标对突发更敏感，1s 会让网速条看起来“一格一格跳”；
        // GPU（2s）与温度（5s）仍按各自周期取，避免驱动调用过频。
        private const int SampleIntervalMs = 500;

        // 峰值衰减：原来每秒衰减 3%（0.93），改成 500ms 后用 sqrt(0.93) 保持同样的半衰速度
        private const double PeakDecayPerTick = 0.9644;

        // 每块物理网卡的上一次累计字节数：用于按“单网卡链路利用率”算把手条，
        // 避免把多块网卡（尤其是 10Gbps 的 WSL/虚拟网卡）速率相加后把比例压到接近 0。
        private class NetPrev { public ulong Down, Up; public DateTime Time; }
        private readonly Dictionary<string, NetPrev> _netPrev = new Dictionary<string, NetPrev>();

        private volatile SysInfoSnapshot _current;
        private Thread _worker;
        private volatile bool _stop;

        public SysInfoSnapshot Current { get { return _current; } }

        public SysInfoCollector()
        {
            // 只做“便宜”的初始化：读一下 CPU 标称频率（注册表，几毫秒）。
            // 性能计数器（Processor / GPU 分类探测 / 磁盘实例）都要几百毫秒，
            // 全部挪到后台采集线程的第一次迭代里做（InitCounters），
            // 这样窗口不必等它们，先把界面画出来。
            try { _cpuMaxMhz = ReadCpuMaxMhz(); }
            catch { _cpuMaxMhz = 0f; }

            _nvidiaAvailable = File.Exists(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe"));

            // 后台获取显存容量（注册表/WMI/dxdiag；命中缓存时几乎不耗时）。
            // 延后 2 秒再开始：WMI 首次初始化会明显抢 CPU，和采集线程的 PDH 初始化撞在一起，
            // 会让“第一次出数”晚好几秒。显存总量晚 2 秒到不影响观感（此时用量已经在刷）。
            try
            {
                Thread capThread = new Thread(delegate()
                {
                    Thread.Sleep(2000);
                    QueryGpuCapacityOnce();
                });
                capThread.IsBackground = true;
                capThread.Start();
            }
            catch { }

            _worker = new Thread(WorkerLoop);
            _worker.IsBackground = true;
            _worker.Start();
        }

        /// <summary>
        /// 建立性能计数器与实例列表。放在后台线程执行：历史上仅两个 Processor 计数器
        /// 就要 340ms（偶发 4.5 秒），占满了原本属于“窗口出现”的时间。
        /// 现在 CPU 利用率改用 GetSystemTimes 自己差分，不再建 Processor 计数器。
        /// </summary>
        private void InitCounters()
        {
            if (_countersReady) return;
            Stopwatch sw = Stopwatch.StartNew();
            long m0 = 0, m1 = 0, m2 = 0, m3 = 0;

            // CPU：只做一次时间基线（微秒级），后面每轮差分算利用率
            PrimeCpuTimes();
            m0 = sw.ElapsedMilliseconds;

            try { _cpuFreqPct = new PerformanceCounter("Processor Information", "% of Maximum Frequency", "_Total"); _cpuFreqPct.NextValue(); }
            catch (Exception ex) { _cpuFreqPct = null; AppLog.Warn("cpu-freq-init", ex); }
            m1 = sw.ElapsedMilliseconds;

            try { _gpuEngineAvailable = PerformanceCounterCategory.Exists("GPU Engine"); }
            catch { _gpuEngineAvailable = false; }

            try { _gpuAdapterMemAvailable = PerformanceCounterCategory.Exists("GPU Adapter Memory"); }
            catch { _gpuAdapterMemAvailable = false; }
            m2 = sw.ElapsedMilliseconds;

            RefreshNetInstances();
            RefreshDiskInstances();
            m3 = sw.ElapsedMilliseconds;

            _countersReady = true;
            AppLog.Info("collector init: cpuBase=" + m0 + "ms cpuFreq=" + (m1 - m0) + "ms gpuCat=" + (m2 - m1)
                + "ms netdisk=" + (m3 - m2) + "ms total=" + m3 + "ms (background)");
        }

        // ---------------- 后台采集循环 ----------------

        private void WorkerLoop()
        {
            int tick = 0;
            try { InitCounters(); }
            catch (Exception ex) { AppLog.Warn("collector-init", ex); }

            while (!_stop)
            {
                try
                {
                    SysInfoSnapshot s = new SysInfoSnapshot();
                    int now = Environment.TickCount;

                    UpdateCpu(s);
                    UpdateMemory(s);
                    UpdateNet(s);
                    UpdateDisk(s);

                    // 系统运行时长：GetTickCount64 是毫秒计数，零开销
                    s.UptimeSec = NativeMethods.UptimeSeconds();

                    // 电池：只有带电池的机器才有意义（台式机直接不显示这一行）
                    s.HasBattery = _batHas;
                    s.BatteryPercent = _batPct;
                    s.BatteryText = _batText;

                    // 显存用量每轮都填充（容量由后台一次性获取），避免共享/专用显存数值随 GPU 采集周期抖动
                    s.GpuDedTotalMB = _gpuDedTotalMB;
                    s.GpuSharedTotalMB = _gpuSharedTotalMB;
                    s.GpuDedUsedMB = _gpuDedUsedMB;
                    s.GpuSharedUsedMB = _gpuSharedUsedMB;

                    if (now - _lastGpuMs >= 2000) { UpdateGpu(s); _lastGpuMs = now; }
                    if (now - _lastTempMs >= 5000) { UpdateTemp(s); UpdateBattery(); _lastTempMs = now; }

                    // 风扇 / GPU 功耗：必须放在上面两个“按周期采集”之后——
                    // 否则这一轮刚采到的值不会被写进缓存，缓存永远是空的（会一直显示 N/A）
                    if (s.CpuFanRpm.HasValue) { _lastCpuFan = s.CpuFanRpm; _lastFanOkMs = now; }
                    else if (_lastCpuFan.HasValue && now - _lastFanOkMs < 30000) s.CpuFanRpm = _lastCpuFan;

                    // GPU 的功耗/限制/频率/风扇是同一批 nvidia-smi 字段，一起缓存、一起补，
                    // 否则 2 秒采集间隔之间的那些帧会漏掉限制和频率（显示成只有“11W”）
                    if (s.GpuPowerW.HasValue) _lastGpuPower = s.GpuPowerW;
                    if (s.GpuPowerLimitW > 0f) _lastGpuPowerLimit = s.GpuPowerLimitW;
                    if (s.GpuClockMhz.HasValue) _lastGpuClock = s.GpuClockMhz;
                    if (s.GpuFanPct.HasValue) _lastGpuFan = s.GpuFanPct;
                    if (s.GpuPowerW.HasValue || s.GpuClockMhz.HasValue || s.GpuFanPct.HasValue)
                        _lastGpuPowerOkMs = now;
                    if (now - _lastGpuPowerOkMs < 10000)
                    {
                        if (!s.GpuPowerW.HasValue) s.GpuPowerW = _lastGpuPower;
                        if (s.GpuPowerLimitW <= 0f) s.GpuPowerLimitW = _lastGpuPowerLimit;
                        if (!s.GpuClockMhz.HasValue) s.GpuClockMhz = _lastGpuClock;
                        if (!s.GpuFanPct.HasValue) s.GpuFanPct = _lastGpuFan;
                    }

                    // 用最近一次有效值填充快照：采集失败或未到采集周期时保持稳定显示，
                    // 超过有效期（源持续不可用）才回到 N/A
                    if (s.CpuTemp.HasValue) { _lastCpuTemp = s.CpuTemp; _lastCpuTempOkMs = now; }
                    else if (_lastCpuTemp.HasValue && now - _lastCpuTempOkMs < 15000)
                        s.CpuTemp = _lastCpuTemp;

                    if (s.GpuTemp.HasValue) { _lastGpuTemp = s.GpuTemp; }
                    else if (_lastGpuTemp.HasValue && now - _lastGpuOkMs < 8000)
                        s.GpuTemp = _lastGpuTemp;

                    if (s.GpuUsage.HasValue) { _lastGpuUsage = s.GpuUsage; _lastGpuOkMs = now; }
                    else if (_lastGpuUsage.HasValue && now - _lastGpuOkMs < 8000)
                        s.GpuUsage = _lastGpuUsage;

                    _current = s;

                    if (++tick % 60 == 0)
                    {
                        RefreshNetInstances();
                        RefreshDiskInstances();
                    }
                }
                catch (Exception ex)
                {
                    // 单轮采集失败不影响后续轮次，但要留痕（同标签 60 秒只记一次）
                    AppLog.Warn("collect-loop", ex);
                }
                Thread.Sleep(SampleIntervalMs);
            }
        }

        // ---------------- 电池 ----------------

        private bool _batHas = false;
        private int _batPct = -1;
        private string _batText = "";

        /// <summary>
        /// 电池状态（笔记本才有）。用 SystemInformation.PowerStatus，不需要 WMI，也不额外加依赖；
        /// 台式机上 BatteryChargeStatus 为 NoSystemBattery，此时整行不显示。
        /// </summary>
        private void UpdateBattery()
        {
            try
            {
                System.Windows.Forms.PowerStatus ps = System.Windows.Forms.SystemInformation.PowerStatus;
                if (ps.BatteryChargeStatus == System.Windows.Forms.BatteryChargeStatus.NoSystemBattery)
                {
                    _batHas = false;
                    _batPct = -1;
                    _batText = "";
                    return;
                }
                _batHas = true;
                float p = ps.BatteryLifePercent;
                _batPct = (p >= 0f && p <= 1f) ? (int)Math.Round(p * 100) : -1;

                bool charging = (ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online);
                string state;
                if (charging) state = (_batPct >= 100) ? "已充满" : "充电中";
                else state = "放电中";

                string tail = "";
                int sec = ps.BatteryLifeRemaining;   // -1 表示系统还没算出预计时间
                if (!charging && sec > 0)
                {
                    int h = sec / 3600;
                    int m = (sec % 3600) / 60;
                    tail = " · " + h + "h" + (m < 10 ? "0" + m : m.ToString());
                }
                _batText = (_batPct >= 0 ? _batPct + "% " : "") + state + tail;
            }
            catch (Exception ex)
            {
                _batHas = false;
                AppLog.Warn("battery", ex);
            }
        }

        // ---------------- CPU ----------------

        private static float ReadCpuMaxMhz()
        {
            using (RegistryKey key = Registry.LocalMachine.OpenSubKey(
                @"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
            {
                if (key == null) return 0f;
                object mhz = key.GetValue("~MHz");
                object maxMhz = key.GetValue("MaxMHz");
                float v = 0f;
                if (maxMhz != null) { float.TryParse(maxMhz.ToString(), out v); }
                if (v <= 0f && mhz != null) { float.TryParse(mhz.ToString(), out v); }
                return v;
            }
        }

        private void UpdateCpu(SysInfoSnapshot s)
        {
            float v = SampleCpuPercent();
            if (v == -1f)   // 只有 GetSystemTimes 本身失败才退回性能计数器（-2 表示“还没拿到有效间隔”）
            {
                // GetSystemTimes 不可用（几乎不会发生）才退回性能计数器，且按需创建
                try
                {
                    if (_cpuPerf == null)
                    {
                        _cpuPerf = new PerformanceCounter("Processor", "% Processor Time", "_Total");
                        _cpuPerf.NextValue();
                    }
                    v = (float)_cpuPerf.NextValue();
                }
                catch (Exception ex) { AppLog.Warn("cpu-counter", ex); }
            }
            if (v >= 0f)
            {
                if (v > 100f) v = 100f;
                _lastCpuUsage = v;
                _hasValidCpu = true;
            }
            // 还没拿到过有效值（例如刚启动那不到一秒）就标记为无效：UI 显示占位符，而不是假的 0%
            s.CpuValid = _hasValidCpu;
            s.CpuUsage = _hasValidCpu ? _lastCpuUsage : 0f;
            float mhz = _cpuMaxMhz;
            if (_cpuFreqPct != null)
            {
                try
                {
                    float pct = (float)_cpuFreqPct.NextValue();
                    if (pct > 0f && _cpuMaxMhz > 0f) mhz = _cpuMaxMhz * (pct / 100f);
                }
                catch (Exception ex) { AppLog.Warn("cpu-freq", ex); }
            }
            s.CpuMhz = mhz;
            s.CpuMaxMhz = _cpuMaxMhz;
        }

        /// <summary>
        /// 用 GetSystemTimes 的两次差值算 CPU 利用率（内核时间里已含空闲时间，
        /// 所以 忙碌 = (kernel + user) - idle）。返回值语义：-1 = 系统调用失败；-2 = 还没有有效间隔（首次或过短）。
        /// 选它的原因：性能计数器 "Processor\% Processor Time" 在本机实测会偶发返回精确的 0
        /// （真实占用 5%~8% 时也报 0），而 GetSystemTimes 只是两次内核时间戳相减，稳定且几乎零开销。
        /// </summary>
        private float SampleCpuPercent()
        {
            NativeMethods.FILETIME idle, kernel, user;
            if (!NativeMethods.GetSystemTimes(out idle, out kernel, out user)) return -1f;

            ulong i = NativeMethods.ToUInt64(idle);
            ulong t = NativeMethods.ToUInt64(kernel) + NativeMethods.ToUInt64(user);
            if (!_cpuTimesInit)
            {
                _prevCpuIdle = i;
                _prevCpuTotal = t;
                _cpuTimesInit = true;
                return -2f;
            }

            ulong di = i - _prevCpuIdle;
            ulong dt = t - _prevCpuTotal;
            _prevCpuIdle = i;
            _prevCpuTotal = t;
            if (dt == 0) return -2f;
            if (dt < 500000UL) return -2f;   // 间隔太短（例如刚建立基线就采样）算出来的值全是噪声

            double busy = (double)(dt - di) * 100.0 / (double)dt;
            if (busy < 0) busy = 0;
            if (busy > 100) busy = 100;
            return (float)busy;
        }

        /// <summary>建立 CPU 时间基线（构造函数/初始化阶段调用，之后每轮才有差值可用）。</summary>
        private void PrimeCpuTimes()
        {
            NativeMethods.FILETIME idle, kernel, user;
            if (!NativeMethods.GetSystemTimes(out idle, out kernel, out user)) return;
            _prevCpuIdle = NativeMethods.ToUInt64(idle);
            _prevCpuTotal = NativeMethods.ToUInt64(kernel) + NativeMethods.ToUInt64(user);
            _cpuTimesInit = true;
        }

        // ---------------- 内存 ----------------

        private void UpdateMemory(SysInfoSnapshot s)
        {
            NativeMethods.MEMORYSTATUSEX m = new NativeMethods.MEMORYSTATUSEX();
            m.dwLength = (uint)Marshal.SizeOf(typeof(NativeMethods.MEMORYSTATUSEX));
            if (NativeMethods.GlobalMemoryStatusEx(ref m))
            {
                s.MemTotalMB = m.ullTotalPhys / (1024UL * 1024UL);
                s.MemUsedMB = (m.ullTotalPhys - m.ullAvailPhys) / (1024UL * 1024UL);
                // 提交内存：ullTotalPageFile 是“物理内存 + 页面文件”的提交上限，
                // 与任务管理器「性能 → 内存 → 已提交」口径一致
                s.CommitTotalMB = m.ullTotalPageFile / (1024UL * 1024UL);
                s.CommitUsedMB = (m.ullTotalPageFile > m.ullAvailPageFile)
                    ? (m.ullTotalPageFile - m.ullAvailPageFile) / (1024UL * 1024UL) : 0UL;
            }
        }

        // ---------------- 网络 ----------------

        // 判断是否为“非物理”网卡：虚拟交换机 / 虚拟机 / VPN / 隧道 / 蓝牙 PAN 等。
        // 这些网卡的链路速率（如 Hyper-V 的 10Gbps）与真实流量无关，若计入分母会让
        // 把手上的网速条被压成几个像素，看起来“一直不动”。
        private static bool IsVirtualNic(NetworkInterface ni)
        {
            if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                return true;

            string n = (ni.Name ?? "").ToLowerInvariant();
            string d = (ni.Description ?? "").ToLowerInvariant();
            string both = n + " " + d;

            string[] virtualKeys = new string[]
            {
                "loopback", "isatap", "teredo", "vethernet", "hyper-v", "virtual",
                "vmware", "virtualbox", "vbox", "tap-windows", "tap adapter", "tun",
                "wsl", "docker", "npcap", "loopback adapter", "bluetooth",
                "vpn", "wireguard", "openvpn", "zerotier", "tailscale", "hamachi"
            };
            foreach (string k in virtualKeys)
                if (both.Contains(k)) return true;

            // 名称形如“vEthernet (WSL …)”的 Hyper-V 虚拟交换机
            if (n.StartsWith("vethernet")) return true;
            return false;
        }

        private void RefreshNetInstances()
        {
            // 网络流量改为基于 NetworkInterface 累计字节统计，无需维护 PerformanceCounter 实例。
            // 同时清理已消失网卡的差值缓存，避免字典无限增长。
            try
            {
                List<string> alive = new List<string>();
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                    if (ni.OperationalStatus == OperationalStatus.Up) alive.Add(ni.Id);
                List<string> stale = new List<string>();
                foreach (string k in _netPrev.Keys)
                    if (!alive.Contains(k)) stale.Add(k);
                foreach (string k in stale) _netPrev.Remove(k);
            }
            catch (Exception ex) { AppLog.Warn("net-instances", ex); }
        }

        private void UpdateNet(SysInfoSnapshot s)
        {
            try
            {
                ulong recv = 0, sent = 0;          // 物理网卡合计
                ulong allRecv = 0, allSent = 0;    // 全部网卡合计（只有虚拟网卡时的兜底）
                long maxLinkBits = 0;
                double maxDown = 0, maxUp = 0;
                bool anyPhysical = false;
                DateTime now = DateTime.UtcNow;

                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;

                    ulong r, t;
                    try
                    {
                        var st = ni.GetIPStatistics();
                        r = (ulong)st.BytesReceived;
                        t = (ulong)st.BytesSent;
                    }
                    catch { continue; }

                    allRecv += r;
                    allSent += t;

                    if (IsVirtualNic(ni)) continue;   // 虚拟网卡既不计流量也不计链路速率
                    anyPhysical = true;
                    recv += r;
                    sent += t;

                    long speed = ni.Speed;            // bit/s
                    if (speed > maxLinkBits) maxLinkBits = speed;

                    string key = ni.Id;
                    NetPrev prev = null;
                    _netPrev.TryGetValue(key, out prev);
                    if (prev == null)
                    {
                        _netPrev[key] = new NetPrev { Down = r, Up = t, Time = now };
                        continue;
                    }

                    double sec = (now - prev.Time).TotalSeconds;
                    if (sec > 0.05 && speed > 0)
                    {
                        double d = (r >= prev.Down) ? (r - prev.Down) / sec : 0;   // 字节/秒
                        double u = (t >= prev.Up) ? (t - prev.Up) / sec : 0;
                        double dr = d * 8.0 / speed;      // 该网卡接收链路利用率
                        double ur = u * 8.0 / speed;
                        if (dr > maxDown) maxDown = dr;
                        if (ur > maxUp) maxUp = ur;
                    }
                    prev.Down = r;
                    prev.Up = t;
                    prev.Time = now;
                }

                // 机器上没有任何物理网卡在联网（例如只有 WSL / VPN 虚拟网卡）时，
                // 退回“全部网卡合计”，至少还能显示总量，不至于全为 0
                if (!anyPhysical) { recv = allRecv; sent = allSent; }

                // 累计流量：本次开机以来的网卡字节总数（物理网卡合计），不是速率
                s.NetTotalRxBytes = recv;
                s.NetTotalTxBytes = sent;

                s.NetLinkBits = maxLinkBits;
                s.NetDownRatio = (maxDown > 1) ? 1 : maxDown;
                s.NetUpRatio = (maxUp > 1) ? 1 : maxUp;

                if (_netPrevTime != DateTime.MinValue)
                {
                    double sec = (now - _netPrevTime).TotalSeconds;
                    if (sec > 0.05)
                    {
                        double d = (recv - _netPrevDown) / sec;
                        double u = (sent - _netPrevUp) / sec;
                        if (d < 0) d = 0;
                        if (u < 0) u = 0;
                        s.NetDownBps = d;
                        s.NetUpBps = u;
                    }
                }
                _netPrevTime = now;
                _netPrevDown = recv;
                _netPrevUp = sent;

                _peakDown = Math.Max(s.NetDownBps, _peakDown * PeakDecayPerTick);
                _peakUp = Math.Max(s.NetUpBps, _peakUp * PeakDecayPerTick);
                s.NetDownPeak = _peakDown;
                s.NetUpPeak = _peakUp;
            }
            catch (Exception ex) { AppLog.Warn("net-update", ex); }
        }

        // ---------------- 磁盘 ----------------

        private void RefreshDiskInstances()
        {
            try
            {
                if (!PerformanceCounterCategory.Exists("PhysicalDisk"))
                {
                    _diskInstances = new string[0];
                    return;
                }
                PerformanceCounterCategory cat = new PerformanceCounterCategory("PhysicalDisk");
                _diskInstances = cat.GetInstanceNames()
                    .Where(n => n != "_Total" && !n.StartsWith("Total", StringComparison.OrdinalIgnoreCase))
                    .ToArray();

                List<string> stale = new List<string>();
                foreach (string k in _diskRead.Keys)
                {
                    if (Array.IndexOf(_diskInstances, k) < 0)
                    {
                        try { _diskRead[k].Dispose(); } catch { }
                        try { _diskWrite[k].Dispose(); } catch { }
                        stale.Add(k);
                    }
                }
                foreach (string k in stale)
                {
                    _diskRead.Remove(k);
                    _diskWrite.Remove(k);
                    PerformanceCounter busy;
                    if (_diskBusy.TryGetValue(k, out busy))
                    {
                        try { busy.Dispose(); } catch { }
                        _diskBusy.Remove(k);
                    }
                }

                foreach (string inst in _diskInstances)
                {
                    if (!_diskRead.ContainsKey(inst))
                    {
                        try
                        {
                            PerformanceCounter r = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", inst);
                            r.NextValue();
                            _diskRead[inst] = r;
                        }
                        catch { }
                        try
                        {
                            PerformanceCounter w = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", inst);
                            w.NextValue();
                            _diskWrite[inst] = w;
                        }
                        catch { }
                        try
                        {
                            // % Disk Time：这块盘有多长时间在忙着（比吞吐量更能看出“盘慢”）
                            PerformanceCounter b = new PerformanceCounter("PhysicalDisk", "% Disk Time", inst);
                            b.NextValue();
                            _diskBusy[inst] = b;
                        }
                        catch { }
                    }
                }
            }
            catch (Exception ex) { AppLog.Warn("disk-instances", ex); }
        }

        private void UpdateDisk(SysInfoSnapshot s)
        {
            try
            {
                foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    if ((d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable) && d.IsReady)
                    {
                        DiskInfo di = new DiskInfo();
                        di.Name = d.Name.TrimEnd('\\');
                        di.TotalBytes = (ulong)d.TotalSize;
                        di.FreeBytes = (ulong)d.AvailableFreeSpace;
                        s.Disks.Add(di);
                    }
                }
            }
            catch (Exception ex) { AppLog.Warn("disk-drives", ex); }

            double rd = 0, wr = 0;
            foreach (KeyValuePair<string, PerformanceCounter> kv in _diskRead)
            {
                double v = 0;
                try { v = kv.Value.NextValue(); } catch { }
                if (v < 0 || v >= 1e12) v = 0;
                rd += v;
                AssignDiskIo(s, kv.Key, v, true);
            }
            foreach (KeyValuePair<string, PerformanceCounter> kv in _diskWrite)
            {
                double v = 0;
                try { v = kv.Value.NextValue(); } catch { }
                if (v < 0 || v >= 1e12) v = 0;
                wr += v;
                AssignDiskIo(s, kv.Key, v, false);
            }
            s.DiskReadBps = rd;
            s.DiskWriteBps = wr;
            s.DiskReadActive = rd > 8192.0;
            s.DiskWriteActive = wr > 8192.0;

            // 活动时间：取所有实例里最忙那块（多盘时“有一块在满负荷”比平均值更有意义）。
            // 该计数器在有队列时可能大于 100，钳到 100；一个实例都建不起来时标记无效，UI 显示 N/A。
            bool anyBusy = false;
            float busiest = 0f;
            foreach (KeyValuePair<string, PerformanceCounter> kv in _diskBusy)
            {
                double v = 0;
                try { v = kv.Value.NextValue(); } catch { }
                if (v < 0 || v > 100) v = (v > 100) ? 100 : 0;
                if (!anyBusy || v > busiest) busiest = (float)v;
                anyBusy = true;
            }
            s.DiskActivePct = busiest;
            s.DiskActiveValid = anyBusy;

            // 每块盘自己的灯：阈值低一点（盘多时分到单盘的量本来就小）
            foreach (DiskInfo di in s.Disks)
            {
                di.ReadActive = di.ReadBps > 2048.0;
                di.WriteActive = di.WriteBps > 2048.0;
            }
        }

        // PhysicalDisk 的实例名可能是 "0 C:"，也可能是 "0 c: d: e:"（一块物理盘切成多个分区 / 盘符）。
        // 把实例里的盘符全取出来，让同一块物理盘的所有盘符一起亮灯；解析不出盘符的（无盘符虚拟盘）
        // 只计入全局合计，不影响底部“读写”行。
        private static void AssignDiskIo(SysInfoSnapshot s, string instance, double bps, bool isRead)
        {
            if (s == null || s.Disks == null || bps <= 0) return;
            List<string> letters = DriveLettersOf(instance);
            if (letters.Count == 0) return;
            foreach (DiskInfo di in s.Disks)
            {
                if (di.Name == null) continue;
                string name = di.Name.TrimEnd('\\');
                bool hit = false;
                foreach (string L in letters)
                {
                    if (string.Equals(name, L, StringComparison.OrdinalIgnoreCase)) { hit = true; break; }
                }
                if (!hit) continue;
                if (isRead) di.ReadBps += bps; else di.WriteBps += bps;
            }
        }

        private static List<string> DriveLettersOf(string instance)
        {
            List<string> res = new List<string>();
            if (String.IsNullOrEmpty(instance)) return res;
            for (int i = 0; i + 1 < instance.Length; i++)
            {
                char c = instance[i];
                if (instance[i + 1] != ':') continue;
                if (!char.IsLetter(c)) continue;
                bool leftOk = (i == 0) || (instance[i - 1] == ' ') || (instance[i - 1] == '_');
                if (!leftOk) continue;
                res.Add(char.ToUpperInvariant(c) + ":");
            }
            return res;
        }

        // ---------------- GPU ----------------

        private void UpdateGpu(SysInfoSnapshot s)
        {
            // 显存当前使用：WDDM 原生计数器（Dedicated Usage / Shared Usage）
            if (_gpuAdapterMemAvailable) QueryGpuAdapterUsage(s);

            // 容量（总量）：后台线程获取后统一填充
            s.GpuDedTotalMB = _gpuDedTotalMB;
            s.GpuSharedTotalMB = _gpuSharedTotalMB;

            // 利用率与温度：NVIDIA 用 nvidia-smi，否则用 GPU Engine 计数器近似
            if (_nvidiaAvailable)
            {
                if (TryNvidiaSmi(s)) return;
            }

            if (_gpuEngineAvailable) s.GpuUsage = GetGpuEngineUsage();
        }

        private static void SyncCounterDict(Dictionary<string, PerformanceCounter> dict,
            string[] instances, string counter)
        {
            List<string> stale = new List<string>();
            foreach (string k in dict.Keys)
            {
                if (Array.IndexOf(instances, k) < 0)
                {
                    try { dict[k].Dispose(); } catch { }
                    stale.Add(k);
                }
            }
            foreach (string k in stale) dict.Remove(k);

            foreach (string inst in instances)
            {
                if (!dict.ContainsKey(inst))
                {
                    try
                    {
                        PerformanceCounter pc = new PerformanceCounter("GPU Adapter Memory", counter, inst);
                        pc.NextValue();
                        dict[inst] = pc;
                    }
                    catch { }
                }
            }
        }

        private void QueryGpuAdapterUsage(SysInfoSnapshot s)
        {
            try
            {
                string[] all = new PerformanceCounterCategory("GPU Adapter Memory").GetInstanceNames();
                if (all.Length == 0) return;

                // 这个分类里既有“适配器级”实例（luid_..._phys_0），也有“进程级”实例（pid_...）。
                // 全部相加会把同一块显存重复计入若干次；这里只用适配器级，并按 luid 分组求和
                // （同一 luid 的多个 phys 段相加），多 GPU 再取最大值——正好对应“最占显存的那块卡”。
                List<string> use = new List<string>();
                foreach (string inst in all)
                    if (inst.IndexOf("pid_", StringComparison.Ordinal) != 0) use.Add(inst);
                if (use.Count == 0) use.AddRange(all);

                SyncCounterDict(_gpuDedUsed, use.ToArray(), "Dedicated Usage");
                SyncCounterDict(_gpuShUsed, use.ToArray(), "Shared Usage");

                ulong du = GroupedUsageBytes(_gpuDedUsed);
                ulong su = GroupedUsageBytes(_gpuShUsed);

                _gpuDedUsedMB = du / (1024UL * 1024UL);
                _gpuSharedUsedMB = su / (1024UL * 1024UL);
                s.GpuDedUsedMB = _gpuDedUsedMB;
                s.GpuSharedUsedMB = _gpuSharedUsedMB;
            }
            catch (Exception ex)
            {
                AppLog.Warn("gpu-adapter-memory", ex);
            }
        }

        /// <summary>按 luid 分组求和后取最大值（每个计数器只取一次 NextValue）。</summary>
        private static ulong GroupedUsageBytes(Dictionary<string, PerformanceCounter> counters)
        {
            double best = 0;
            foreach (var g in counters.GroupBy(kv => ExtractLuid(kv.Key)))
            {
                double sum = 0;
                foreach (KeyValuePair<string, PerformanceCounter> kv in g)
                {
                    try
                    {
                        double v = kv.Value.NextValue();
                        if (v > 0) sum += v;
                    }
                    catch { }
                }
                if (sum > best) best = sum;
            }
            return (ulong)best;
        }

        // ---------------- 显存容量（一次性获取，带缓存） ----------------

        /// <summary>
        /// 显卡指纹：注册表里每块卡的 DeviceDesc 排序拼接。换卡 / 换驱动后字符串会变，
        /// 缓存随之失效；读取只花几毫秒，适合每次启动都算。
        /// </summary>
        private static string BuildGpuKey()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                using (RegistryKey baseKey = Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                {
                    if (baseKey != null)
                    {
                        List<string> descs = new List<string>();
                        foreach (string sub in baseKey.GetSubKeyNames())
                        {
                            if (!Regex.IsMatch(sub, @"^\d{4}$")) continue;
                            using (RegistryKey k = baseKey.OpenSubKey(sub))
                            {
                                if (k == null) continue;
                                // 不同驱动写的位置不一样：微软/AMD 常在 DeviceDesc，
                                // Intel 只在 DriverDesc，一些老驱动只有 AdapterString。
                                // 三个都试，保证“指纹”在换卡/换驱动时一定变。
                                string desc = ReadStringValue(k, "DeviceDesc");
                                if (desc == "") desc = ReadStringValue(k, "DriverDesc");
                                if (desc == "") desc = ReadStringValue(k, "HardwareInformation.AdapterString");
                                if (desc == "") desc = ReadStringValue(k, "MatchingDeviceId");
                                if (desc != "") descs.Add(desc);
                            }
                        }
                        descs.Sort(StringComparer.Ordinal);
                        foreach (string d in descs) sb.Append(d).Append('|');
                    }
                }
                return sb.ToString();
            }
            catch { return ""; }
        }

        private static string ReadStringValue(RegistryKey k, string name)
        {
            try
            {
                object v = k.GetValue(name);
                return (v == null) ? "" : v.ToString().Trim();
            }
            catch { return ""; }
        }

        private void QueryGpuCapacityOnce()
        {
            string key = BuildGpuKey();
            AppLog.Info("gpu-capacity: start, keyLen=" + (key == null ? -1 : key.Length));

            // 0) 命中缓存：直接跳过注册表/WMI/dxdiag 全部流程（启动提速的关键）
            ulong cachedDed, cachedShared;
            if (GpuCapacityCache.TryGet(key, out cachedDed, out cachedShared))
            {
                if (cachedDed > 0) _gpuDedTotalMB = cachedDed;
                if (cachedShared > 0) _gpuSharedTotalMB = cachedShared;
                AppLog.Info("gpu-capacity: cache hit ded=" + cachedDed + "MB shared=" + cachedShared + "MB");
                return;
            }

            try
            {
                // 1) 独显驱动注册表（NVIDIA/AMD 写 qwMemorySize）
                try
                {
                    using (RegistryKey baseKey = Registry.LocalMachine.OpenSubKey(
                        @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                    {
                        if (baseKey != null)
                        {
                            for (int i = 0; i < 8; i++)
                            {
                                using (RegistryKey sub = baseKey.OpenSubKey(i.ToString("D4")))
                                {
                                    if (sub == null) continue;
                                    object v = sub.GetValue("HardwareInformation.qwMemorySize");
                                    if (v != null)
                                    {
                                        ulong sz = Convert.ToUInt64(v);
                                        if (sz > 1048576 && sz < (1UL << 41))
                                            _gpuDedTotalMB = Math.Max(_gpuDedTotalMB, sz / 1048576UL);
                                    }
                                }
                            }
                        }
                    }
                }
                catch (Exception ex) { AppLog.Warn("gpu-capacity-registry", ex); }

                // 2) WMI AdapterRAM（核显固定配额等，立即生效）
                if (_gpuDedTotalMB == 0)
                {
                    try
                    {
                        using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                            "SELECT AdapterRAM FROM Win32_VideoController"))
                        {
                            foreach (ManagementObject o in searcher.Get())
                            {
                                try
                                {
                                    object v = o["AdapterRAM"];
                                    if (v != null)
                                    {
                                        ulong ram = Convert.ToUInt64(v);
                                        if (ram > 1048576 && ram < (1UL << 40))
                                            _gpuDedTotalMB = Math.Max(_gpuDedTotalMB, ram / 1048576UL);
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                    catch (Exception ex) { AppLog.Warn("gpu-capacity-wmi", ex); }
                }

                // 3) 共享总量兜底：物理内存的一半（核显典型共享上限，是估算值）
                bool sharedEstimated = false;
                if (_gpuSharedTotalMB == 0)
                {
                    NativeMethods.MEMORYSTATUSEX m = new NativeMethods.MEMORYSTATUSEX();
                    m.dwLength = (uint)Marshal.SizeOf(typeof(NativeMethods.MEMORYSTATUSEX));
                    if (NativeMethods.GlobalMemoryStatusEx(ref m))
                    {
                        _gpuSharedTotalMB = (m.ullTotalPhys / (1024UL * 1024UL)) / 2UL;
                        sharedEstimated = true;
                    }
                }

                // 4) dxdiag 精确解析（专用/共享总量，权威值）—— 只有前面没拿到准确值时才跑，
                //    它是独立进程且最长等 30s，绝不能每次启动都执行。
                if (_gpuDedTotalMB == 0 || sharedEstimated)
                {
                    ulong ded = 0, shd = 0;
                    if (TryDxdiag(out ded, out shd))
                    {
                        // dxdiag 报的“专用显存”往往比注册表 qwMemorySize 小一点（不含驱动保留段），
                        // 直接覆盖会把 32760 MB 的卡显示成 32367 MB，而且这个偏小值会被写进缓存长期生效。
                        // 因此只在 dxdiag 的值更大时才采用。
                        if (ded > _gpuDedTotalMB) _gpuDedTotalMB = ded;
                        if (shd > 0) _gpuSharedTotalMB = shd;
                    }
                }

                // 5) 写回缓存，下一次启动直接秒过
                GpuCapacityCache.Store(key, _gpuDedTotalMB, _gpuSharedTotalMB);
                AppLog.Info("gpu-capacity: done ded=" + _gpuDedTotalMB + "MB shared=" + _gpuSharedTotalMB + "MB");
            }
            catch (Exception ex)
            {
                AppLog.Warn("gpu-capacity", ex);
            }
        }

        /// <summary>跑一次 dxdiag 拿专用/共享显存（慢，单独进程，失败返回 false）。</summary>
        private static bool TryDxdiag(out ulong ded, out ulong shd)
        {
            ded = 0;
            shd = 0;
            string dxPath = Path.Combine(Path.GetTempPath(), "sysinfodash_dxdiag.txt");
            try
            {
                try { File.Delete(dxPath); } catch { }

                Process p = new Process();
                p.StartInfo.FileName = "dxdiag.exe";
                p.StartInfo.Arguments = "/t \"" + dxPath + "\"";
                p.StartInfo.CreateNoWindow = true;
                p.StartInfo.UseShellExecute = false;
                p.Start();
                if (!p.WaitForExit(20000)) { try { p.Kill(); } catch { } }

                if (!File.Exists(dxPath)) return false;

                string text = File.ReadAllText(dxPath);
                ded = ParseMemoryLine(text, new string[] { "Dedicated Memory", "专用内存" });
                shd = ParseMemoryLine(text, new string[] { "Shared Memory", "共享内存" });
                try { File.Delete(dxPath); } catch { }
                return ded > 0 || shd > 0;
            }
            catch (Exception ex)
            {
                AppLog.Warn("gpu-capacity-dxdiag", ex);
                return false;
            }
        }

        private static ulong ParseMemoryLine(string text, string[] keys)
        {
            try
            {
                ulong best = 0;
                foreach (string key in keys)
                {
                    Regex rx = new Regex(key + @"\s*[:：]?\s*([\d.]+)\s*(MB|GB)",
                        RegexOptions.IgnoreCase | RegexOptions.Multiline);
                    foreach (Match m in rx.Matches(text))
                    {
                        double v = 0;
                        double.TryParse(m.Groups[1].Value, out v);
                        ulong mb = (ulong)v;
                        if (m.Groups[2].Value.ToUpperInvariant() == "GB") mb = (ulong)(v * 1024.0);
                        if (mb > best) best = mb;
                    }
                }
                return best;
            }
            catch { return 0; }
        }

        private bool TryNvidiaSmi(SysInfoSnapshot s)
        {
            try
            {
                Process p = new Process();
                p.StartInfo.FileName = "nvidia-smi.exe";
                // 一次调用把利用率/显存/温度/功耗/频率/风扇都取回来（多调用一次就多 30~60ms）
                p.StartInfo.Arguments =
                    "--query-gpu=utilization.gpu,memory.used,memory.total,temperature.gpu,power.draw,power.limit,clocks.current.graphics,fan.speed --format=csv,noheader,nounits";
                p.StartInfo.CreateNoWindow = true;
                p.StartInfo.UseShellExecute = false;
                p.StartInfo.RedirectStandardOutput = true;
                p.Start();

                string output = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } }

                string[] lines = output.Split(new char[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length == 0) return false;

                float usage = 0, memUsed = 0, memTotal = 0, temp = 0;
                float power = 0, powerLimit = 0, clock = 0, fan = 0;
                bool ok = false;
                bool hasFan = false;
                foreach (string line in lines)
                {
                    string[] parts = line.Split(',');
                    if (parts.Length < 4) continue;
                    float u, mu, mt, t;
                    if (!float.TryParse(parts[0].Trim(), out u)) continue;
                    if (!float.TryParse(parts[1].Trim(), out mu)) continue;
                    if (!float.TryParse(parts[2].Trim(), out mt)) continue;
                    if (!float.TryParse(parts[3].Trim(), out t)) continue;
                    if (u > usage) usage = u;
                    if (t > temp) temp = t;
                    memUsed += mu;
                    memTotal += mt;

                    // 后面几列在老驱动上可能是 [N/A]，解析失败就跳过，不影响主数据
                    float x;
                    if (parts.Length > 4 && float.TryParse(parts[4].Trim(), out x) && x > 0 && x > power) power = x;
                    if (parts.Length > 5 && float.TryParse(parts[5].Trim(), out x) && x > 0 && x > powerLimit) powerLimit = x;
                    if (parts.Length > 6 && float.TryParse(parts[6].Trim(), out x) && x > 0 && x > clock) clock = x;
                    // 风扇：0 是合法值（待机零转速模式），只有解析失败（[N/A]）才算没有
                    if (parts.Length > 7 && float.TryParse(parts[7].Trim(), out x) && x >= 0 && x <= 100)
                    { fan = x; hasFan = true; }
                    ok = true;
                }
                if (!ok) return false;

                s.GpuUsage = usage;
                s.GpuDedUsedMB = (ulong)memUsed;
                s.GpuDedTotalMB = (ulong)memTotal;
                _gpuDedUsedMB = s.GpuDedUsedMB;   // 同步缓存，供每秒快照填充
                s.GpuTemp = temp;
                s.GpuPowerW = (power > 0f) ? (float?)power : null;
                s.GpuPowerLimitW = powerLimit;
                s.GpuClockMhz = (clock > 0f) ? (float?)clock : null;
                s.GpuFanPct = hasFan ? (float?)fan : null;
                return true;
            }
            catch { return false; }
        }

        private static string ExtractLuid(string instance)
        {
            int i = instance.IndexOf("luid_", StringComparison.Ordinal);
            if (i < 0) return "";
            int j = instance.IndexOf('_', i + 5);
            return j < 0 ? instance.Substring(i) : instance.Substring(i, j - i);
        }

        private float? GetGpuEngineUsage()
        {
            try
            {
                string[] all = new PerformanceCounterCategory("GPU Engine").GetInstanceNames();

                // 只订阅“适配器级”实例（不带 pid_ 前缀、按 luid 分组）。
                // pid_* 是“每个进程 × 每个引擎”一条，动辄上百条，建 Counter 和 NextValue
                // 的开销全花在最终不会用到的数据上。这里先筛出真正需要的实例再建。
                HashSet<string> wanted = new HashSet<string>();
                foreach (string inst in all)
                {
                    if (inst.IndexOf("pid_", StringComparison.Ordinal) == 0) continue;
                    if (inst.IndexOf("luid_", StringComparison.Ordinal) < 0) continue;
                    wanted.Add(inst);
                }

                List<string> stale = new List<string>();
                foreach (string k in _gpuEng.Keys)
                {
                    if (!wanted.Contains(k))
                    {
                        try { _gpuEng[k].Dispose(); } catch { }
                        stale.Add(k);
                    }
                }
                foreach (string k in stale) _gpuEng.Remove(k);

                foreach (string inst in wanted)
                {
                    if (_gpuEng.ContainsKey(inst)) continue;
                    try
                    {
                        PerformanceCounter pc = new PerformanceCounter("GPU Engine", "Utilization Percentage", inst);
                        pc.NextValue();
                        _gpuEng[inst] = pc;
                    }
                    catch (Exception ex) { AppLog.Warn("gpu-engine-counter", ex); }
                }

                // 按 luid 分组，每组取引擎利用率最大值，多 GPU 再取最大值，作为 GPU 整体利用率近似。
                IEnumerable<string> use = wanted;
                var groups = use.GroupBy(n => ExtractLuid(n));

                double best = 0;
                foreach (var g in groups)
                {
                    double groupMax = 0;
                    foreach (string inst in g)
                    {
                        PerformanceCounter pc;
                        if (_gpuEng.TryGetValue(inst, out pc))
                        {
                            try { double v = pc.NextValue(); if (v > groupMax) groupMax = v; } catch { }
                        }
                    }
                    if (groupMax > best) best = groupMax;
                }

                if (best < 0) best = 0;
                if (best > 100) best = 100;
                return (float)best;
            }
            catch (Exception ex)
            {
                AppLog.Warn("gpu-engine", ex);
                return null;
            }
        }

        // ---------------- CPU 温度 ----------------


        private void UpdateTemp(SysInfoSnapshot s)
        {
            // 直接通过 LibreHardwareMonitor 的库读 MSR / EC（需管理员权限），拿到 CPU 封装/核心真实温度；
            // 拿不到时宁可留空，也不显示 ACPI 热区的固件僵值（多数主板上该值恒定，不随负载变化）。
            float libCpu = 0f;
            float libGpu = 0f;
            float libFan = 0f;
            ReadHardwareTemps(out libCpu, out libGpu, out libFan);

            if (libCpu > 0f) s.CpuTemp = libCpu;
            else s.CpuTemp = null;

            if (libFan > 0f) s.CpuFanRpm = libFan;
            else s.CpuFanRpm = null;

            // 非 NVIDIA 显卡（AMD/Intel）没有 nvidia-smi 数据来源，由传感器库补上
            if (libGpu > 0f && !s.GpuTemp.HasValue) s.GpuTemp = libGpu;
        }

        // ---------------- 真实硬件传感器（LibreHardwareMonitor 库） ----------------

        private static object _hardware;
        private static Type _computerType;
        private static bool _hardwareOpened;
        private static bool _hardwareFailed;

        private const string SensorLibName = "LibreHardwareMonitorLib.dll";

        /// <summary>传感器库是否随程序放在同目录（缺失时程序照常运行，温度显示 N/A）。</summary>
        public static bool SensorLibraryPresent()
        {
            try
            {
                return File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, SensorLibName));
            }
            catch { return false; }
        }

        /// <summary>
        /// 首次调用时用反射加载传感器库并打开后端（加载内核驱动读 MSR/EC）；失败后不再重试。
        /// 用反射而不是编译期引用，是为了让缺失库文件时程序仍能正常启动。
        /// </summary>
        private static bool EnsureHardware()
        {
            if (_hardwareOpened) return true;
            if (_hardwareFailed) return false;
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, SensorLibName);
                if (!File.Exists(path)) { _hardwareFailed = true; return false; }

                Type t = Assembly.LoadFrom(path).GetType("LibreHardwareMonitor.Hardware.Computer", true);
                object c = Activator.CreateInstance(t);
                SetBoolProperty(t, c, "IsCpuEnabled", true);
                SetBoolProperty(t, c, "IsGpuEnabled", true);
                SetBoolProperty(t, c, "IsMotherboardEnabled", true);
                MethodInfo open = t.GetMethod("Open", Type.EmptyTypes);
                if (open == null) { _hardwareFailed = true; return false; }
                open.Invoke(c, null);

                _hardware = c;
                _computerType = t;
                _hardwareOpened = true;
                return true;
            }
            catch (Exception ex)
            {
                _hardwareFailed = true;
                AppLog.Warn("sensor-open", ex);   // 打不开驱动时留证据，便于判断“温度为什么是 N/A”
                return false;
            }
        }

        private static void SetBoolProperty(Type t, object o, string name, bool value)
        {
            try
            {
                PropertyInfo p = t.GetProperty(name);
                if (p != null && p.CanWrite) p.SetValue(o, value, null);
            }
            catch { }
        }

        private static void InvokeNoArg(object o, string method)
        {
            try
            {
                MethodInfo m = o.GetType().GetMethod(method, Type.EmptyTypes);
                if (m != null) m.Invoke(o, null);
            }
            catch { }
        }

        private static IEnumerable GetList(object o, string property)
        {
            try
            {
                PropertyInfo p = o.GetType().GetProperty(property);
                if (p == null) return null;
                object v = p.GetValue(o, null);
                return v as IEnumerable;
            }
            catch { return null; }
        }

        private static string GetText(object o, string property)
        {
            try
            {
                PropertyInfo p = o.GetType().GetProperty(property);
                if (p == null) return "";
                object v = p.GetValue(o, null);
                return v == null ? "" : v.ToString();
            }
            catch { return ""; }
        }

        private static float GetNumber(object o)
        {
            try
            {
                PropertyInfo p = o.GetType().GetProperty("Value");
                if (p == null) return 0f;
                object v = p.GetValue(o, null);
                if (v == null) return 0f;
                return Convert.ToSingle(v);
            }
            catch { return 0f; }
        }

        private static void RefreshHardware()
        {
            if (!EnsureHardware()) return;
            try
            {
                IEnumerable hws = GetList(_hardware, "Hardware");
                if (hws == null) return;
                foreach (object h in hws)
                {
                    InvokeNoArg(h, "Update");
                    IEnumerable subs = GetList(h, "SubHardware");
                    if (subs == null) continue;
                    foreach (object sub in subs) InvokeNoArg(sub, "Update");
                }
            }
            catch { }
        }

        /// <summary>
        /// 取真实温度：CPU 优先 CPU Package（Intel/AMD 封装温度），其次 Core Max / Core Average，
        /// 最后用主板 Super I/O 报的 CPU Core（插座附近）；GPU 取 GPU Core。
        /// </summary>
        private static void ReadHardwareTemps(out float cpu, out float gpu, out float cpuFan)
        {
            cpu = 0f;
            gpu = 0f;
            cpuFan = 0f;
            if (!EnsureHardware()) return;
            RefreshHardware();

            float package = 0f;
            float coreMax = 0f;
            float coreAvg = 0f;
            float anyCore = 0f;
            float socket = 0f;
            float gpuCore = 0f;
            float fanCpu = 0f;    // 名字里带 CPU 的风扇（主板 Super I/O 报的，最准）

            IEnumerable hws = GetList(_hardware, "Hardware");
            if (hws == null) return;

            foreach (object h in hws)
            {
                string kind = GetText(h, "HardwareType");

                if (kind == "Cpu")
                {
                    IEnumerable sensors = GetList(h, "Sensors");
                    if (sensors != null)
                    {
                        foreach (object s in sensors)
                        {
                            if (GetText(s, "SensorType") != "Temperature") continue;
                            float v = GetNumber(s);
                            if (v <= 0f || v >= 150f) continue;
                            string n = GetText(s, "Name");
                            if (n == "CPU Package" || n == "CPU (Tctl/Tdie)" || n == "Core (Tctl/Tdie)")
                            {
                                if (v > package) package = v;
                            }
                            else if (n == "Core Max") { if (v > coreMax) coreMax = v; }
                            else if (n == "Core Average") { if (v > coreAvg) coreAvg = v; }
                            if (v > anyCore) anyCore = v;
                        }
                    }
                }
                else if (kind == "GpuNvidia" || kind == "GpuAmd" || kind == "GpuIntel")
                {
                    IEnumerable sensors = GetList(h, "Sensors");
                    if (sensors != null)
                    {
                        foreach (object s in sensors)
                        {
                            if (GetText(s, "SensorType") != "Temperature") continue;
                            if (GetText(s, "Name") != "GPU Core") continue;
                            float v = GetNumber(s);
                            if (v > 0f && v < 150f && v > gpuCore) gpuCore = v;
                        }
                    }
                }

                // 风扇转速：主板 Super I/O（Nuvoton / ITE 等）报的“CPU Fan”最准。
                // 机箱风扇的名字不带 CPU，不取（避免把机箱风扇当成 CPU 风扇报出去）。
                if (kind == "Cpu" || kind == "Motherboard")
                {
                    IEnumerable fans = GetList(h, "Sensors");
                    if (fans != null)
                    {
                        foreach (object s in fans)
                        {
                            if (GetText(s, "SensorType") != "Fan") continue;
                            float v = GetNumber(s);
                            if (v <= 0f || v > 12000f) continue;
                            string n = GetText(s, "Name");
                            if (n.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) < 0) continue;
                            if (v > fanCpu) fanCpu = v;
                        }
                    }
                }

                // CPU 本体读不到时才用主板 Super I/O（Nuvoton 等）报的 CPU Core
                if (package <= 0f && coreMax <= 0f && anyCore <= 0f)
                {
                    IEnumerable subs = GetList(h, "SubHardware");
                    if (subs == null) continue;
                    foreach (object sub in subs)
                    {
                        IEnumerable sensors = GetList(sub, "Sensors");
                        if (sensors == null) continue;
                        foreach (object s in sensors)
                        {
                            if (GetText(s, "SensorType") != "Temperature") continue;
                            if (GetText(s, "Name") != "CPU Core") continue;
                            float v = GetNumber(s);
                            if (v > 0f && v < 150f && v > socket) socket = v;
                        }
                    }
                }
            }

            if (package > 0f) cpu = package;
            else if (coreMax > 0f) cpu = coreMax;
            else if (coreAvg > 0f) cpu = coreAvg;
            else if (anyCore > 0f) cpu = anyCore;
            else if (socket > 0f) cpu = socket;

            if (gpuCore > 0f) gpu = gpuCore;
            if (fanCpu > 0f) cpuFan = fanCpu;
        }

        // ---------------- 资源释放 ----------------

        public void Dispose()
        {
            _stop = true;
            try { if (_worker != null) _worker.Join(2000); } catch { }

            try { if (_hardware != null) InvokeNoArg(_hardware, "Close"); } catch { }

            SafeDispose(_cpuPerf);
            SafeDispose(_cpuFreqPct);
            foreach (KeyValuePair<string, PerformanceCounter> kv in _diskRead) SafeDispose(kv.Value);
            foreach (KeyValuePair<string, PerformanceCounter> kv in _diskWrite) SafeDispose(kv.Value);
            foreach (KeyValuePair<string, PerformanceCounter> kv in _diskBusy) SafeDispose(kv.Value);
            foreach (KeyValuePair<string, PerformanceCounter> kv in _gpuEng) SafeDispose(kv.Value);
            foreach (KeyValuePair<string, PerformanceCounter> kv in _gpuDedUsed) SafeDispose(kv.Value);
            foreach (KeyValuePair<string, PerformanceCounter> kv in _gpuShUsed) SafeDispose(kv.Value);
        }

        private static void SafeDispose(IDisposable obj)
        {
            try { if (obj != null) obj.Dispose(); } catch { }
        }
    }
}
