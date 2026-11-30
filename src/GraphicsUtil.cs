using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace SysInfoDash
{
    /// <summary>自绘用的基础图形工具（圆角矩形等）。</summary>
    internal static class GraphicsUtil
    {
        /// <summary>
        /// 生成圆角矩形路径。半径会按短边一半自动钳制，
        /// 否则小尺寸（例如把手上 2px 的细条）会算出畸形自交路径，填充发虚或干脆画不出来。
        /// </summary>
        public static GraphicsPath RoundedPath(int x, int y, int w, int h, int r)
        {
            GraphicsPath path = new GraphicsPath();
            if (w <= 0 || h <= 0)
            {
                path.AddRectangle(new Rectangle(x, y, Math.Max(1, w), Math.Max(1, h)));
                return path;
            }

            int maxR = Math.Min(w, h) / 2;
            if (r > maxR) r = maxR;
            if (r <= 0)
            {
                path.AddRectangle(new Rectangle(x, y, w, h));
                return path;
            }

            int d = r * 2;
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + w - d, y, d, d, 270, 90);
            path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            path.AddArc(x, y + h - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void FillRoundedRect(Graphics g, Brush b, int x, int y, int w, int h, int r)
        {
            using (GraphicsPath path = RoundedPath(x, y, w, h, r))
                g.FillPath(b, path);
        }
    }
}
