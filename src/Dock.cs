using System;
using System.Drawing;
using System.Windows.Forms;

namespace SysInfoDash
{
    internal enum DockEdge { Left, Right, Top, Bottom }
    internal enum DockState { Free, DockedExpanded, DockedHandle }

    /// <summary>贴边相关的尺寸参数（逻辑像素，随字号缩放，由 MainForm.ComputeLayout 维护）。</summary>
    internal sealed class DockLayout
    {
        public int HandleLen = 120;     // 把手长度
        public int HandleThick = 10;    // 把手厚度
        public int EdgePx = 14;         // 吸附判定阈值
    }

    /// <summary>
    /// 贴边状态机：负责 Free / 贴边展开 / 贴边把手 三种状态之间的切换、
    /// 目标矩形计算与“重启后恢复贴边”的持久化。
    /// 只做状态与几何，不参与绘制，也不处理鼠标事件。
    /// </summary>
    internal sealed class DockController
    {
        private readonly Form _form;
        private readonly AppConfig _config;
        private readonly DockLayout _layout;
        private readonly Func<Size> _desiredSize;
        private readonly Func<double> _dpi;

        public DockState State { get; private set; }
        public DockEdge Edge { get; private set; }

        public bool IsDocked { get { return State != DockState.Free; } }
        public bool IsHandle { get { return State == DockState.DockedHandle; } }

        public DockController(Form form, AppConfig config, DockLayout layout,
                              Func<Size> desiredSize, Func<double> dpi)
        {
            _form = form;
            _config = config;
            _layout = layout;
            _desiredSize = desiredSize;
            _dpi = dpi;
            State = DockState.Free;
            Edge = ParseEdge(config != null ? config.DockEdgeName : null);
        }

        private static DockEdge ParseEdge(string name)
        {
            if (String.IsNullOrEmpty(name)) return DockEdge.Right;
            foreach (DockEdge e in new DockEdge[] { DockEdge.Left, DockEdge.Right, DockEdge.Top, DockEdge.Bottom })
                if (string.Equals(name, e.ToString().ToLowerInvariant(), StringComparison.Ordinal))
                    return e;
            return DockEdge.Right;
        }

        private int ScalePx(int logical) { return (int)Math.Round(logical * _dpi()); }

        /// <summary>计算贴边矩形（handle=true 时为细把手）。</summary>
        public Rectangle Rect(bool handle)
        {
            Rectangle wa = Screen.FromControl(_form).WorkingArea;
            Size want = _desiredSize();

            if (handle)
            {
                int hlen = ScalePx(_layout.HandleLen);
                int hthick = ScalePx(_layout.HandleThick);
                if (Edge == DockEdge.Left)
                    return new Rectangle(wa.Left, wa.Top + (wa.Height - hlen) / 2, hthick, hlen);
                if (Edge == DockEdge.Right)
                    return new Rectangle(wa.Right - hthick, wa.Top + (wa.Height - hlen) / 2, hthick, hlen);
                if (Edge == DockEdge.Top)
                    return new Rectangle(wa.Left + (wa.Width - hlen) / 2, wa.Top, hlen, hthick);
                return new Rectangle(wa.Left + (wa.Width - hlen) / 2, wa.Bottom - hthick, hlen, hthick);
            }

            if (Edge == DockEdge.Left)
                return new Rectangle(wa.Left, wa.Top + (wa.Height - want.Height) / 2, want.Width, want.Height);
            if (Edge == DockEdge.Right)
                return new Rectangle(wa.Right - want.Width, wa.Top + (wa.Height - want.Height) / 2, want.Width, want.Height);
            if (Edge == DockEdge.Top)
                return new Rectangle(wa.Left + (wa.Width - want.Width) / 2, wa.Top, want.Width, want.Height);
            return new Rectangle(wa.Left + (wa.Width - want.Width) / 2, wa.Bottom - want.Height, want.Width, want.Height);
        }

        public void DockTo(DockEdge edge)
        {
            Edge = edge;
            State = DockState.DockedExpanded;
            Apply(Rect(false));
        }

        public void Expand()
        {
            if (State == DockState.Free) return;
            State = DockState.DockedExpanded;
            Apply(Rect(false));
        }

        public void Collapse()
        {
            if (State == DockState.Free) return;
            State = DockState.DockedHandle;
            Apply(Rect(true));
        }

        public void Undock()
        {
            State = DockState.Free;
            Size want = _desiredSize();
            Apply(new Rectangle(_form.Left, _form.Top, want.Width, want.Height));
        }

        /// <summary>鼠标松开后，按窗口与工作区的距离判定是否需要吸附。</summary>
        public void TryDockFromBounds()
        {
            Rectangle wa = Screen.FromControl(_form).WorkingArea;
            int px = ScalePx(_layout.EdgePx);
            if (_form.Left <= wa.Left + px) DockTo(DockEdge.Left);
            else if (_form.Right >= wa.Right - px) DockTo(DockEdge.Right);
            else if (_form.Top <= wa.Top + px) DockTo(DockEdge.Top);
            else if (_form.Bottom >= wa.Bottom - px) DockTo(DockEdge.Bottom);
        }

        /// <summary>启动时按配置恢复到上次的贴边状态（未贴边则什么都不做）。</summary>
        public void RestoreFromConfig()
        {
            if (_config == null) return;
            string name = _config.DockEdgeName;
            if (String.IsNullOrEmpty(name) || name == "none") return;

            Edge = ParseEdge(name);
            // 注意：这里不能直接调 Collapse()/Expand()，它们在 State==Free 时会直接返回，
            // 而恢复时 State 恰好还是 Free —— 那样“上次收起成把手”的状态就永远恢复不出来。
            State = _config.DockCollapsed ? DockState.DockedHandle : DockState.DockedExpanded;
            Apply(Rect(State == DockState.DockedHandle));
        }

        /// <summary>
        /// 只更新内存里的配置（不落盘）。贴边展开/收合在鼠标悬停时高频发生，
        /// 每次写文件既慢又伤盘，真正的保存统一放在退出 / 隐藏到托盘时。
        /// </summary>
        public void SyncConfig()
        {
            if (_config == null) return;
            _config.DockEdgeName = (State == DockState.Free) ? "none" : Edge.ToString().ToLowerInvariant();
            _config.DockCollapsed = (State == DockState.DockedHandle);
        }

        /// <summary>
        /// 按当前状态重新套一遍矩形（不改状态、不动配置）。
        /// 用于自愈：分层窗口偶发被系统改成 0 尺寸、显示器分辨率/工作区变化、
        /// 或者窗口被别的程序挪动后，把手会“看不见”，靠它把位置尺寸拉回来。
        /// </summary>
        public void Reapply()
        {
            if (State == DockState.Free) return;
            Rectangle r = Rect(State == DockState.DockedHandle);
            _form.SetBounds(r.X, r.Y, r.Width, r.Height);
        }

        private void Apply(Rectangle r)
        {
            _form.SetBounds(r.X, r.Y, r.Width, r.Height);
            SyncConfig();
        }
    }
}
