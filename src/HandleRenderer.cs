using System;
using System.Collections.Generic;
using System.Drawing;

namespace SysInfoDash
{
    /// <summary>贴边把手可显示的指标：口径（比例）、配色、文字描述都集中在这里。</summary>
    internal static class DockMetrics
    {
        public static readonly string[] Candidates = { "cpu", "mem", "gpu", "gpumem", "netdown", "netup" };

        public static string Label(string id)
        {
            switch (id)
            {
                case "cpu": return "CPU 利用率";
                case "mem": return "内存占用";
                case "gpu": return "GPU 利用率";
                case "gpumem": return "GPU 显存";
                case "netdown": return "下载速度";
                case "netup": return "上传速度";
                default: return id;
            }
        }

        public static Color Color(string id, Palette p)
        {
            switch (id)
            {
                case "cpu": return p.Cpu;
                case "mem": return p.Mem;
                case "gpu": return p.Gpu;
                case "gpumem": return p.GpuMem;
                case "netdown": return p.NetDl;
                case "netup": return p.Temp;
                default: return p.Text;
            }
        }

        /// <summary>解析指标当前比例（0~1）。</summary>
        public static double Ratio(string id, SysInfoSnapshot s)
        {
            if (s == null) return 0;
            double r = 0;
            switch (id)
            {
                case "cpu": r = s.CpuValid ? s.CpuUsage / 100.0 : 0; break;
                case "mem": r = (double)s.MemUsedMB / Math.Max(1UL, s.MemTotalMB); break;
                case "gpu": r = s.GpuUsage.HasValue ? s.GpuUsage.Value / 100.0 : 0; break;
                case "gpumem": r = (double)s.GpuDedUsedMB / Math.Max(1UL, s.GpuDedTotalMB); break;

                // 把手网速条：用**对数刻度**把字节/秒映射成比例。
                // 之前按“链路利用率”再开根号，千兆/2.5G 网卡下几 MB/s 只占链路 1%~2%，
                // 开根号后也不到 15%，再把 120px 的把手对半分，实际只有两三像素——
                // 看上去就是“明明在下东西，把手一点不动”。对数刻度让 100KB/s 也能看出在动，
                // 100MB/s 打满；具体数值悬停把手的提示气泡里会给出精确值。
                case "netdown": r = NetScale(s.NetDownBps); break;
                case "netup": r = NetScale(s.NetUpBps); break;
            }
            if (r < 0) r = 0; if (r > 1) r = 1;
            return r;
        }

        // ===== 把手网速条的刻度 =====
        // 64KB/s 当作刻度起点（低于它基本贴底，等于“安静”），100MB/s 打满。
        // 中间这段用 log(1 + x/起点) 压缩：300KB/s 约 21%、1MB/s 约 38%、10MB/s 约 69%、50MB/s 约 93%。
        private const double NetAnchor = 64.0 * 1024.0;
        private const double NetFull = 100.0 * 1024.0 * 1024.0;

        private static double NetScale(double bytesPerSec)
        {
            if (bytesPerSec <= 0) return 0;
            double r = Math.Log(1.0 + bytesPerSec / NetAnchor) / Math.Log(1.0 + NetFull / NetAnchor);
            if (r < 0) r = 0;
            if (r > 1) r = 1;
            return r;
        }

        /// <summary>取配置里有效的把手指标（去重、最多 2 个、保持勾选顺序）。</summary>
        public static List<string> Valid(AppConfig config)
        {
            List<string> res = new List<string>();
            if (config != null && config.DockMetrics != null)
                foreach (string id in config.DockMetrics)
                    if (Array.IndexOf(Candidates, id) >= 0 && !res.Contains(id))
                        res.Add(id);
            while (res.Count > 2) res.RemoveAt(0);
            return res;
        }

        /// <summary>单个指标的实时文字（把手悬停提示用）。</summary>
        public static string Format(string id, SysInfoSnapshot s, string unit)
        {
            if (s == null) return Label(id) + " …";
            switch (id)
            {
                case "cpu": return s.CpuValid ? "CPU " + s.CpuUsage.ToString("0") + "%" : "CPU …";
                case "mem": return "内存 " + SysFormat.MemPair(s.MemUsedMB, s.MemTotalMB);
                case "gpu":
                    return s.GpuUsage.HasValue ? "GPU " + s.GpuUsage.Value.ToString("0") + "%" : "GPU N/A";
                case "gpumem":
                    return s.GpuDedTotalMB > 0
                        ? "显存 " + SysFormat.MemPair(s.GpuDedUsedMB, s.GpuDedTotalMB)
                        : "显存 N/A";
                case "netdown": return "下载 " + SysFormat.Speed(s.NetDownBps, unit);
                case "netup": return "上传 " + SysFormat.Speed(s.NetUpBps, unit);
                default: return Label(id);
            }
        }

        /// <summary>把手悬停提示的整行文字，例如“CPU 12% · 下载 1.2MB/s”。</summary>
        public static string TooltipText(List<string> ids, SysInfoSnapshot s, string unit)
        {
            if (ids == null || ids.Count == 0) return "";
            List<string> parts = new List<string>();
            foreach (string id in ids) parts.Add(Format(id, s, unit));
            return String.Join(" · ", parts.ToArray());
        }
    }

    /// <summary>
    /// 贴边把手的绘制：底色 + 每项一条独立底轨 + 从中心向两端延伸的彩色动态条。
    /// 纯绘制，不依赖窗口状态（调用方负责传入逻辑像素尺寸）。
    /// 形状按贴边方向定：贴着屏幕那一侧是直角，朝屏幕里那一侧是圆角，
    /// 这样把手看起来是“从边缘伸出来的小把手”，不会像一根贴在边框里的细线。
    /// </summary>
    internal static class HandleRenderer
    {
        public static void Draw(Graphics g, int w, int h, DockEdge edge, Palette p,
                                int handleLen, List<string> ids, SysInfoSnapshot s)
        {
            if (w < 1) w = 1;
            if (h < 1) h = 1;

            bool vertical = (edge == DockEdge.Left || edge == DockEdge.Right);

            // 直角边：贴屏幕那一侧
            int squareMask = 0;
            if (edge == DockEdge.Left) squareMask = 1 | 8;      // TL | BL
            else if (edge == DockEdge.Right) squareMask = 2 | 4; // TR | BR
            else if (edge == DockEdge.Top) squareMask = 1 | 2;   // TL | TR
            else squareMask = 8 | 4;                             // BL | BR

            Rectangle tab = vertical
                ? new Rectangle(0, (h - handleLen) / 2, w, handleLen)
                : new Rectangle((w - handleLen) / 2, 0, handleLen, h);

            using (Brush bg = new SolidBrush(p.Bg))
            using (Brush lift = new SolidBrush(Color.FromArgb(38, p.Text)))   // 明显比桌面底亮一档，不然贴在屏幕边缘像一条边框
            using (Pen border = new Pen(Color.FromArgb(135, p.Text)))
            using (TabPath path = new TabPath(tab, 4, squareMask))
            {
                g.FillPath(bg, path.Path);
                g.FillPath(lift, path.Path);
                g.DrawPath(border, path.Path);
            }

            int n = (ids == null) ? 0 : ids.Count;
            if (n == 0) return;   // 采样还没到（s == null）时也要画底轨，避免刚启动那一两秒把手是“空壳”

            int len = vertical ? h : w;       // 把手长度方向尺寸（约 120）
            int thick = vertical ? w : h;     // 把手厚度方向尺寸（约 14）
            int center = len / 2;

            // 每条指标占一段（单指标时整根把手；双指标时上下/左右各一半，中间留 2px 缝）
            int areaStart0 = 2;
            int areaLen0 = (n == 1) ? (len - 4) : (center - 3);
            int areaStart1 = center + 2;
            int areaLen1 = len - center - 4;
            if (areaLen0 < 4 || (n > 1 && areaLen1 < 4)) return;

            // 先画轨道（底衬）：即使数值为 0 也能看出把手在工作，不会像“没显示”
            using (Brush track = new SolidBrush(Color.FromArgb(90, p.Text)))   // 90：数值为 0 时底轨也清楚可见
            {
                if (vertical)
                {
                    GraphicsUtil.FillRoundedRect(g, track, 3, areaStart0, thick - 6, areaLen0, 2);
                    if (n > 1) GraphicsUtil.FillRoundedRect(g, track, 3, areaStart1, thick - 6, areaLen1, 2);
                }
                else
                {
                    GraphicsUtil.FillRoundedRect(g, track, areaStart0, 3, areaLen0, thick - 6, 2);
                    if (n > 1) GraphicsUtil.FillRoundedRect(g, track, areaStart1, 3, areaLen1, thick - 6, 2);
                }
            }

            for (int k = 0; k < n; k++)
            {
                string id = ids[k];
                double r = (s == null) ? 0.0 : DockMetrics.Ratio(id, s);
                Color c = DockMetrics.Color(id, p);

                int segLength = (n == 1 || k == 0) ? areaLen0 : areaLen1;
                int fl = (int)Math.Round(segLength * r);
                if (r > 0 && fl < 4) fl = 4;      // 有活动就至少露出 4px，低速也能看出在动
                if (fl > segLength) fl = segLength;

                using (Brush b = new SolidBrush(c))
                {
                    if (vertical)
                    {
                        if (n == 1)
                        {
                            int half = segLength / 2;
                            int f2 = (int)Math.Round(half * r);
                            if (r > 0 && f2 < 4) f2 = 4;
                            if (f2 > half) f2 = half;
                            GraphicsUtil.FillRoundedRect(g, b, 3, center - f2, thick - 6, f2 * 2, 2);
                        }
                        else if (k == 0)
                            GraphicsUtil.FillRoundedRect(g, b, 3, areaStart0 + segLength - fl, thick - 6, fl, 2);
                        else
                            GraphicsUtil.FillRoundedRect(g, b, 3, areaStart1, thick - 6, fl, 2);
                    }
                    else
                    {
                        if (n == 1)
                        {
                            int half = segLength / 2;
                            int f2 = (int)Math.Round(half * r);
                            if (r > 0 && f2 < 4) f2 = 4;
                            if (f2 > half) f2 = half;
                            GraphicsUtil.FillRoundedRect(g, b, center - f2, 3, f2 * 2, thick - 6, 2);
                        }
                        else if (k == 0)
                            GraphicsUtil.FillRoundedRect(g, b, areaStart0 + segLength - fl, 3, fl, thick - 6, 2);
                        else
                            GraphicsUtil.FillRoundedRect(g, b, areaStart1, 3, fl, thick - 6, 2);
                    }
                }
            }
        }

        /// <summary>矩形路径，四个角可分别选择“直角 / 圆角”（C# 5 下自己拼，避免依赖新 API）。</summary>
        private sealed class TabPath : IDisposable
        {
            public readonly System.Drawing.Drawing2D.GraphicsPath Path = new System.Drawing.Drawing2D.GraphicsPath();

            public TabPath(Rectangle rc, int r, int squareMask)
            {
                int w = Math.Max(1, rc.Width), h = Math.Max(1, rc.Height);
                int l = rc.Left, t = rc.Top;
                int rad = Math.Min(r, Math.Min(w, h) / 2);

                int rTL = ((squareMask & 1) != 0) ? 0 : rad;
                int rTR = ((squareMask & 2) != 0) ? 0 : rad;
                int rBR = ((squareMask & 4) != 0) ? 0 : rad;
                int rBL = ((squareMask & 8) != 0) ? 0 : rad;

                Path.StartFigure();
                Path.AddLine(l + rTL, t, l + w - rTR, t);
                if (rTR > 0) Path.AddArc(l + w - rTR * 2, t, rTR * 2, rTR * 2, 270, 90);
                Path.AddLine(l + w, t + rTR, l + w, t + h - rBR);
                if (rBR > 0) Path.AddArc(l + w - rBR * 2, t + h - rBR * 2, rBR * 2, rBR * 2, 0, 90);
                Path.AddLine(l + w - rBR, t + h, l + rBL, t + h);
                if (rBL > 0) Path.AddArc(l, t + h - rBL * 2, rBL * 2, rBL * 2, 90, 90);
                Path.AddLine(l, t + h - rBL, l, t + rTL);
                if (rTL > 0) Path.AddArc(l, t, rTL * 2, rTL * 2, 180, 90);
                Path.CloseFigure();
            }

            public void Dispose() { Path.Dispose(); }
        }
    }
}
