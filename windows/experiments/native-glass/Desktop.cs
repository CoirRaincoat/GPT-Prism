// Test-only desktop metrics. Never shipped in the manager.
using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace Prism.Glass
{
    public sealed partial class Desktop
    {
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, int flags);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point point, uint flags);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr z, int x, int y, int w, int height, int flags);

        // A single 32x16 patch. No screen image, OCR, text or pixel array leaves this method.
        public double[] Patch(string zone)
        {
            Check();
            int x = Bounds.Left + Bounds.Width * 62 / 100;
            int y = Bounds.Top + Bounds.Height * 37 / 100;
            if (zone == "title") y = Bounds.Top + (int)(16 * Dpi / 96);
            else if (zone == "sidebar") x = Bounds.Left + (int)(22 * Dpi / 96);
            else if (zone == "upper") { x = Bounds.Left + Bounds.Width * 42 / 100; y = Bounds.Top + Bounds.Height / 4; }
            else if (zone == "lower") { x = Bounds.Left + Bounds.Width * 74 / 100; y = Bounds.Top + Bounds.Height * 68 / 100; }
            else if (zone != "main") throw new ArgumentException("Unknown patch.");
            var area = new Rectangle(x - 16, y - 8, 32, 16);
            foreach (int dx in new int[] { -16, 0, 15 })
                foreach (int dy in new int[] { -8, 0, 7 })
                    if (GetAncestor(WindowFromPoint(new Point(x + dx, y + dy)), 2) != Handle)
                        throw new InvalidOperationException("Patch is occluded.");
            var means = new double[4];
            var phases = new double[4];
            using (var sample = new Bitmap(32, 16))
            {
                using (var g = Graphics.FromImage(sample))
                    g.CopyFromScreen(area.Location, Point.Empty, area.Size, CopyPixelOperation.SourceCopy);
                for (int i = 0; i < 32; i++)
                    for (int j = 0; j < 16; j++)
                    {
                        var c = sample.GetPixel(i, j);
                        means[0] += c.R / 512.0;
                        means[1] += c.G / 512.0;
                        means[2] += c.B / 512.0;
                        phases[i % 4] += (c.R + c.G + c.B) / 384.0;
                    }
            }
            Array.Sort(phases);
            means[3] = phases[3] - phases[0];
            Check();
            return means;
        }

        // Only on a manually confirmed, restored test window. Leave a subsequent
        // user move intact. The red/blue pattern stays fixed in screen coordinates.
        public double[][] TestMotion()
        {
            Check();
            Rectangle outer;
            if (IsZoomed(Handle) || !marked || !changed || Read() != 3 || !GetWindowRect(Handle, out outer))
                throw new InvalidOperationException("Requires a restored test window.");
            var original = Bounds;
            var moved = Bounds;
            moved.Offset(192, 0);
            var monitor = MonitorFromWindow(Handle, 0);
            if (Bounds.Width < 1200 || monitor == IntPtr.Zero ||
                MonitorFromPoint(new Point(moved.Right - 1, moved.Bottom - 1), 0) != monitor ||
                MonitorFromPoint(original.Location, 0) != monitor)
                throw new InvalidOperationException("Use a wide window with room to move on one display.");
            var result = new double[3][];
            result[0] = Patch("lower");
            const int flags = 1 | 4 | 16; // No size, z order or activation change.
            try
            {
                if (!SetWindowPos(Handle, IntPtr.Zero, outer.Left + 192, outer.Top, 0, 0, flags))
                    throw new InvalidOperationException("Move failed.");
                Bounds = moved;
                System.Threading.Thread.Sleep(500);
                result[1] = Patch("lower");
            }
            finally
            {
                Bounds = original;
                if (Same() && GetBounds() == moved &&
                    !SetWindowPos(Handle, IntPtr.Zero, outer.Left, outer.Top, 0, 0, flags))
                    throw new InvalidOperationException("Position restore failed.");
            }
            System.Threading.Thread.Sleep(500);
            result[2] = Patch("lower");
            return result;
        }

        // Contrast and normalized adjacent-pixel gradient of fixed UI chrome.
        public double[] Edge(Rectangle area)
        {
            Check();
            if (!Bounds.Contains(area) || area.Width < 4 || area.Height < 4 ||
                area.Width > 200 || area.Height > 120 || area.Top > Bounds.Top + 125 * Dpi / 96 ||
                GetAncestor(WindowFromPoint(new Point(area.Left + area.Width/2, area.Top + area.Height/2)), 2) != Handle)
                throw new InvalidOperationException("Invalid chrome region.");
            int min = 765, max = 0, edge = 0;
            using (var bitmap = new Bitmap(area.Width, area.Height))
            {
                using (var g = Graphics.FromImage(bitmap))
                    g.CopyFromScreen(area.Location, Point.Empty, area.Size, CopyPixelOperation.SourceCopy);
                for (int y = 0; y < area.Height; y++)
                {
                    int prev = 0;
                    for (int x = 0; x < area.Width; x++)
                    {
                        var c = bitmap.GetPixel(x, y);
                        int level = c.R + c.G + c.B;
                        if (x > 0) edge = Math.Max(edge, Math.Abs(level - prev));
                        prev = level;
                        min = Math.Min(min, level);
                        max = Math.Max(max, level);
                    }
                }
            }
            Check();
            return new double[] { (max - min) / 3.0, (double)edge / Math.Max(1, max - min) };
        }
    }
}
