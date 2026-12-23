using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ProcTally
{
    /// <summary>Total CPU % and memory % over time, on one 0-100 axis.</summary>
    public class TrendChart : Control
    {
        static readonly Color CpuColor = Color.FromArgb(0x25, 0x7d, 0xe0), MemColor = Color.FromArgb(0xf4, 0x72, 0x30);
        static readonly Color Ink = Color.FromArgb(0x19, 0x19, 0x19), Ink2 = Color.FromArgb(0x66, 0x66, 0x66);
        static readonly Color Grid = Color.FromArgb(0xe7, 0xe7, 0xe7), Axis = Color.FromArgb(0xc2, 0xc2, 0xc2);

        public List<SysPoint> Points;
        public double SpanSeconds;      // planned duration; 0 = fit the data
        int hoverX = -1;

        public TrendChart()
        {
            DoubleBuffered = true; ResizeRedraw = true; BackColor = Color.White;
            AccessibleName = "整體 CPU 與記憶體趨勢圖";
        }

        protected override void OnMouseMove(MouseEventArgs e) { hoverX = e.X; Invalidate(); base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { hoverX = -1; Invalidate(); base.OnMouseLeave(e); }

        public static string Clock(double seconds)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, Math.Round(seconds)));
            return t.TotalHours >= 1 ? string.Format("{0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds)
                                     : string.Format("{0}:{1:00}", t.Minutes, t.Seconds);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float h = Font.Height;
            var plot = new RectangleF(h * 3f, h * 1.8f, Width - h * 4.2f, Height - h * 3.4f);
            if (plot.Width < 40 || plot.Height < 20) return;

            using (var ink = new SolidBrush(Ink))
            using (var ink2 = new SolidBrush(Ink2))
            using (var grid = new Pen(Grid))
            using (var axis = new Pen(Axis))
            using (var right = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
            {
                float lx = plot.Left;
                lx = Legend(g, "整體 CPU %", CpuColor, lx, h, ink);
                Legend(g, "記憶體使用 %", MemColor, lx, h, ink);

                for (int v = 0; v <= 100; v += 50)
                {
                    float y = plot.Bottom - plot.Height * v / 100f;
                    g.DrawLine(v == 0 ? axis : grid, plot.Left, y, plot.Right, y);
                    g.DrawString(v + "%", Font, ink2, plot.Left - 4, y, right);
                }

                var pts = Points;
                double span = SpanSeconds;
                if (pts != null && pts.Count > 0) span = Math.Max(span, pts[pts.Count - 1].Seconds);
                if (span <= 0) span = 60;
                g.DrawString("0:00", Font, ink2, plot.Left - 4, plot.Bottom + 2);
                string end = Clock(span);
                g.DrawString(end, Font, ink2, plot.Right - g.MeasureString(end, Font).Width + 4, plot.Bottom + 2);

                if (pts == null || pts.Count == 0)
                {
                    using (var mid = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString("按「開始」後顯示趨勢", Font, ink2, plot, mid);
                    return;
                }
                Func<double, float> px = s => plot.Left + (float)(plot.Width * s / span);
                Func<double, float> py = v => plot.Bottom - (float)(plot.Height * Math.Min(100, Math.Max(0, v)) / 100);
                Line(g, pts, px, p => py(p.Mem), MemColor);
                Line(g, pts, px, p => py(p.Cpu), CpuColor);

                if (hoverX >= plot.Left && hoverX <= plot.Right) Hover(g, pts, px, py, plot, axis, ink, h);
            }
        }

        float Legend(Graphics g, string text, Color c, float x, float h, Brush ink)
        {
            using (var p = new Pen(c, 3)) g.DrawLine(p, x, h * 0.9f, x + h, h * 0.9f);
            g.DrawString(text, Font, ink, x + h * 1.2f, h * 0.35f);
            return x + h * 2.4f + g.MeasureString(text, Font).Width;
        }

        static void Line(Graphics g, List<SysPoint> pts, Func<double, float> px, Func<SysPoint, float> y, Color c)
        {
            // Many samples per pixel: keep each column's low and high so spikes stay visible.
            var path = new List<PointF>();
            int i = 0;
            while (i < pts.Count)
            {
                float x = px(pts[i].Seconds), lo = y(pts[i]), hi = lo, last = lo;
                int j = i + 1;
                while (j < pts.Count && px(pts[j].Seconds) - x < 1f) { last = y(pts[j]); lo = Math.Min(lo, last); hi = Math.Max(hi, last); j++; }
                if (hi - lo > 0.5f) { path.Add(new PointF(x, lo)); path.Add(new PointF(x, hi)); }
                path.Add(new PointF(x, last));
                i = j;
            }
            using (var pen = new Pen(c, 2) { LineJoin = LineJoin.Round })
            using (var b = new SolidBrush(c))
            {
                if (path.Count > 1) g.DrawLines(pen, path.ToArray());
                var end = path[path.Count - 1];
                g.FillEllipse(b, end.X - 4, end.Y - 4, 8, 8);
            }
        }

        void Hover(Graphics g, List<SysPoint> pts, Func<double, float> px, Func<double, float> py, RectangleF plot, Pen axis, Brush ink, float h)
        {
            var best = pts[0];
            foreach (var p in pts) if (Math.Abs(px(p.Seconds) - hoverX) < Math.Abs(px(best.Seconds) - hoverX)) best = p;
            float x = px(best.Seconds);
            g.DrawLine(axis, x, plot.Top, x, plot.Bottom);
            using (var a = new SolidBrush(CpuColor)) g.FillEllipse(a, x - 4, py(best.Cpu) - 4, 8, 8);
            using (var a = new SolidBrush(MemColor)) g.FillEllipse(a, x - 4, py(best.Mem) - 4, 8, 8);
            string t = string.Format("{0}\nCPU {1:0.0}%\n記憶體 {2:0.0}%", Clock(best.Seconds), best.Cpu, best.Mem);
            var sz = g.MeasureString(t, Font);
            float bx = x + 10 + sz.Width + 10 > Width ? x - sz.Width - 20 : x + 10;
            var box = new RectangleF(bx, plot.Top, sz.Width + 8, sz.Height + 6);
            g.FillRectangle(Brushes.White, box);
            g.DrawRectangle(axis, box.X, box.Y, box.Width, box.Height);
            g.DrawString(t, Font, ink, box.X + 4, box.Y + 3);
        }
    }
}
