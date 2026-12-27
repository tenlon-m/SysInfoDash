# SysInfoDash — 轻量实时系统信息桌面小窗

**当前版本：v1.2.0**

Windows 桌面悬浮窗系统监控工具（C# WinForms，主程序单文件 exe；温度传感器使用同目录的 LibreHardwareMonitor 运行库）。窗口仅约 268px 宽（字号 8 时 238px），常驻内存约 120MB（工作集，其中绝大部分是 .NET / WinForms 运行库与性能计数器），**从进程启动到窗口出现约 0.04~0.10 秒**，可吸附到屏幕边缘、可贴边隐藏成把手、可置顶 / 半透明 / 鼠标穿透，是理想的“桌面挂件”。

## 功能一览

- **CPU**：利用率、当前频率、温度（经内置 LibreHardwareMonitor 库直读 MSR/EC，真实封装温度；需管理员权限，读不到时显示 `N/A`）
- **内存**：使用量 / 总量
- **提交内存**：已提交 / 提交上限（物理内存 + 页面文件，与任务管理器「已提交」同口径；接近上限时程序才会开始失败）
- **系统运行时长**：本次开机以来的时长（`GetTickCount64`，判断“多久没重启 / 疑似内存泄漏”用）
- **GPU / 显存**：GPU 利用率（核显与独显均支持）；专用显存与共享显存（当前 / 总量）
- **GPU 功耗 / 频率 / 风扇**：`功耗 11W/320W 2.7G`（功耗 + 功耗上限 + 当前核心频率），风扇百分比来自 `nvidia-smi`
- **风扇转速**：CPU 风扇（主板 Super I/O 报的 RPM，名字含 `CPU` 才采用）与 GPU 风扇（百分比）合并一行
- **网络**：实时上传 / 下载速率，支持 `Mbps / MBps / GBps` 单位，条状图随流量实时伸缩（低速自动切换 `Kb/s` 显示）
- **累计流量**：本次开机以来的接收 / 发送总量（`↓411MB ↑15.0GB`）
- **磁盘**：每块固定磁盘一条「已用 / 总量」条形图 + **该盘自己的读写灯**（灯亮=这块盘正在读写），底部另有一行**全部磁盘合计**的读写指示灯与实时速率
- **磁盘活动时间**：最忙那块盘的 `% Disk Time`（满了会到 100%，比吞吐量更能看出“盘是不是卡住了”）
- **电池**：电量 + 充电 / 放电状态 + 剩余时间（**台式机自动隐藏这一行**）
- **显示模式**：每个项目可独立切换「数字 / 条形 / 数字+条形」
- **显示项目开关**：右键菜单勾选显示项，窗口自动伸缩高度
- **主题**：深色 / 浅色
- **贴边吸附 + 把手**：拖到屏幕边缘吸附成细把手；把手上可显示你指定的**最多 2 个指标**（CPU / 内存 / GPU / 显存 / 下载 / 上传）的动态条，从中间向两端延伸（每项一条独立底轨，数值低也看得见）
- **置顶显示**：可开关窗口是否总在最前
- **透明度**：`100% / 80% / 60% / 40% / 20%` 五档
- **鼠标穿透**：开启后窗口照常显示，但点击穿透到下层窗口（桌面挂件模式）
- **字号**：`6 ~ 12` 七档，窗口整体随字号缩放
- **托盘**：关闭窗口仅最小化到托盘；托盘图标右键可恢复 / 退出；**悬浮托盘图标显示实时系统信息摘要**
- **大模型占用清理（显存 / 内存）**：右键菜单「大模型占用清理（显存 / 内存）」打开清理窗口，**模型页在第一页**（这个功能的主用途就是“不用大模型时把权重卸掉，别白占显存 / 内存”）。
  - 单列表 8 列：模型 / 参数 / 量化 / **显存 MB** / **内存 MB** / 合计 MB / 位置（`全部在显存` / `显存+内存` / `纯内存`）/ 到期（`11:01 自动释放` / `常驻不释放` / `到期未知` / `即将释放`）。
  - 顶部「显示：全部模型 / 只看占显存的 / 只看占内存的」只重绘列表、**不重新扫描服务**。
  - 底部实时汇总：`显存中 N 个 X MB · 内存中 M 个 Y MB · 共 K 个模型 Z MB`（始终按全部已加载模型统计，不受筛选影响）。
  - 按钮：`刷新` / `卸载选中` / `全部卸载`；卸载前二次确认会写明“占显存 n 个（约 X MB）、占内存 m 个（约 Y MB）”，卸载后报告“当前剩余：显存中 … / 内存中 …”。
  - 卸载通过 `POST /api/generate {keep_alive:0}` 让 ollama 自己释放权重，**不结束 ollama / llama-server 进程**，下次提问自动重载（首次响应慢几秒）。
- **僵尸进程清理**：右键菜单「清理僵尸进程」直接打开同一窗口的进程页。
  - **「用途」列**：直接写明这个程序是干什么的（约 150 条常见进程词典，命中不到按名字特征归类），不用再对着 exe 名字瞎猜。
  - **「能不能清理」列**：直接给结论——`可清理`（无响应）/ `可清理需确认`（占显存或内存多且空转）/ `不用清理`（已挂起、正常使用）/ `不可清理`（系统进程、模型服务，并写明原因）。
  - 「类型」列（`显存` / `内存` / `显存+内存`），顶部「只看：全部类型 / 有显存占用 / 仅内存占用」按类型过滤；按「无响应 / 显存占用高 / 高内存空转」列出候选并说明扫描总数；默认只勾选真正无响应的进程，其余需人工判断；可勾「显示全部进程」查看全部（含系统进程，不可结束）；切换勾选与过滤**不重新扫描**。结束前二次确认，永不自动清理。
  - ollama / llama-server / LM Studio 等模型服务进程统一标为「本地模型服务（去模型页卸载，勿结束）」且不可结束。
- **开机自启**：以管理员权限登记为「登录时 + 最高权限」计划任务 `SysInfoDash-AutoStart`（开机不弹 UAC）；可选「开机启动后隐藏到托盘」
- **管理员权限**：启动时自动以管理员身份重启自身；UAC 取消即不启动（读 CPU 温度必须有内核驱动权限）
- 单实例运行（再次启动会唤醒已有窗口）、诊断日志 `%APPDATA%\SysInfoDash\diagnose.log`、全局异常日志 `error.log`

## 下载

- 最新可执行文件（单文件 `SysInfoDash.exe`，免安装，直接双击运行）：👉 [GitHub Releases](https://github.com/tenlon-m/SysInfoDash/releases/latest)
- 源码：本仓库 `src/` 目录，编译方法见下方「构建」。

## 文件说明

| 文件 | 说明 |
|---|---|
| `SysInfoDash.exe` | 最终可执行文件（由 `build.ps1` 编译生成，建议从 Releases 下载） |
| `build.ps1` | 一键编译脚本 |
| `src\Program.cs` | 入口：单实例互斥与「唤醒已有窗口」、DPI 感知、启动打点、全局异常处理 |
| `src\MainForm.cs` | 主窗口：自绘面板、贴边 / 把手、托盘、右键菜单（懒加载）、主题、置顶 / 透明 / 穿透 |
| `src\SysInfo.cs` | 后台采集线程：CPU / 内存 / GPU / 显存 / 网络 / 磁盘全部指标，温度经内置 LibreHardwareMonitor 库读取 |
| `src\Dock.cs` | 贴边状态机 `DockController`：吸附 / 展开 / 收起 / 拖动后判定 / 重启恢复 |
| `src\HandleRenderer.cs` | 贴边把手绘制与指标取值（`DockMetrics`）+ 把手悬浮提示文字 |
| `src\SysFormat.cs` | 数值格式化（网速自适应 `B/K/M/G`、内存 / 显存「已用 / 总量」） |
| `src\GraphicsUtil.cs` | 圆角矩形等绘制工具 |
| `src\Config.cs` | 配置持久化（JSON，写入 `%APPDATA%\SysInfoDash\config.json`，原子写） |
| `src\JsonMini.cs` | 极简 JSON 读写（替掉 `System.Web.Extensions`，省一个程序集加载与反射开销） |
| `src\OllamaClient.cs` | 极简 ollama 客户端：`/api/ps` 列出已加载模型、`/api/generate {keep_alive:0}` 卸载模型（不结束进程）；解析 `OLLAMA_HOST`（`0.0.0.0` / `[::]` / 空 / `localhost` 规范为 `127.0.0.1`，缺端口补 11434），连不上再回退 `127.0.0.1:11434` 试一次 |
| `src\Version.cs` | 版本号（`1.1.0`），同时写入 exe 文件属性 |
| `src\AppLog.cs` | 诊断日志（`%APPDATA%\SysInfoDash\diagnose.log`，同标签 60 秒限流，>512KB 轮转） |
| `src\GpuCapacityCache.cs` | 显存容量缓存（按显卡指纹失效，避免每次启动跑 dxdiag） |
| `src\NativeMethods.cs` | P/Invoke（DPI、内存、窗口消息等） |
| `*.dll`（根目录） | LibreHardwareMonitor 库与其依赖，运行必需，随 exe 一起分发 |
| `app.manifest` | dpiAware / PerMonitorV2 清单（编译时嵌入 exe） |
| `icon.ico` | 程序图标 |
| `tools\` | 构建依赖与自检工具：`LibreHardwareMonitor\`（传感器库来源）、`make-icon.ps1`（重新生成 `icon.ico`）、`preview\`（离屏渲染回归）、`cfgtest\`（配置读写自检）、`zombie\`（进程页回归）、`modeltest\`（大模型清理页回归）、`cpuprobe\`（CPU 采样回归） |

## 构建

环境要求：Windows 自带的 .NET Framework 4.x（含 C# 编译器 `csc.exe`），**无需安装 SDK**；温度传感器需要 `tools\LibreHardwareMonitor\` 下的库文件（仓库内已随附）。

```powershell
# 1. 若 SysInfoDash 正在运行，先退出
Stop-Process -Name SysInfoDash -Force

# 2. 一键编译（输出 SysInfoDash.exe，约 134KB）
& "D:\MyApp\sysinfo\build.ps1"
```

编译引用的全部程序集（System / System.Windows.Forms / System.Management 等）均为系统自带，exe 可直接拷到其他 Windows 10 / 11 机器运行。注意：源码语法上限是 **C# 5**（系统自带 csc 不支持 `?.`、`$""`、表达式体等），新增代码请按老语法写。

## 使用

- **拖动**：按住窗口任意位置拖动；拖近屏幕边缘（≤14px）自动吸附成把手
- **吸附后显隐**：鼠标移开 → 把手收回；**悬停把手 0.4 秒** → 展开完整面板（并弹出实时数值气泡）；移出 → 再次收回
- **右键菜单**（窗口或托盘图标）：
  - 显示项目 / 各项目「数字 / 条形 / 数字+条形」
  - 单位：`Mbps / MBps / GBps`
  - 主题：深色 / 浅色
  - 字号：极小(6) ~ 超大(12)
  - **把手显示**：勾选最多 2 个指标（CPU / 内存 / GPU / 显存 / 下载 / 上传），显示在贴边把手上（勾第 3 个会被拒绝并提示）
  - 置顶显示、鼠标穿透、透明度（100% ~ 20%）
  - 开机自启、开机启动后隐藏到托盘
  - 解除贴边、恢复窗口、退出
- **鼠标穿透**：开启后窗口不再接收鼠标事件，移动 / 操作窗口请改用**托盘图标右键菜单**关闭穿透
- **关闭按钮**：窗口「×」仅最小化到托盘；托盘「退出」才真正结束进程

## 配置

配置文件：`%APPDATA%\SysInfoDash\config.json`（首次运行时自动创建，写入采用「临时文件 + 替换」的原子写法）。字段说明：

```json
{
  "Theme": "dark",            // dark | light
  "Unit": "MBps",             // Mbps | MBps | GBps
  "AutoStart": false,         // 开机自启
  "StartHidden": false,       // 开机启动后是否直接隐藏到托盘
  "TopMost": true,            // 是否置顶显示
  "Opacity": 1.0,             // 不透明度 0.2~1.0
  "ClickThrough": false,      // 鼠标穿透（桌面挂件模式）
  "FontSize": 9,              // 字号 6~12
  "DockMetrics": ["cpu", "netdown"],  // 贴边把手显示的指标（最多 2 个）
  "DockEdgeName": "none",     // 贴边位置 none | left | right | top | bottom（重启后恢复）
  "DockCollapsed": false,     // 上次退出时是否为“收起成把手”状态（重启后恢复）
  "PosX": -1, "PosY": -1,     // 窗口位置（物理像素，-1 表示居中）
  "Show": { "cpu": true, ... "diskio": true },   // 各项目显示开关
  "Mode": { "cpu": "both", ... }                 // number | bar | both
}
```

## 实现要点

- **DPI 缩放**：进程声明 PerMonitorV2（manifest + 运行时 `SetProcessDpiAwarenessContext` 双重保险），窗口按物理像素布局（`AutoScaleMode.None`）；自绘 Graphics 为 96dpi 逻辑坐标系，绘制前 `ScaleTransform` 映射。字体用 **Pixel 单位**创建，避免高 DPI 下“点值 + 缩放”双重放大；收到 `WM_DPICHANGED` 时重算布局与贴边矩形。
- **显存数据**（兼容核显 / 独显）：当前使用取 WDDM 性能计数器 `GPU Adapter Memory` 的 `Dedicated Usage / Shared Usage`；总量按注册表 `HardwareInformation.qwMemorySize` → WMI `AdapterRAM` → `dxdiag /t` 解析 → 估算逐级降级，**dxdiag 只在它的值更大时才采用**（dxdiag 报的专用显存常比注册表略小，若直接覆盖会把 32760MB 的卡写成 32367MB，并被缓存长期生效），结果按「显卡指纹」缓存到 `gpu-capacity.json`，指纹（`DeviceDesc` / `DriverDesc` / `AdapterString`）变了才重算；GPU 利用率 NVIDIA 用 `nvidia-smi`，其他用 `GPU Engine` 计数器按 luid 分组取最大；GPU 温度仅 NVIDIA 独显有。
- **CPU 温度**：进程内直接调用 LibreHardwareMonitor 库（`Computer` 只开 CPU/GPU/主板），读 MSR/EC 得到真实封装温度，按 `CPU Package` → `Core Max` → `Core Average` → 主板 `CPU Core` 优先级取值；**不使用 WMI ACPI 热区**（多数主板上该值恒定，实测空闲 8% 与满载 80% 完全相同）。读不到时显示 `N/A`，绝不回退假值。需管理员权限。
- **GPU 温度**：NVIDIA 走 `nvidia-smi`；其他显卡由 LHM 的 `GPU Core` 补充。
- **CPU 利用率**：直接调 `GetSystemTimes` 取系统内核/用户/空闲时间，两次采样做差得到利用率（`忙碌 = (kernel + user) - idle`）。**不用性能计数器 `Processor\% Processor Time`**——本机实测该计数器会偶发返回精确的 `0`（真实占用 5%~8% 时也报 0），同时会虚高到 30% 以上；换成内核时间戳差分后，500ms 采样稳定、几乎零开销，也免掉了 PDH 冷启动那 300ms~4.5 秒。采样还没拿到有效间隔时显示 `…` 而不是 `0%`。
- **CPU 频率**：性能计数器 `Processor Information\% of Maximum Frequency`（当前占最高频率的百分比）× 注册表基准频率。
- **网络速率**：`NetworkInterface` 字节差值秒算；条状图按峰值归一化，数字按量级自适应 `B/K/M/G` 前缀。
- **把手实时条**：CPU / 内存 / GPU / 显存直接用百分比；网速按**单块物理网卡的链路利用率**（`字节/秒 × 8 ÷ 网卡速率`，多网卡取最大值，再开方缩放），并排除 Hyper-V / WSL / VPN / 隧道等虚拟网卡——它们的 10Gbps 链路速率与真实流量无关，混入分母会把条压成几个像素、看起来“一直不动”。**每 500ms 采样一次**，UI 发现快照引用变了才重绘（不再按固定节拍硬刷），因此数字与条都跟得上真实变化；把手上两条指标各有一条独立底轨，数值再低也至少留 2px 可见。
- **磁盘读写**：`PhysicalDisk` 计数器判定活动灯 + 字节差值算速率。
- **内存 / 显存怎么区分**：显存按进程取值于 WDDM 计数器 `GPU Process Memory`（实例名形如 `pid_1234_luid_...`，取 `Dedicated Usage + Shared Usage`），内存取 `max(工作集, 提交大小)`；两者都有就标 `显存+内存`，只有显存标 `显存`，否则标 `内存`。注意不能用 `GPU Adapter Memory`——那是按适配器统计的，没有进程实例。
- **模型占用（ollama）**：进程吃内存 ≠ 进程有病。`llama-server` 常驻 3~4GB 是模型权重，杀进程只会让下次问答重新加载、还可能拖垮 ollama 服务；正确做法是调 `POST /api/generate {"model":...,"keep_alive":0}` 让服务端自己卸载权重（实测本机 `qwen3.8:27b` ctx=4096 时 `size = size_vram = 17460237433`，卸载后显存 31459MiB → 689MiB、`llama-server` 退出、`/api/ps` 为空，ollama 本体存活）。`size` 是权重 + KV cache 总量，`size_vram` 是其中落在显存的部分，**两者之差就是仍压在内存里的量**，所以清理窗口按「显存 MB / 内存 MB」分列并分别汇总个数。`expires_at` 年份 ≥ 今年+1 说明 `keep_alive` 被设成了极大值（永不释放），模型页会直接标成「常驻不释放」。
- **鼠标穿透**：`user32.dll` 的 `SetWindowLong` 设置 `WS_EX_TRANSPARENT` 扩展样式。
- **单实例**：命名互斥体 `SysInfoDash_SingleInstance`；再次启动时不弹「已经在运行」，而是向已有窗口发送注册窗口消息（兜底再按进程名找主窗口）把它唤到前台。

## 启动耗时（实测）

同一台机器（i5-1155G7 / 16G / 100% 缩放）连续多次冷启动，按 `diagnose.log` 打点：

| 阶段 | 耗时 |
|---|---|
| 单实例检查 + DPI 声明 | 0~1ms |
| 构造窗口（配置 → 字体 → 菜单 → 托盘） | 43~56ms |
| **进程启动 → 窗口出现在屏幕上** | **约 100ms** |
| 后台采集器就绪（CPU 基线 / 网卡 / 磁盘计数器） | +370~400ms（不挡窗口；其中 CPU 基线已降到 0ms） |
| 显存容量（命中缓存） | +3ms（原来每次启动都跑 dxdiag，最长可等 30 秒） |

另一台机器（i7-13790F / 96G / RTX 4080 SUPER / 100% 单屏）v1.1.0 实测：

| 阶段 | 耗时 |
|---|---|
| 单实例检查（提权重启路径） | **0ms**（v1.0.0 固定 `Thread.Sleep(700)`，占满整段启动时间） |
| 构造窗口 | 32~41ms |
| **进程启动 → 窗口出现** | **43ms**（同机 v1.0.0 为 747ms） |
| 显存容量（缓存失效那一次跑 dxdiag） | +4.6s，后台线程，不挡窗口；命中缓存后 +2ms |

关键改动（这一轮为“启动更快”所做的）：
1. 性能计数器全部挪到窗口显示**之后**的后台线程（`InitCounters`），窗口不再等 PDH 初始化；
2. CPU 利用率不再依赖 `Processor` 计数器，改为 `GetSystemTimes` 差分，采集器初始化里的 `cpuBase` 从 340~4600ms 降到 **0ms**；
3. 右键菜单改为**第一次右键才构建**（20+ 项 + 子菜单约 25ms）；
4. 配置 / 缓存读写换成自带的 `JsonMini`，不再加载 `System.Web.Extensions`（配置加载 42ms → 5ms）；
5. 显存容量按显卡指纹缓存，dxdiag 只在「换卡 / 缓存失效且容量不全」时跑；
6. 单实例冲突改为唤醒已有窗口，不再弹框阻塞；
7. 采集器延迟到 `OnShown` 创建（首帧不等采集）；
8. 提权重启路径不再固定 `Thread.Sleep(700)`，改成每 25ms 轮询抢单实例互斥体（通常 25~50ms 成功，最长等 1.5s 才认定“已有实例在跑”并转为唤醒）。

## 温度传感器后端（内置 LibreHardwareMonitor 库）

Windows 自带 API 拿不到可信的 CPU 核心温度：ACPI 热区（`Win32_PerfFormattedData_Counters_ThermalZoneInformation`）在绝大多数消费级主板上给的是机箱类固定值（本机恒为 30.1°C，CPU 从 8% 压到 80% 都不动）。真实核心温度只能读 MSR / EC，必须走内核驱动。

程序因此**在自己的进程内加载 LibreHardwareMonitor 的库读传感器**，不再需要单独的 LHM 界面进程、也不走 8085 web 接口：

1. 库文件：`build.ps1` 把 `tools\LibreHardwareMonitor\` 下的 dll 复制到 exe 同目录；程序用**反射**在运行时加载 `LibreHardwareMonitorLib.dll`，编译期不引用它
2. 读取方式：`Computer` 只启用 CPU / GPU / 主板三类；CPU 温度按 `CPU Package` → `Core Max` → `Core Average` → 主板 `CPU Core` 优先级取值；GPU 取 `GPU Core`
3. 权限：有库文件时读 MSR/EC 需要管理员权限，程序会自动以管理员身份重新拉起自己；**用户在 UAC 里点取消，程序就不启动**（避免以低权限运行却假装有温度）
4. 缺库时：**程序照常启动（不崩溃、不申请提权），温度显示 `N/A`，并弹提示说明怎么补全**：
   - 下载 [LibreHardwareMonitor v0.9.6](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/releases/download/v0.9.6/LibreHardwareMonitor.zip)
   - 解压后把其中的 `LibreHardwareMonitorLib.dll`、`HidSharp.dll` 等全部 dll 复制到 exe 同目录（提示框里会显示实际的目标路径）
   - 以管理员身份重新启动即可读到真实温度（也可直接从完整版程序目录复制 dll）
5. 开机自启：程序以管理员权限运行时会把自启改登记为「登录时 + 最高权限」的计划任务 `SysInfoDash-AutoStart`，并清掉旧的 `HKCU\Run` 项，这样开机登录时不弹 UAC；关闭自启时会一并删除该任务

分发方式两种：只拷 `SysInfoDash.exe`（可运行、温度 N/A）或连 dll 一起拷（约 4.4MB，有真实温度）。

## 自检工具

- `tools\preview\Preview.exe <exe路径> <输出目录>`：反射加载 `SysInfoDash.exe` → 构造 `MainForm` → 离屏 `DrawToBitmap` 出 `panel.png` / `handle.png` / `docked.png`，并打印快照实时数值、菜单项数量、把手「非背景色像素数」。用于验证绘制与实时数据（不依赖截屏，绕开“窗口被别的置顶窗口挡住”的问题）。
- `tools\cfgtest\CfgTest.exe <exe路径>`：验证 `AppConfig.Load / Save` 读写往返。
- `tools\fantest\FanTest.cs`：一次性排查用（列出主板/显卡暴露的全部 Fan / Temperature 传感器名），编译：`csc /out:FanTest.exe FanTest.cs`，运行需把 `LibreHardwareMonitorLib.dll` 放同目录。用来判断某台机器到底能不能读到“CPU 风扇”。

## 版本变更

### v1.2.1（2026-12-27）

- **风扇拆成两行**：`CPU风扇`（RPM，只认 LibreHardwareMonitor 里名字含 `CPU` 的 Fan 通道）放在 **CPU 组、温度下面**；`GPU风扇`（百分比，来自 `nvidia-smi`）放在 **GPU 组、功耗下面**。之前一行混显 `1250转 35%` 分不清是哪个风扇，`0%` 到底是 CPU 还是 GPU 也看不出来。
- **按硬件类别画分隔线**：CPU / 内存 / GPU / 网络 / 磁盘 / 系统 六组之间各画 1px 半透明横线（可见组数 − 1 条，隐藏某组时自动少画），高度按行数与线数一起算，不会出现半截线或空白。
- **「活动」改名「忙时」**：该行是 `PhysicalDisk\% Disk Time` 取最忙实例，`0%` = 磁盘空闲（不是错误值）；菜单项同步为「磁盘忙时(%)」。
- **把手自愈 + 悬停判定重写**（修“偶尔把手不显示 / 偶尔悬停不出主窗口”）：
  - 尺寸/位置自愈：每 200ms 检查把手宽度、高度是否被系统改成 0 或位置偏离工作区，一旦不符就用 `DockController.Reapply()` 重新摆好（不动状态、不改配置）。
  - 置顶修复：开着“置顶显示”时每 3 秒 `SetWindowPos(HWND_TOPMOST, NOMOVE|NOSIZE|NOACTIVATE)` 把把手重新提到最前，避免被别的置顶窗口压住而看不见。
  - 悬停改成**轮询判定**：不再依赖 `MouseEnter/MouseLeave`（窗口只有 10px 宽，分层窗口重绘、气泡弹出、别的置顶窗口掠过都会丢消息），每 200ms 用 `Cursor.Position` 命中判定（边缘外扩 4px），进入后 0.4 秒展开、离开即收合。
  - 展开计时不放在 WinForms 计时器里单独承担：`StartHover` 改为幂等（重复触发只刷新气泡，不重启计时），到点条件由轮询里的 `TickCount` 差值判定，实测“悬停→展开 268×535、移开→收成 10×120、再悬停→再展开”三轮循环正常。
  - 气泡文字不变就不重弹（避免每 200ms 闪一次），且不再设自动消失时长，悬停期间常显。
- 标签列宽 46→56px，容得下 `CPU风扇 / GPU风扇` 四字标签不压到条形。

### v1.2.0（2026-12-27）

- 新增 7 个监控项（都只用系统自带接口 / 已有依赖，**不新增任何外部程序或库**）：**提交内存**、**系统运行时长**、**磁盘活动时间 %**、**GPU 功耗 / 频率**、**风扇转速**、**累计流量**、**电池**。
- 数据来源与口径：
  - 提交内存 = `MEMORYSTATUSEX.ullTotalPageFile/ullAvailPageFile`（与任务管理器「已提交」一致）。
  - 运行时长 = `GetTickCount64()`（64 位，不会 49.7 天回绕；不含休眠时间）。
  - 磁盘活动 = `PhysicalDisk\% Disk Time` 取**最忙的那个实例**（实测本机持续写盘时 56%~60%，与 `Get-Counter` 一致）；因为无法按盘符区分，所以按实例取最大值。
  - GPU 功耗 / 频率 / 风扇 = 把 `nvidia-smi --query-gpu=...` 的字段从 4 个扩到 8 个（`power.draw,power.limit,clocks.current.graphics,fan.speed`），**一次调用取回**，没有多花时间；老驱动返回 `[N/A]` 时该项自动隐藏。
  - CPU 风扇 = LibreHardwareMonitor 的 `Fan` 传感器里名字含 `CPU` 的通道（RPM）；GPU 风扇是 `nvidia-smi` 的百分比，**两者单位不同，合并显示时写成 `1250转 35%`**。
  - 累计流量 = `NetworkInterface` 的累计字节（物理网卡合计，本次开机以来）。
  - 电池 = `SystemInformation.PowerStatus`（笔记本才有，台式机整行隐藏）。
- 修一个采集顺序坑：功耗 / 风扇的“最近有效值”缓存原本写在按周期采集**之前**，导致缓存永远是空、界面一直 `N/A`；移到采集之后即正常。
- 风扇 0% 视为合法值（显卡待机零转速模式），不再误判成“没有传感器”。
- 以上 7 项都可以在右键「显示项目」「显示方式」里单独开关与切换数字 / 条形。

### v1.1.1（2026-12-27）

- 进程页新增「用途」列与「能不能清理」列：用途按整词开头匹配（`fastgithub` 不会再被误标成 Git），结论分 4 档并注明原因；`可清理候选` 替代原来的“可疑”。
- 磁盘部分修掉“IO 只算到 C 盘”的问题：本机 `PhysicalDisk` 实例名是 `0 c: d: e:`（一块物理盘多个盘符），旧代码只取第一个盘符；现在解析全部盘符，同一物理盘的所有盘符一起亮灯。每块盘行新增自己的读写灯（写入橙、读取绿，阈值 2KB/s），底部「读写」行仍是全部磁盘合计。### v1.1.0（2026-12-27）

- 大模型占用清理页改为**窗口第一页**，列拆成「显存 MB / 内存 MB / 合计 MB / 位置」，底部汇总 `显存中 N 个 X MB · 内存中 M 个 Y MB · 共 K 个模型 Z MB`；新增「全部卸载」与「全部模型 / 只看占显存的 / 只看占内存的」筛选（切换筛选不重扫服务）。
- 右键菜单拆成两项：「大模型占用清理（显存 / 内存）」直接开模型页，「清理僵尸进程」直接开进程页。
- 修复 `OLLAMA_HOST=0.0.0.0`（本机就是这个值）导致清理窗口只显示“连不上”的问题：解析并规范化 host/端口，连不上再回退 `127.0.0.1:11434` 重试一次；`expires_at` 解析改为不变文化解析并支持 `Z` 结尾。
- 修复显存总量被 dxdiag 覆盖成偏小值并被缓存的问题（32760MB 被写成 32367MB）：改为只在 dxdiag 的值更大时采用。
- 修复提权重启路径固定 `Thread.Sleep(700)` 造成的启动等待：改为 25ms 轮询抢互斥体，本机启动从 747ms 降到 43ms。
- 修复模型页空态可能残留“正在查询…”文案的顺序问题；进程页改为切到该页才扫描，不再拖慢窗口首帧。
- 绘制加保护：客户区为 0（最小化 / 离屏绘制）时直接跳过，绘制中任何异常只写 `diagnose.log` 不弹框——历史 `error.log` 里那条 `DrawString 参数无效` 不会再打断使用；DPI 系数异常时回退 1.0。
- 修 `tools\preview\Preview.exe` 输出目录不存在即崩溃、分层窗口截图前需先恢复不透明度的问题。
- 新增 `src\Version.cs`（`1.1.0`，写入 exe 文件属性）、`tools\modeltest\`（模型页回归工具）。

### v1.0.0

- 首个公开版本：CPU / 内存 / GPU / 显存 / 网络 / 磁盘监控、贴边把手、托盘、主题、开机自启、僵尸进程清理、ollama 模型卸载。

## 已知限制

- **有传感器库时必须以管理员身份运行**（读 CPU 温度要靠内核驱动读 MSR/EC），取消 UAC 授权程序直接退出；**没有库文件时不要求提权，只是温度显示 `N/A`**。
- CPU / GPU 温度取决于硬件是否暴露对应传感器；读不到时显示 `N/A`，不会用 ACPI 热区的僵值凑数。
- **CPU 风扇转速**同样取决于主板 Super I/O 是否暴露 `Fan` 通道且名字含 `CPU`：多数台式机主板（例如本机 B760M ARGB PRO 2.5G）根本不报风扇传感器，这时 `CPU风扇` 行显示 `N/A`，`GPU风扇`（`nvidia-smi` 百分比）照常显示；显卡待机零转速时 `0%` 是真实值。
- **GPU 功耗 / 频率 / 风扇**依赖 `nvidia-smi`（即 NVIDIA 显卡）；AMD / Intel 显卡这三项不显示，利用率与显存仍正常。
- **磁盘活动时间 / 每盘读写灯**按 `PhysicalDisk` 实例统计：一块物理盘挂了多个盘符时（本机 `0 c: d: e:`）无法细分到分区，同一块盘的所有盘符会一起亮灯、活动时间也相同。
- **累计流量 / 磁盘读写**都是“本次开机以来”的累计值（网卡计数器随重启清零）。
- Windows 11 若开启了「内核隔离 / 内存完整性」，WinRing0 类驱动可能被系统阻止，届时温度会显示 `N/A`。
- 鼠标穿透下窗口不可直接操作，需经托盘菜单解除。
- 窗口为无边框自绘，无系统圆角 / 阴影（设计如此，保持轻量）。
- 本机为 100% 单屏环境，多显示器 / 高 DPI 切换只能保证代码路径正确（`WM_DPICHANGED` + 逻辑像素布局），未做真机多屏实测。

## 许可

[MIT License](LICENSE) © 2026 tenlon-m


