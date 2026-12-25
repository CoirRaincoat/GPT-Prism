// Test-only, independent of the production Desktop assembly. The caller
// supplies empty background points; never return a bitmap or pixel stream.
using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace Prism.Glass
{
    public static class ThreadOptics
    {
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, int flags);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();

        public static Rectangle Patch(Rectangle bounds, double u, double v)
        {
            if (!(u > 0 && u < 1 && v > 0 && v < 1))
                throw new ArgumentException("Expected a normalized client position.");
            var area = new Rectangle(bounds.Left + (int)(bounds.Width * u) - 16,
                                     bounds.Top + (int)(bounds.Height * v) - 8, 32, 16);
            if (!bounds.Contains(area)) throw new ArgumentException("Patch extends beyond client.");
            return area;
        }

        static void Check(IntPtr window, Rectangle area)
        {
            if (window == IntPtr.Zero || GetForegroundWindow() != window ||
                area.Width != 32 || area.Height != 16)
                throw new InvalidOperationException("Invalid patch or lost foreground.");
            foreach (int dx in new int[] { 0, 16, 31 })
                foreach (int dy in new int[] { 0, 8, 15 })
                    if (GetAncestor(WindowFromPoint(new Point(area.Left + dx, area.Top + dy)), 2) != window)
                        throw new InvalidOperationException("Patch is occluded.");
        }

        // Same 4-pixel physical grid and channel means as Desktop.Patch.
        public static double[] Measure(IntPtr window, Rectangle area)
        {
            Check(window, area);
            var result = new double[4];
            var phases = new int[4];
            using (var patch = new Bitmap(32, 16))
            {
                using (var canvas = Graphics.FromImage(patch))
                    canvas.CopyFromScreen(area.Location, Point.Empty, area.Size, CopyPixelOperation.SourceCopy);
                Check(window, area);
                for (int x = 0; x < 32; x++)
                    for (int y = 0; y < 16; y++)
                    {
                        var c = patch.GetPixel(x, y);
                        result[0] += c.R / 512.0;
                        result[1] += c.G / 512.0;
                        result[2] += c.B / 512.0;
                        phases[x % 4] += c.R + c.G + c.B;
                    }
            }
            Array.Sort(phases);
            result[3] = (phases[3] - phases[0]) / 384.0;
            return result;
        }
    }
}
